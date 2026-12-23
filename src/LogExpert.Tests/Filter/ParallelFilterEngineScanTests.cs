using System.Drawing;
using System.Text;

using ColumnizerLib;

using LogExpert.Core.Callback;
using LogExpert.Core.Classes.Columnizer;
using LogExpert.Core.Classes.Filter;
using LogExpert.Core.Classes.Highlight;
using LogExpert.Core.Classes.Log;
using LogExpert.Core.Classes.Log.ProgressReporters;
using LogExpert.Core.Classes.Marker;
using LogExpert.Core.Entities;
using LogExpert.Core.Interfaces;

using Moq;

using NUnit.Framework;

namespace LogExpert.Tests.Filter;

// The parallel engine with a real reader, whose lines it evaluates straight from the file. The serial engine is the reference.
[TestFixture]
public sealed class ParallelFilterEngineScanTests
{
    private const int LINE_COUNT = 20_000;
    private static readonly ColumnizerCallback _columnizerCallback = new(Mock.Of<ILogLineSource>());

    private string _logFile = null!;
    private LogfileReader _reader = null!;
    private CountingLineSource _source = null!;

    [SetUp]
    public void SetUp ()
    {
        _logFile = Path.GetTempFileName();
        _ = PluginRegistry.PluginRegistry.Create(Path.GetTempPath(), 500);
        // With repeated lines, empty lines (the first one, too) and lines without a time.
        File.WriteAllLines(_logFile, Enumerable.Range(0, LINE_COUNT).Select(i => (i % 50) switch
        {
            0 => "",
            7 => "error in module 7",
            8 or 9 => "ERROR in module 7",
            20 => "   stack trace of module 3",
            _ => $"2026-01-01 10:{i / 60 % 60:D2}:{i % 60:D2}.{i % 1000:D3} {(i % 11 == 0 ? "WARN" : "INFO")} module {i % 13} code={i % 17} {new string('x', 200)}"
        }));
        _reader = new LogfileReader(_logFile, new EncodingOptions { Encoding = Encoding.UTF8 }, multiFile: false, bufferCount: 10, linesPerBuffer: 100,
            new MultiFileOptions(), PluginRegistry.PluginRegistry.Instance, maximumLineLength: 500, NullProgressReporter.Instance)
        {
            IndexedLoadThreshold = 0
        };
        _reader.ReadFiles();
        _source = new CountingLineSource(_reader);
    }

    [TearDown]
    public void TearDown ()
    {
        _reader.Dispose();
        File.Delete(_logFile);
    }

    private static IEnumerable<TestCaseData> Filters ()
    {
        static TestCaseData Case (string name, bool isScanned, FilterParams filterParams, params int[] columns)
        {
            foreach (var column in columns)
            {
                filterParams.ColumnRestrict = true;
                filterParams.ColumnList.Add(column);
            }

            return new TestCaseData(filterParams, isScanned).SetName($"Run_FindsTheSameAsTheSerialEngine({name})");
        }

        yield return Case("text", true, new FilterParams { SearchText = "error" });
        yield return Case("case-sensitive", true, new FilterParams { SearchText = "ERROR", IsCaseSensitive = true });
        yield return Case("regex", true, new FilterParams { SearchText = @"module 1\d code=\d ", IsRegex = true });
        yield return Case("case-sensitive regex", true, new FilterParams { SearchText = "^ERROR", IsRegex = true, IsCaseSensitive = true });
        yield return Case("inverted", true, new FilterParams { SearchText = "module", IsInvert = true });
        yield return Case("every line", true, new FilterParams { SearchText = "nowhere", IsInvert = true, SpreadBefore = 3, SpreadBehind = 3 });
        yield return Case("no hit", true, new FilterParams { SearchText = "nowhere" });
        yield return Case("no text", true, new FilterParams { SearchText = "" });
        yield return Case("fuzzy", true, new FilterParams { SearchText = "stock", FuzzyValue = 3 });
        yield return Case("spread", true, new FilterParams { SearchText = "ERROR", SpreadBefore = 4, SpreadBehind = 60 });
        yield return Case("largest spread", true, new FilterParams { SearchText = "stack", SpreadBefore = 99, SpreadBehind = 99 });
        yield return Case("column", true, new FilterParams { SearchText = "10:05" }, 1);
        yield return Case("exact column", true, new FilterParams { SearchText = "2026-01-01", ExactColumnMatch = true }, 0);
        yield return Case("empty column is a hit", true, new FilterParams { SearchText = "10:05", EmptyColumnHit = true }, 1);
        yield return Case("empty column uses the previous content", false, new FilterParams { SearchText = "10:05", EmptyColumnUsePrev = true }, 1);
        yield return Case("range", false, new FilterParams { SearchText = "stack", RangeSearchText = "error", IsRangeSearch = true });
        yield return Case("inverted range", false, new FilterParams { SearchText = "stack", RangeSearchText = "error", IsRangeSearch = true, IsInvert = true });
        yield return Case("range across several chunks", false, new FilterParams { SearchText = "10:01:01.061", RangeSearchText = "10:59:59", IsRangeSearch = true, IsInvert = true });
        yield return Case("highlighted lines", true, Highlighted("", new HighlightEntry { SearchText = "module 1", BackgroundColor = Color.Red },
            new HighlightEntry { SearchText = "^error", IsRegex = true, IsBold = true }));
        yield return Case("highlighted lines with text", true, Highlighted("code=5", new HighlightEntry { SearchText = "module 1", BackgroundColor = Color.Red }));
        yield return Case("highlighted word in a column", true, Highlighted("", new HighlightEntry { SearchText = "^10:05", IsRegex = true, IsWordMatch = true, ForegroundColor = Color.Red }));
        yield return Case("range with the same start and end", false, new FilterParams { SearchText = "stack", RangeSearchText = "stack", IsRangeSearch = true });
    }

