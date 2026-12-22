using System.Buffers;

using ColumnizerLib;

using LogExpert.Core.Classes.Log.Buffers;
using LogExpert.Core.Classes.Log.Streamreaders;
using LogExpert.Core.Interfaces;

namespace LogExpert.Core.Classes.Log;

// One run of an IParallelLineScanner scan over a snapshot of the buffers.
internal sealed class ParallelLineScan<T> (
    LogfileReader reader,
    Func<Stream, PositionAwareStreamReaderDirect> createStreamReader,
    Func<LineEvaluator<T>> createEvaluator,
    Action<int>? reportProgress,
    CancellationToken cancellationToken)
{
    private const long BATCH_SIZE = 1 << 21;
    private const int PROGRESS_INTERVAL_MS = 100;

    private readonly Lock _lock = new();
    private int _nextBatch = -1;
    private int _evaluatedLines;
    private long _lastReport = Environment.TickCount64;
    private volatile int _failedBatch = int.MaxValue;
    private int _failedLine;
    private Exception? _error;

    public LineScanResult<T> Run (IReadOnlyList<BufferPart> parts, int startLine, int endLine)
    {
        var batches = CreateBatches(parts);
        var results = new List<T>[batches.Count];

        // One batch per iteration: Parallel.For gives its threads back from time to time, so other scans and tasks get their turn.
        // Batches are taken in line order, not in loop order, so all batches before a failed one are evaluated.
        _ = Parallel.For(0, batches.Count, new ParallelOptions { MaxDegreeOfParallelism = ScanThreads.Count, CancellationToken = cancellationToken },
            () => new Worker(new FileSource(createStreamReader)),
            (_, _, worker) =>
            {
                var batch = Interlocked.Increment(ref _nextBatch);
                if (batch < _failedBatch)
                {
                    results[batch] = EvaluateBatch(batches[batch], batch, startLine, endLine, worker);
                }

                return worker;
            },
            worker => worker.Source.Dispose());

        cancellationToken.ThrowIfCancellationRequested();

        return _error == null
            ? new LineScanResult<T>([.. results.SelectMany(result => result)], endLine, null)
            : new LineScanResult<T>([.. results.Take(_failedBatch + 1).SelectMany(result => result)], _failedLine, _error);
    }

    // Neighbouring evicted buffers of a file are read in one go. A buffer in memory is a batch of its own.
    private static List<List<BufferPart>> CreateBatches (IReadOnlyList<BufferPart> parts)
    {
        List<List<BufferPart>> batches = [];
        var size = 0L;
        foreach (var part in parts)
        {
            if (batches.Count == 0 || size >= BATCH_SIZE || !part.IsEvicted || !batches[^1][^1].IsEvicted || batches[^1][^1].FileInfo != part.FileInfo)
            {
                batches.Add([]);
                size = 0;
            }

            batches[^1].Add(part);
            size += part.Size;
        }

        return batches;
    }

    [System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "CA1031:Do not catch general exception types", Justification = "Any evaluation failure is part of the outcome")]
    private List<T> EvaluateBatch (List<BufferPart> parts, int batch, int startLine, int endLine, Worker worker)
    {
        var source = worker.Source;
        List<T> results = [];
        var lineNumber = Math.Max(startLine, parts[0].StartLine);
        try
        {
            var evaluator = worker.Evaluator ??= createEvaluator();
            foreach (var part in parts)
            {
                var partEnd = Math.Min(endLine, part.StartLine + part.LineCount);
                using var pin = part.IsEvicted ? null : ((IBufferPinning)reader).PinRange(lineNumber, partEnd - 1);
                var residentLines = part.IsEvicted ? null : reader.GetLogLineMemories(lineNumber, partEnd - lineNumber);
                var firstLine = lineNumber;
                if (part.IsEvicted)
                {
                    source.MoveTo(part, lineNumber);
                }

                for (; lineNumber < partEnd; lineNumber++)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var line = residentLines == null
                        ? source.ReadLine(lineNumber)
                        : lineNumber - firstLine < residentLines.Length ? residentLines[lineNumber - firstLine] : null;
                    if (evaluator(lineNumber, line, out var result))
                    {
                        results.Add(result);
                    }
                }

                source.ReleaseLines();
            }

            ReportProgress(lineNumber - Math.Max(startLine, parts[0].StartLine));
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // Run throws once all workers have ended.
        }
        catch (Exception ex)
        {
            lock (_lock)
            {
                if (batch < _failedBatch)
                {
                    _failedBatch = batch;
                    _failedLine = lineNumber;
                    _error = ex;
                }
            }
        }

        return results;
    }

    private void ReportProgress (int evaluatedLines)
    {
        if (reportProgress == null)
        {
            return;
        }

        lock (_lock)
        {
            _evaluatedLines += evaluatedLines;
            var now = Environment.TickCount64;
            if (now - _lastReport >= PROGRESS_INTERVAL_MS)
            {
                _lastReport = now;
                reportProgress(_evaluatedLines);
            }
        }
    }

    private sealed class Worker (FileSource source)
    {
        public FileSource Source { get; } = source;

        public LineEvaluator<T>? Evaluator { get; set; }
    }

    // A worker's own reader. The line object is reused, so a scan allocates nothing per line.
    private sealed class FileSource (Func<Stream, PositionAwareStreamReaderDirect> createStreamReader) : IDisposable
    {
        private readonly ReusedLine _line = new();
        private ILogFileInfo? _fileInfo;
        private PositionAwareStreamReaderDirect? _reader;

        public void MoveTo (BufferPart part, int lineNumber)
        {
            if (_reader == null || _fileInfo != part.FileInfo)
            {
                _reader?.Dispose();
                _reader = null;
                _reader = createStreamReader(part.FileInfo.OpenStream());
                _fileInfo = part.FileInfo;
            }

            if (_reader.Position != part.StartPos)
            {
                _reader.Position = part.StartPos;
            }

            for (var skipped = part.StartLine; skipped < lineNumber; skipped++)
            {
                _ = _reader.TryReadLine(out _);
            }
        }

        public ILogLineMemory? ReadLine (int lineNumber)
        {
            if (!_reader!.TryReadLine(out var text))
            {
                return null;
            }

            _line.LineNumber = lineNumber;
            _line.FullLine = text;
            return _line;
        }

        public void ReleaseLines ()
        {
            foreach (var block in _reader?.DetachCharBlocks() ?? [])
            {
                ArrayPool<char>.Shared.Return(block);
            }
        }

        public void Dispose ()
        {
            _reader?.Dispose();
            _reader = null;
        }
    }

    private sealed class ReusedLine : ILogLineMemory
    {
        public int LineNumber { get; set; }

        public ReadOnlyMemory<char> FullLine { get; set; }

        public ReadOnlyMemory<char> Text => FullLine;
    }
}