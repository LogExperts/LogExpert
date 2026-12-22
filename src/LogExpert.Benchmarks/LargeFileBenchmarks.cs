using System.Drawing;
using System.Text;

using BenchmarkDotNet.Attributes;
using BenchmarkDotNet.Engines;

using LogExpert.Core.Callback;
using LogExpert.Core.Classes.Bookmark;
using LogExpert.Core.Classes.Filter;
using LogExpert.Core.Classes.Highlight;
using LogExpert.Core.Classes.Log;
using LogExpert.Core.Classes.Log.ProgressReporters;
using LogExpert.Core.Classes.Marker;
using LogExpert.Core.Classes.Search;
using LogExpert.Core.Entities;
using LogExpert.Core.Interfaces;

namespace LogExpert.Benchmarks;

/// <summary>
/// Opens a multi-gigabyte log with the default preferences and runs what LogExpert runs over the whole file: the marker
/// bar, hide-line and highlight bookmark scans, a search and a filter. Results: docs/performance/large-file-load.md.
/// </summary>
/// <remarks>
/// LOGEXPERT_BENCH_FILE measures an existing log instead of the generated one, LOGEXPERT_BENCH_GB sets the generated
/// size (default 2.5) and LOGEXPERT_BENCH_DIR where it is written (default: the temp folder). The file is read once
/// before the measurements, so all of them run from the Windows file cache.
/// </remarks>
[MemoryDiagnoser]
[SimpleJob(RunStrategy.Monitoring, launchCount: 1, warmupCount: 1, iterationCount: 5)]
public class LargeFileBenchmarks
{
    private static readonly HighlightEntry[] _highlights =
    [
        new() { SearchText = "ERROR", IsCaseSensitive = true, BackgroundColor = Color.Red },
        new() { SearchText = "WARN", BackgroundColor = Color.Orange },
        new() { SearchText = "FATAL", BackgroundColor = Color.Purple },
        new() { SearchText = "exception", BackgroundColor = Color.Yellow },
        new() { SearchText = @"timeout after \d+", IsRegex = true, BackgroundColor = Color.Blue }
    ];

    private string _file = null!;
    private bool _isGenerated;
    private LogfileReader _reader = null!;

    [GlobalSetup(Targets = [nameof(Load), nameof(OpenAndMarkHighlights), nameof(OpenAndSearch), nameof(OpenAndFilter)])]
    public void PrepareFile ()
    {
        var existing = Environment.GetEnvironmentVariable("LOGEXPERT_BENCH_FILE");
        _isGenerated = string.IsNullOrEmpty(existing);
        _file = _isGenerated ? GenerateLog() : existing!;
        _ = PluginRegistry.PluginRegistry.Create(Path.GetTempPath(), 500);

        using var stream = File.OpenRead(_file);
        stream.CopyTo(Stream.Null, 1 << 20);
    }

    [GlobalSetup(Targets = [nameof(MarkerBarScan), nameof(HideLineScan), nameof(HideLineRegexScan), nameof(BookmarkScan), nameof(SearchWholeFile), nameof(FilterWholeFile)])]
    public void PrepareReader ()
    {
        PrepareFile();
        _reader = CreateReader();
        _reader.ReadFiles();
    }

    // The state a window is in from the first eviction pass, at most 10 s after loading, on.
    [IterationSetup(Targets = [nameof(MarkerBarScan), nameof(HideLineScan), nameof(HideLineRegexScan), nameof(BookmarkScan), nameof(SearchWholeFile), nameof(FilterWholeFile)])]
    public void EvictBuffers () => _reader.BufferIndex.EvictLeastRecentlyUsed();

    [GlobalCleanup]
    public void Cleanup ()
    {
        _reader?.Dispose();
        if (_isGenerated)
        {
            File.Delete(_file);
        }
    }

    [Benchmark]
    public int Load ()
    {
        using var reader = CreateReader();
        reader.ReadFiles();
        return reader.LineCount;
    }

    // What the user waits for. Scans start right after loading here, while the text of a full load is still in memory.
    [Benchmark]
    public async Task<int> OpenAndMarkHighlights ()
    {
        using var reader = CreateReader();
        reader.ReadFiles();
        var lastScreen = reader.GetLogLineMemories(reader.LineCount - 60, 60);
        return lastScreen.Length + await MarkHighlights(reader).ConfigureAwait(false);
    }

    [Benchmark]
    public int OpenAndSearch ()
    {
        using var reader = CreateReader();
        reader.ReadFiles();
        return Search(reader);
    }

    [Benchmark]
    public int OpenAndFilter ()
    {
        using var reader = CreateReader();
        reader.ReadFiles();
        return Filter(reader);
    }

    [Benchmark]
    public Task<int> MarkerBarScan () => MarkHighlights(_reader);

    [Benchmark]
    public Task<int> HideLineScan () => HideLines(new HighlightEntry { SearchText = "DEBUG", IsHideLine = true });

    [Benchmark]
    public Task<int> HideLineRegexScan () => HideLines(new HighlightEntry { SearchText = @"\b(DEBUG|TRACE)\s+\|", IsRegex = true, IsHideLine = true });

    [Benchmark]
    public int BookmarkScan () => ScanBookmarks(_reader, _file).Count;