    [TestCaseSource(nameof(Filters))]
    public void Run_FindsTheSameAsTheSerialEngine (FilterParams filterParams, bool isScanned)
    {
        filterParams.CurrentColumnizer = new TimestampColumnizer();
        if (filterParams.IsRegex)
        {
            filterParams.CreateRegex();
        }

        var expected = new SerialFilterEngine().Run(filterParams, new ColumnizerCallback(_source), CancellationToken.None);
        Assert.That(expected.HitLines, filterParams is { SearchText: "", OnlyHighlightedLines: false } || (filterParams.SearchText == "nowhere" && !filterParams.IsInvert) ? Is.Empty : Is.Not.Empty, "the case tests nothing");

        _source.LinesRead = 0;
        AssertEqual(new ParallelFilterEngine(chunkCount: 7, _reader).Run(filterParams, new ColumnizerCallback(_source), CancellationToken.None), expected);
        Assert.That(_source.LinesRead, isScanned ? Is.Zero : Is.EqualTo(LINE_COUNT), "lines read through the buffer cache");

        // In chunks, as for a file that can not be scanned.
        AssertEqual(new ParallelFilterEngine(chunkCount: 7).Run(filterParams, new ColumnizerCallback(_source), CancellationToken.None), expected);
    }

    private static FilterParams Highlighted (string searchText, params HighlightEntry[] rules)
    {
        return new FilterParams
        {
            SearchText = searchText,
            OnlyHighlightedLines = true,
            HighlightCriteria = MarkerCriteria.ForHighlights(rules),
            HighlightColumns = () => (_, line) => new TimestampColumnizer().SplitLine(_columnizerCallback, line).ColumnValues
        };
    }

    private static void AssertEqual (FilterRun run, FilterRun expected)
    {
        Assert.Multiple(() =>
        {
            Assert.That(run.Outcome, Is.EqualTo(FilterRunOutcome.Completed));
            Assert.That(run.HitLines, Is.EqualTo(expected.HitLines));
            Assert.That(run.ResultLines, Is.EqualTo(expected.ResultLines));
        });
    }

    // The tail filter continues with it.
    [TestCase(0, 0)]
    [TestCase(4, 60)]
    public void Run_KeepsTheHistoryOfTheSerialEngine (int spreadBefore, int spreadBehind)
    {
        var filterParams = new FilterParams { SearchText = "ERROR", SpreadBefore = spreadBefore, SpreadBehind = spreadBehind };

        var run = new ParallelFilterEngine(_reader).Run(filterParams, new ColumnizerCallback(_source), CancellationToken.None);

        Assert.That(run.History, Is.EqualTo(new SerialFilterEngine().Run(filterParams, new ColumnizerCallback(_source), CancellationToken.None).History));
    }

    [Test]
    public void Run_LeavesTheBufferCacheEmpty ()
    {
        _ = new ParallelFilterEngine(_reader).Run(new FilterParams { SearchText = "ERROR" }, new ColumnizerCallback(_source), CancellationToken.None);

        Assert.That(_reader.BufferIndex.CreateSnapshot().Buffers.Count(buffer => !buffer.IsDisposed), Is.LessThanOrEqualTo(1));
    }

