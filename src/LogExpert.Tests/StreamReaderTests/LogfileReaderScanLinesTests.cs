using System.Drawing;
using System.Text;

using ColumnizerLib;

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

using Moq;

using NUnit.Framework;

namespace LogExpert.Tests.StreamReaderTests;

[TestFixture]
internal sealed class LogfileReaderScanLinesTests
{
    private const int LINE_COUNT = 20_000;

    private string _logFile = null!;
    private LogfileReader _reader = null!;

    [SetUp]
    public void SetUp ()
    {
        _logFile = Path.GetTempFileName();
        _ = PluginRegistry.PluginRegistry.Create(Path.GetTempPath(), 500);
        // Long enough for several batches.
        File.WriteAllLines(_logFile, Enumerable.Range(0, LINE_COUNT).Select(i => $"line {i} {(i % 7 == 0 ? "ERROR" : "info")} code={i % 11} {new string('x', 300)}"));
        _reader = CreateReader();
        _reader.ReadFiles();
    }

    [TearDown]
    public void TearDown ()
    {
        _reader.Dispose();
        File.Delete(_logFile);
    }

    [Test]
    public void ScanLines_ReturnsEveryLineInOrder ([Values(0, 137)] int startLine, [Values(LINE_COUNT, 12_345)] int endLine)
    {
        var result = _reader.ScanLines(startLine, endLine, NumberAndText, null, CancellationToken.None);

        Assert.That(result, Is.Not.Null);
        Assert.Multiple(() =>
        {
            Assert.That(result!.Error, Is.Null);
            Assert.That(result.EndLine, Is.EqualTo(endLine));
            Assert.That(result.Results, Is.EqualTo(Enumerable.Range(startLine, endLine - startLine).Select(i => (i, Text(i)))));
        });
    }

    [Test]
    public void ScanLines_ReadsResidentBuffersFromMemory ()
    {
        using var reader = CreateReader(indexed: false);
        reader.ReadFiles();
        File.WriteAllText(_logFile, "the file was replaced");

        var result = reader.ScanLines(0, LINE_COUNT, NumberAndText, null, CancellationToken.None);

        Assert.That(result!.Results.Select(line => line.Item1), Is.EqualTo(Enumerable.Range(0, LINE_COUNT)));
    }

    [Test]
    public void ScanLines_DoesNotFillTheBufferCache ()
    {
        _ = _reader.ScanLines(0, LINE_COUNT, NumberAndText, null, CancellationToken.None);

        Assert.That(_reader.BufferIndex.CreateSnapshot().Buffers.Count(buffer => !buffer.IsDisposed), Is.EqualTo(1));
    }