    [Benchmark]
    public int SearchWholeFile () => Search(_reader);

    [Benchmark]
    public int FilterWholeFile () => Filter(_reader);

    // Not found: the search wraps around and reads the file twice. On a worker thread, as in the Log Window.
    private static int Search (LogfileReader reader)
    {
        var search = new SearchParams { SearchText = "no line contains this", IsForward = true, IsFromTop = true };
        return Task.Run(() => LogSearcher.Find(search, reader, CancellationToken.None)).Result.LineNumber;
    }

    private static int Filter (LogfileReader reader)
    {
        var callback = new ColumnizerCallback(new LineSource(reader));
        return Task.Run(() => CreateFilterEngine(reader).Run(new FilterParams { SearchText = "exception" }, callback, CancellationToken.None)).Result.HitLines.Count;
    }

    private static async Task<int> MarkHighlights (LogfileReader reader)
    {
        using var index = new MarkerIndex();
        index.Reset(reader, MarkerCriteria.ForHighlights(_highlights));
        await index.UpdateAsync(reader.LineCount).ConfigureAwait(false);
        return index.Snapshot.Error == null ? index.Snapshot.Matches.Count() : throw index.Snapshot.Error;
    }

    private async Task<int> HideLines (HighlightEntry rule)
    {
        using var tracker = CreateTracker(_reader);
        tracker.Load(_reader.LineCount, [rule]);
        await tracker.WhenIdle().ConfigureAwait(false);
        return tracker.Map.HiddenCount;
    }

#if BASELINE
    // To measure a version without parallel scans, copy this file there and put "#define BASELINE" on its first line.
    private static LineVisibilityTracker CreateTracker (LogfileReader reader) => new(reader.GetLogLineMemory, ((IBufferPinning)reader).PinRange);

    private static ParallelFilterEngine CreateFilterEngine (LogfileReader _) => new();

    private static List<Bookmark> ScanBookmarks (LogfileReader reader, string file) =>
        HighlightBookmarkScanner.Scan(reader.LineCount, reader.GetLogLineMemory, [new HighlightEntry { SearchText = "FATAL", IsSetBookmark = true }], file);
#else
    private static LineVisibilityTracker CreateTracker (LogfileReader reader) => new(reader.GetLogLineMemory, ((IBufferPinning)reader).PinRange, () => reader);

    private static ParallelFilterEngine CreateFilterEngine (LogfileReader reader) => new(reader);

    private static List<Bookmark> ScanBookmarks (LogfileReader reader, string file) =>
        HighlightBookmarkScanner.Scan(reader.LineCount, reader.GetLogLineMemory, [new HighlightEntry { SearchText = "FATAL", IsSetBookmark = true }], file, scanner: reader);
#endif

    private LogfileReader CreateReader ()
    {
        return new LogfileReader(_file, new EncodingOptions { Encoding = Encoding.UTF8 }, multiFile: false, bufferCount: 100, linesPerBuffer: 500,
            new MultiFileOptions(), PluginRegistry.PluginRegistry.Instance, maximumLineLength: 20_000, NullProgressReporter.Instance);
    }

    [System.Diagnostics.CodeAnalysis.SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Benchmark data generation")]
    private static string GenerateLog ()
    {
        var gigabytes = double.Parse(Environment.GetEnvironmentVariable("LOGEXPERT_BENCH_GB") ?? "2.5", System.Globalization.CultureInfo.InvariantCulture);
        var directory = Environment.GetEnvironmentVariable("LOGEXPERT_BENCH_DIR") ?? Path.GetTempPath();
        var path = Path.Join(directory, $"logexpert-bench-{Guid.NewGuid():N}.log");

        // One generated block of 64 MB is repeated: only its line structure matters.
        var random = new Random(42);
        var block = new StringBuilder();
        for (var i = 0; block.Length < 64 << 20; i++)
        {
            var level = random.Next(1000) switch { < 700 => "DEBUG", < 960 => " INFO", < 990 => " WARN", < 998 => "ERROR", _ => "FATAL" };
            _ = block.Append("2026-04-23 12:").Append((i / 60_000 % 60).ToString("00", System.Globalization.CultureInfo.InvariantCulture)).Append(":00.").Append((i % 1000).ToString("000", System.Globalization.CultureInfo.InvariantCulture))
                .Append(" | ").Append(level).Append(" | Worker-").Append(random.Next(1, 32)).Append(" | request ").Append(i).Append(' ')
                .Append('x', random.Next(40, 400)).Append(level == "ERROR" ? " unhandled exception\r\n" : "\r\n");
        }

        var bytes = Encoding.UTF8.GetBytes(block.ToString());
        using var stream = File.Create(path);
        for (var written = 0L; written < gigabytes * 1e9; written += bytes.Length)
        {
            stream.Write(bytes);
        }

        return path;
    }

    private sealed class LineSource (LogfileReader reader) : ILogLineSource
    {
        public int LineCount => reader.LineCount;

        public ColumnizerLib.ILogLineMemory GetLineMemory (int lineNum) => reader.GetLogLineMemory(lineNum);

        public string GetCurrentFileName (int lineNum) => reader.GetLogFileNameForLine(lineNum);
    }
}