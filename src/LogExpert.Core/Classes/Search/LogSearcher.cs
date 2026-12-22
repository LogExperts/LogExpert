using System.Text.RegularExpressions;

using ColumnizerLib;

using LogExpert.Core.Entities;
using LogExpert.Core.Interfaces;

namespace LogExpert.Core.Classes.Search;

/// <summary>
/// Owner of Log Search execution: direction resolution, the wrap-around-once rule, and
/// regex/ordinal matching over an <see cref="ILogfileReader"/>.
/// Pure — no dependency on controls or status lines; progress and the wrap event are
/// reported through a progress sink, cancellation through a token.
/// </summary>
public static class LogSearcher
{
    /// <summary>Lines scanned between two progress reports.</summary>
    private const int PROGRESS_REPORT_MODULO = 1000;

    // A hit close to the start needs no threads; after that, one parallel scan at a time covers this many lines.
    private const int LINE_BY_LINE_COUNT = 1000;
    private const int PARALLEL_SCAN_COUNT = 200_000;

    /// <summary>
    /// Resolves the effective direction of a search from the forward / find-next / Shift+F3 flags.
    /// </summary>
    public static SearchDirection ResolveDirection (SearchParams searchParams)
    {
        ArgumentNullException.ThrowIfNull(searchParams);

        return (searchParams.IsForward || searchParams.IsFindNext) && !searchParams.IsShiftF3Pressed
            ? SearchDirection.Forward
            : SearchDirection.Backward;
    }

    /// <summary>
    /// Runs the search and returns how it ended. Never throws for user input errors —
    /// an uncompilable regex yields <see cref="SearchOutcome.InvalidPattern"/>.
    /// </summary>
    public static SearchResult Find (SearchParams searchParams, ILogfileReader reader, CancellationToken cancellationToken, IProgress<SearchProgress>? progress = null)
    {
        ArgumentNullException.ThrowIfNull(searchParams);
        ArgumentNullException.ThrowIfNull(reader);

        if (string.IsNullOrEmpty(searchParams.SearchText))
        {
            return new SearchResult(SearchOutcome.NotFound, -1, false);
        }

        // Snapshot: the caller may share this instance (F3 mutates it while a search runs).
        var search = new SearchParams();
        search.CopyFrom(searchParams);

        var isForward = ResolveDirection(search) == SearchDirection.Forward;

        var lineNum = search.IsFromTop && !search.IsFindNext
            ? 0
            : search.CurrentLine;

        var comparison = search.IsCaseSensitive
            ? StringComparison.Ordinal
            : StringComparison.OrdinalIgnoreCase;

        // Compiled once per search, not once per line; a bad pattern fails before any line is read.
        Regex? regex = null;
        if (search.IsRegex)
        {
            try
            {
                regex = new Regex(search.SearchText, search.IsCaseSensitive
                    ? RegexOptions.None
                    : RegexOptions.IgnoreCase);
            }
            catch (ArgumentException)
            {
                return new SearchResult(SearchOutcome.InvalidPattern, -1, false);
            }
        }

        LineEvaluator<int> CreateEvaluator ()
        {
            // Threads that share a Regex slow each other down.
            var threadRegex = regex == null ? null : new Regex(search.SearchText, regex.Options);
            return (int number, ILogLineMemory? line, out int result) =>
            {
                result = number;
                var text = line == null ? throw new IOException() : line.FullLine.Span;
                return threadRegex?.IsMatch(text) ?? text.Contains(search.SearchText, comparison);
            };
        }

        var hasWrapped = false;
        var linesScanned = 0;
        var linesUntilParallelScan = LINE_BY_LINE_COUNT;

        while (true)
        {
            if (isForward ? lineNum >= reader.LineCount : lineNum < 0)
            {
                if (hasWrapped)
                {
                    return new SearchResult(SearchOutcome.NotFound, -1, true);
                }

                hasWrapped = true;
                lineNum = isForward ? 0 : reader.LineCount - 1;
                linesScanned = 0;
                progress?.Report(new SearchProgress(0, isForward ? SearchWrap.ToStart : SearchWrap.ToEnd));
            }

            if (linesUntilParallelScan <= 0 && reader is IParallelLineScanner scanner)
            {
                var (start, end) = isForward
                    ? (lineNum, Math.Min(lineNum + PARALLEL_SCAN_COUNT, reader.LineCount))
                    : (Math.Max(0, lineNum + 1 - PARALLEL_SCAN_COUNT), lineNum + 1);
                LineScanResult<int>? scan;
                try
                {
                    scan = scanner.ScanLines(start, end, CreateEvaluator, null, cancellationToken);
                }
                catch (OperationCanceledException)
                {
                    return new SearchResult(SearchOutcome.Cancelled, -1, hasWrapped);
                }

                if (scan != null && (scan.Error == null || isForward))
                {
                    if (scan.Results.Count > 0)
                    {
                        return new SearchResult(SearchOutcome.Found, scan.Results[isForward ? 0 : ^1], hasWrapped);
                    }

                    lineNum = isForward ? scan.EndLine : start - 1;
                    linesScanned += scan.EndLine - start;
                    progress?.Report(new SearchProgress(linesScanned, SearchWrap.None));
                }

                if (scan is { Error: null })
                {
                    continue;
                }

                // Refused or failed: search this range line by line, which stops at a line that can't be read.
                linesUntilParallelScan = end - start;
            }

            ILogLineMemory? line;
            try
            {
                line = reader.GetLogLineMemory(lineNum);
            }
            catch (IOException)
            {
                line = null;
            }

            if (line == null)
            {
                return new SearchResult(SearchOutcome.NotFound, -1, hasWrapped);
            }

            var isMatch = regex != null
                ? regex.IsMatch(line.FullLine.ToString())
                : line.FullLine.Span.Contains(search.SearchText, comparison);

            if (isMatch)
            {
                return new SearchResult(SearchOutcome.Found, lineNum, hasWrapped);
            }

            lineNum = isForward ? lineNum + 1 : lineNum - 1;

            // Checked after the match test, matching the original loop: a search whose
            // current line matches returns the hit even if cancellation was requested.
            if (cancellationToken.IsCancellationRequested)
            {
                return new SearchResult(SearchOutcome.Cancelled, -1, hasWrapped);
            }

            linesUntilParallelScan--;
            if (++linesScanned % PROGRESS_REPORT_MODULO == 0)
            {
                progress?.Report(new SearchProgress(linesScanned, SearchWrap.None));
            }
        }
    }
}