    [Test]
    public void ScanLines_EvaluatorFails_ReturnsTheResultsBeforeTheFirstFailingLine ()
    {
        var result = _reader.ScanLines<int>(0, LINE_COUNT, () => (int lineNumber, ILogLineMemory? _, out int found) =>
        {
            found = lineNumber;
            return lineNumber < 15_000 ? true : throw new FormatException(lineNumber.ToString(System.Globalization.CultureInfo.InvariantCulture));
        }, null, CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(result!.Error, Is.InstanceOf<FormatException>().With.Message.EqualTo("15000"));
            Assert.That(result.EndLine, Is.EqualTo(15_000));
            Assert.That(result.Results, Is.EqualTo(Enumerable.Range(0, 15_000)));
        });
    }

    [Test]
    public void ScanLines_Cancelled_Throws ()
    {
        using var cancellation = new CancellationTokenSource();

        Assert.That(() => _reader.ScanLines<int>(0, LINE_COUNT, () => (int lineNumber, ILogLineMemory? _, out int found) =>
        {
            found = lineNumber;
            cancellation.Cancel();
            return true;
        }, null, cancellation.Token), Throws.InstanceOf<OperationCanceledException>());
    }

    [Test]
    public void ScanLines_ContentThatMustBeReadInOrder_IsRefused ()
    {
        using var preProcessing = CreateReader();
        preProcessing.PreProcessColumnizer = Mock.Of<IPreProcessColumnizerMemory>();
        preProcessing.ReadFiles();
        using var xml = CreateReader();
        xml.IsXmlMode = true;

        Assert.Multiple(() =>
        {
            Assert.That(preProcessing.ScanLines(0, preProcessing.LineCount, NumberAndText, null, CancellationToken.None), Is.Null);
            Assert.That(xml.ScanLines(0, LINE_COUNT, NumberAndText, null, CancellationToken.None), Is.Null);
            Assert.That(_reader.ScanLines(0, LINE_COUNT + 1, NumberAndText, null, CancellationToken.None), Is.Null, "Lines beyond the end");
        });
    }

    [Test]
    public async Task MarkerScan_FindsTheSameMarkersAsLineByLine ()
    {
        var criteria = MarkerCriteria.ForHighlights(
        [
            new HighlightEntry { SearchText = @"code=[37]\b", IsRegex = true, BackgroundColor = Color.Blue },
            new HighlightEntry { SearchText = "error", BackgroundColor = Color.Red },
            new HighlightEntry { SearchText = "code=5", IsWordMatch = true, BackgroundColor = Color.Green }
        ]);
        using var parallel = new MarkerIndex();
        using var serial = new MarkerIndex();
        parallel.Reset(_reader, criteria);
        serial.Reset(LineByLine(_reader), criteria);

        await Task.WhenAll(parallel.UpdateAsync(LINE_COUNT), serial.UpdateAsync(LINE_COUNT)).ConfigureAwait(false);

        Assert.Multiple(() =>
        {
            Assert.That(parallel.Snapshot.Error, Is.Null);
            Assert.That(parallel.Snapshot.ScannedLineCount, Is.EqualTo(LINE_COUNT));
            Assert.That(parallel.Snapshot.Matches, Is.EqualTo(serial.Snapshot.Matches).And.Not.Empty);
        });
    }

    [Test]
    public async Task HideLineScan_HidesTheSameLinesAsLineByLine ()
    {
        HighlightEntry[] rules = [new() { SearchText = "error", IsHideLine = true }, new() { SearchText = "code=[24] ", IsRegex = true, IsHideLine = true }];
        using var parallel = new LineVisibilityTracker(_reader.GetLogLineMemory, ((IBufferPinning)_reader).PinRange, () => _reader);
        using var serial = new LineVisibilityTracker(_reader.GetLogLineMemory, ((IBufferPinning)_reader).PinRange);

        parallel.Load(LINE_COUNT, rules);
        serial.Load(LINE_COUNT, rules);
        await Task.WhenAll(parallel.WhenIdle(), serial.WhenIdle()).ConfigureAwait(false);

        Assert.That(parallel.Map.HiddenCount, Is.GreaterThan(0));
        Assert.That(Enumerable.Range(0, LINE_COUNT).Where(parallel.Map.IsHidden), Is.EqualTo(Enumerable.Range(0, LINE_COUNT).Where(serial.Map.IsHidden)));
    }

    [Test]
    public void BookmarkScan_SetsTheSameBookmarksAsLineByLine ()
    {
        HighlightEntry[] entries =
        [
            new() { SearchText = "ERROR", IsSetBookmark = true, BookmarkComment = "at $L" },
            new() { SearchText = "code=(8|9) ", IsRegex = true, IsSetBookmark = true, BookmarkComment = "code" }
        ];

        var parallel = HighlightBookmarkScanner.Scan(LINE_COUNT, _reader.GetLogLineMemory, entries, _logFile, scanner: _reader);
        var serial = HighlightBookmarkScanner.Scan(LINE_COUNT, _reader.GetLogLineMemory, entries, _logFile);

        Assert.That(parallel.Select(bookmark => (bookmark.LineNum, bookmark.Text, bookmark.SourceHighlightText)),
            Is.EqualTo(serial.Select(bookmark => (bookmark.LineNum, bookmark.Text, bookmark.SourceHighlightText))).And.Not.Empty);
    }

    [Test]
    public void Search_FindsTheSameLineAsLineByLine ([Values("line 17123 ", "line 3 ", "CODE=9 xxx", "nowhere")] string text, [Values] bool isRegex, [Values] bool isForward,
        [Values(0, 9_000, LINE_COUNT - 1)] int currentLine)
    {
        var search = new SearchParams { SearchText = text, IsRegex = isRegex, IsForward = isForward, CurrentLine = currentLine };

        var parallel = LogSearcher.Find(search, _reader, CancellationToken.None);
        var serial = LogSearcher.Find(search, LineByLine(_reader), CancellationToken.None);

        Assert.That(parallel, Is.EqualTo(serial));
    }

    [Test]
    public void ScanLines_FileCannotBeRead_ReportsTheError ()
    {
        using var lockedByAnotherProcess = new FileStream(_logFile, FileMode.Open, FileAccess.ReadWrite, FileShare.None);

        var result = _reader.ScanLines(0, LINE_COUNT, NumberAndText, null, CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(result!.Error, Is.InstanceOf<IOException>());
            Assert.That(result.EndLine, Is.Zero);
        });
    }

    [Test]
    public async Task FileCannotBeRead_BackgroundReadersFail_AndPaintingGetsNoLines ()
    {
        await using var lockedByAnotherProcess = new FileStream(_logFile, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        var lineSource = new Mock<ILogLineSource>();
        _ = lineSource.Setup(source => source.LineCount).Returns(LINE_COUNT);
        _ = lineSource.Setup(source => source.GetLineMemory(It.IsAny<int>())).Returns((int line) => _reader.GetLogLineMemory(line));

        var filterRun = new SerialFilterEngine().Run(new FilterParams { SearchText = "ERROR" }, new ColumnizerCallback(lineSource.Object), CancellationToken.None);

        Assert.That(filterRun.Outcome, Is.EqualTo(FilterRunOutcome.Failed));
        Assert.That(filterRun.Error, Is.InstanceOf<IOException>());
        Assert.That(_reader.GetLogLineMemories(0, 3), Is.EqualTo(new ILogLineMemory?[3]));
        Assert.That(await _reader.GetLogLineMemoryWithWait(0).ConfigureAwait(false), Is.Null);
        Assert.That(LogSearcher.Find(new SearchParams { SearchText = "ERROR", IsForward = true }, _reader, CancellationToken.None).Outcome, Is.EqualTo(SearchOutcome.NotFound));
    }

    [Test]
    public void ScanLines_FewLines_AreLeftToTheCaller ()
    {
        Assert.That(_reader.ScanLines(LINE_COUNT - 10, LINE_COUNT, NumberAndText, null, CancellationToken.None), Is.Null);
    }

    [Test]
    public void Search_ScanRefusedOrFailed_ContinuesLineByLineWithoutRetryingForEveryLine ([Values] bool isForward, [Values] bool fails)
    {
        var scans = 0;
        var mock = new Mock<ILogfileReader>();
        _ = mock.Setup(source => source.LineCount).Returns(LINE_COUNT);
        _ = mock.Setup(source => source.GetLogLineMemory(It.IsAny<int>())).Returns((int line) => _reader.GetLogLineMemory(line));
        _ = mock.As<IParallelLineScanner>()
            .Setup(source => source.ScanLines(It.IsAny<int>(), It.IsAny<int>(), It.IsAny<Func<LineEvaluator<int>>>(), It.IsAny<Action<int>?>(), It.IsAny<CancellationToken>()))
            .Returns((int start, int _, Func<LineEvaluator<int>> _, Action<int>? _, CancellationToken _) =>
            {
                scans++;
                return fails ? new LineScanResult<int>([], start, new IOException()) : null;
            });
        var search = new SearchParams { SearchText = "line 10000 ", IsForward = isForward, CurrentLine = isForward ? 0 : LINE_COUNT - 1 };

        var result = LogSearcher.Find(search, mock.Object, CancellationToken.None);

        Assert.That(result, Is.EqualTo(new SearchResult(SearchOutcome.Found, 10_000, false)));
        Assert.That(scans, Is.EqualTo(1));
    }

    [Test]
    public async Task MarkerScan_WithColumns_UsesOneSplitterPerThread ()
    {
        var criteria = MarkerCriteria.ForHighlights([new HighlightEntry { SearchText = "^ERROR$", IsWordMatch = true, IsRegex = true, BackgroundColor = Color.Red }]);
        var overlaps = 0;
        Func<int, ILogLineMemory, IReadOnlyList<ITextValueMemory>> CreateSplitter ()
        {
            var busy = 0;
            return (lineNumber, line) =>
            {
                if (Interlocked.Exchange(ref busy, 1) == 1)
                {
                    _ = Interlocked.Increment(ref overlaps);
                }

                var columns = line.FullLine.ToString().Split(' ').Select(text => (ITextValueMemory)new LogLine(text, lineNumber)).ToArray();
                Volatile.Write(ref busy, 0);
                return columns;
            };
        }

        using var index = new MarkerIndex();
        index.Reset(_reader, criteria, CreateSplitter);
        await index.UpdateAsync(LINE_COUNT).ConfigureAwait(false);

        Assert.Multiple(() =>
        {
            Assert.That(overlaps, Is.Zero);
            Assert.That(index.Snapshot.Error, Is.Null);
            Assert.That(index.Snapshot.Matches.Select(match => match.LineNumber), Is.EqualTo(Enumerable.Range(0, LINE_COUNT).Where(i => i % 7 == 0)));
        });
    }

    [Test]
    public async Task LineByLinePass_LoadsBuffersAhead_WhichAreEvictedBeforeUsedOnes ()
    {
        using var reader = CreateReader(bufferCount: 10);
        reader.ReadFiles();
        int[] ResidentStartLines () => [.. reader.BufferIndex.CreateSnapshot().Buffers.Where(buffer => !buffer.IsDisposed).Select(buffer => buffer.StartLine)];

        // Two neighbouring buffers of 100 lines: the second one shows that the pass moves forward.
        await Task.Run(() => (reader.GetLogLineMemory(0), reader.GetLogLineMemory(100))).ConfigureAwait(false);
        var loaded = ResidentStartLines();
        reader.BufferIndex.EvictLeastRecentlyUsed();

        Assert.That(loaded, Has.Length.GreaterThan(30));
        Assert.That(ResidentStartLines(), Is.SupersetOf(new[] { 0, 100 }).And.Length.LessThan(loaded.Length));
    }

    // Lookups read a buffer's line count without its content lock, so it must not change while the buffer is reloaded.
    [Test]
    public void ConcurrentReads_WhileBuffersAreEvicted_NeverMissALine ()
    {
        using var reader = CreateReader(bufferCount: 10);
        reader.ReadFiles();
        using var stop = new CancellationTokenSource();
        var eviction = Task.Run(() =>
        {
            while (!stop.IsCancellationRequested)
            {
                reader.BufferIndex.EvictLeastRecentlyUsed();
            }
        });

        var missing = 0;
        _ = Parallel.For(0, 8, worker =>
        {
            for (var i = 0; i < LINE_COUNT; i++)
            {
                var lineNumber = worker % 2 == 0 ? i : LINE_COUNT - 1 - i;
                if (reader.GetLogLineMemory(lineNumber)?.LineNumber != lineNumber)
                {
                    _ = Interlocked.Increment(ref missing);
                }
            }
        });
        stop.Cancel();
        eviction.Wait();

        Assert.That(missing, Is.Zero);
    }

    private static string Text (int i) => $"line {i} {(i % 7 == 0 ? "ERROR" : "info")} code={i % 11} {new string('x', 300)}";

    private static LineEvaluator<(int, string)> NumberAndText ()
    {
        return (int lineNumber, ILogLineMemory? line, out (int, string) result) =>
        {
            result = (line!.LineNumber, line.FullLine.ToString());
            return lineNumber == line.LineNumber;
        };
    }

    private static ILogfileReader LineByLine (LogfileReader reader)
    {
        var mock = new Mock<ILogfileReader>();
        _ = mock.Setup(source => source.LineCount).Returns(() => reader.LineCount);
        _ = mock.Setup(source => source.GetLogLineMemory(It.IsAny<int>())).Returns((int line) => reader.GetLogLineMemory(line));
        return mock.Object;
    }

    private LogfileReader CreateReader (bool indexed = true, int bufferCount = 100)
    {
        return new LogfileReader(_logFile, new EncodingOptions { Encoding = Encoding.UTF8 }, multiFile: false, bufferCount, linesPerBuffer: 100,
            new MultiFileOptions(), PluginRegistry.PluginRegistry.Instance, maximumLineLength: 500, NullProgressReporter.Instance)
        {
            IndexedLoadThreshold = indexed ? 0 : long.MaxValue
        };
    }
}