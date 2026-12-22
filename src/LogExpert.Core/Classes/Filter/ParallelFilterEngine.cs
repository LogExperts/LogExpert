using System.Collections.Concurrent;

using ColumnizerLib;

using LogExpert.Core.Callback;
using LogExpert.Core.Interfaces;

using NLog;

namespace LogExpert.Core.Classes.Filter;

/// <summary>
/// The multi-threaded Filter Engine. With an <see cref="IParallelLineScanner"/> it evaluates the lines straight from the file,
/// which neither fills the buffer cache nor keeps their text. When the scanner refuses, it wraps
/// <see cref="FilterStarter"/>'s chunk-and-merge machinery
/// (the file is split into <c>ProcessorCount + 2</c> intervals, each filtered on its own worker with a
/// cloned <see cref="FilterParams"/>, results merged sorted and deduplicated). A filter whose result for a line depends on
/// the lines before it goes to the <see cref="SerialFilterEngine"/>. Worker faults surface
/// as <see cref="FilterRunOutcome.Failed"/> — never as a rethrow — and cancellation is forwarded to
/// the workers through the token. See <see cref="IFilterEngine"/> for the shared contract.
/// </summary>
public class ParallelFilterEngine : IFilterEngine
{
    /// <summary>Chunk count beyond the processor count — today's effective FilterStarter value.</summary>
    private const int CHUNK_FACTOR = 2;

    private static readonly Logger _logger = LogManager.GetCurrentClassLogger();

    private readonly int _chunkCount;
    private readonly IParallelLineScanner _scanner;

    public ParallelFilterEngine (IParallelLineScanner scanner = null) : this(Environment.ProcessorCount + CHUNK_FACTOR, scanner)
    {
    }

    /// <summary>Fixed chunk count — used by tests to make chunk boundaries deterministic.</summary>
    public ParallelFilterEngine (int chunkCount, IParallelLineScanner scanner = null)
    {
        _chunkCount = chunkCount;
        _scanner = scanner;
    }

    public FilterRun Run (FilterParams filterParams, ColumnizerCallback callback, CancellationToken cancellationToken, IProgress<int> progress = null)
    {
        ArgumentNullException.ThrowIfNull(filterParams);
        ArgumentNullException.ThrowIfNull(callback);

        // Snapshot: the caller may mutate its instance while the run executes (workers clone
        // again per thread, but their source must already be private to this run).
        var snapshot = filterParams.CloneWithCurrentColumnizer();
        snapshot.Reset();

        if (snapshot.NeedsLinesInOrder)
        {
            return new SerialFilterEngine().Run(snapshot, callback, cancellationToken, progress);
        }

        // Snapshot: lines appended during the run belong to the tail path.
        var lineCount = callback.GetLineCount();

        FilterStarter filterStarter = new(callback, _chunkCount);

        try
        {
            if (_scanner != null && ScanFile(snapshot, callback, lineCount, cancellationToken, progress) is { } run)
            {
                return run;
            }

            filterStarter
                .DoFilter(snapshot, 0, lineCount, count => progress?.Report(count), cancellationToken)
                .GetAwaiter()
                .GetResult();
        }
        catch (Exception ex)
        {
            _logger.Error(ex, "Exception while filtering (parallel engine)");
            return Snapshot(filterStarter, FilterRunOutcome.Failed, ex);
        }

        var outcome = cancellationToken.IsCancellationRequested
            ? FilterRunOutcome.Cancelled
            : FilterRunOutcome.Completed;

        return Snapshot(filterStarter, outcome);
    }

    // Null when the scanner can't read these lines.
    private FilterRun ScanFile (FilterParams filterParams, ColumnizerCallback callback, int lineCount, CancellationToken cancellationToken, IProgress<int> progress)
    {
        ConcurrentBag<List<int>> hitsOfEvaluators = [];

        LineEvaluator<int> CreateEvaluator ()
        {
            var ownParams = filterParams.CloneForThread();
            var ownCallback = callback.Clone();
            List<int> ownHits = [];
            hitsOfEvaluators.Add(ownHits);
            return (int lineNumber, ILogLineMemory line, out int hit) =>
            {
                hit = lineNumber;
                ownCallback.SetLineNum(lineNumber);
                if (line == null || !Util.TestFilterCondition(ownParams, line, ownCallback))
                {
                    return false;
                }

                ownHits.Add(lineNumber);
                return true;
            };
        }

        try
        {
            var scan = _scanner.ScanLines(0, lineCount, CreateEvaluator, evaluated => progress?.Report(evaluated), cancellationToken);
            if (scan?.Error != null)
            {
                _logger.Error(scan.Error, "Exception while filtering (parallel engine)");
            }

            return scan == null ? null : RunOf(scan.Results, scan.Error == null ? FilterRunOutcome.Completed : FilterRunOutcome.Failed, scan.Error);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // The scan has no results then. Its threads have ended, so the lists are complete.
            return RunOf([.. hitsOfEvaluators.SelectMany(hits => hits).Order()], FilterRunOutcome.Cancelled);
        }

        // The same as FilterAccumulator for each hit, but without looking up every line: the hits are in ascending order.
        FilterRun RunOf (IReadOnlyList<int> hits, FilterRunOutcome outcome, Exception error = null)
        {
            List<int> resultLines = [];
            var next = 0;
            foreach (var hit in hits)
            {
                for (next = Math.Max(next, hit - filterParams.SpreadBefore); next <= hit + filterParams.SpreadBehind && next < lineCount; next++)
                {
                    resultLines.Add(next);
                }
            }

            return new FilterRun(resultLines, hits, [.. resultLines.TakeLast(FilterSpread.SPREAD_MAX * 2)], outcome, error);
        }
    }

    /// <summary>
    /// Materializes the run result. FilterStarter's merge already yields sorted-ascending,
    /// deduplicated lists, satisfying the engine contract.
    /// </summary>
    private static FilterRun Snapshot (FilterStarter filterStarter, FilterRunOutcome outcome, Exception error = null)
    {
        return new FilterRun(
            [.. filterStarter.FilterResultLines],
            [.. filterStarter.FilterHitList],
            [.. filterStarter.LastFilterLinesList],
            outcome,
            error);
    }
}