    [Test]
    public void Run_ReportsProgress_UpToTheLineCount ()
    {
        List<int> reports = [];
        // Slow enough for more than one report.
        var filterParams = EveryLine(lineNumber => Thread.Sleep(lineNumber % 100 == 0 ? 20 : 0));

        _ = new ParallelFilterEngine(_reader).Run(filterParams, new ColumnizerCallback(_source), CancellationToken.None, new Progress(reports.Add));

        Assert.That(reports, Is.Not.Empty.And.Ordered);
        Assert.That(reports, Has.All.InRange(0, LINE_COUNT));
    }

    [Test]
    public void Run_Cancelled_KeepsTheHitsFoundSoFar ()
    {
        using var cancellation = new CancellationTokenSource();
        var evaluated = 0;
        var filterParams = EveryLine(_ =>
        {
            if (Interlocked.Increment(ref evaluated) == 5_000)
            {
                cancellation.Cancel();
            }
        });

        var run = new ParallelFilterEngine(_reader).Run(filterParams, new ColumnizerCallback(_source), cancellation.Token);

        Assert.Multiple(() =>
        {
            Assert.That(run.Outcome, Is.EqualTo(FilterRunOutcome.Cancelled));
            Assert.That(run.HitLines, Has.Count.InRange(1, LINE_COUNT - 1));
            Assert.That(run.HitLines, Is.Ordered.And.Unique);
            Assert.That(run.ResultLines, Is.EqualTo(run.HitLines));
        });
    }

    [Test]
    public void Run_FailingCondition_KeepsTheHitsBeforeIt ()
    {
        var filterParams = EveryLine(lineNumber =>
        {
            if (lineNumber == 15_000)
            {
                throw new FormatException("line 15000");
            }
        });

        var run = new ParallelFilterEngine(_reader).Run(filterParams, new ColumnizerCallback(_source), CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(run.Outcome, Is.EqualTo(FilterRunOutcome.Failed));
            Assert.That(run.Error, Is.InstanceOf<FormatException>().With.Message.EqualTo("line 15000"));
            Assert.That(run.HitLines, Is.EqualTo(Enumerable.Range(0, 15_000)));
        });
    }

    [Test]
    public void Run_ReaderThatCanNotScan_FiltersLineByLine ()
    {
        var run = new ParallelFilterEngine(Mock.Of<IParallelLineScanner>()).Run(new FilterParams { SearchText = "stack" }, new ColumnizerCallback(_source), CancellationToken.None);

        Assert.That(run.HitLines, Has.Count.EqualTo(LINE_COUNT / 50));
        Assert.That(_source.LinesRead, Is.EqualTo(LINE_COUNT));
    }

    private sealed class Progress (Action<int> report) : IProgress<int>
    {
        public void Report (int value) => report(value);
    }

    private sealed class CountingLineSource (LogfileReader reader) : ILogLineSource
    {
        private int _linesRead;

        public int LinesRead
        {
            get => _linesRead;
            set => _linesRead = value;
        }

        public int LineCount => reader.LineCount;

        public ILogLineMemory GetLineMemory (int lineNum)
        {
            _ = Interlocked.Increment(ref _linesRead);
            return reader.GetLogLineMemory(lineNum);
        }

        public string GetCurrentFileName (int lineNum) => reader.GetLogFileNameForLine(lineNum);
    }

    // Every line is a hit, by its empty column.
    private static FilterParams EveryLine (Action<int> onLine)
    {
        var columnizer = new Mock<ILogLineMemoryColumnizer>();
        _ = columnizer.Setup(c => c.SplitLine(It.IsAny<ILogLineMemoryColumnizerCallback>(), It.IsAny<ILogLineMemory>()))
            .Returns((ILogLineMemoryColumnizerCallback callback, ILogLineMemory line) =>
            {
                onLine(callback.LineNum);
                return new ColumnizedLogLine { LogLine = line, ColumnValues = [new Column { FullValue = ReadOnlyMemory<char>.Empty }] };
            });
        var filterParams = new FilterParams { SearchText = "x", EmptyColumnHit = true, ColumnRestrict = true, CurrentColumnizer = columnizer.Object };
        filterParams.ColumnList.Add(0);
        return filterParams;
    }
}