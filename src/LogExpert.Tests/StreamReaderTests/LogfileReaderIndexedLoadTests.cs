using System.Text;

using ColumnizerLib;

using LogExpert.Core.Classes.Log;
using LogExpert.Core.Classes.Log.ProgressReporters;
using LogExpert.Core.Entities;
using LogExpert.Core.Interfaces;

using Moq;

using NUnit.Framework;

namespace LogExpert.Tests.StreamReaderTests;

[TestFixture]
internal sealed class LogfileReaderIndexedLoadTests
{
    private const int LINES_PER_BUFFER = 50;

    private string _testDirectory = null!;
    private string _logFile = null!;

    [SetUp]
    public void SetUp ()
    {
        _testDirectory = Path.Join(Path.GetTempPath(), "LogExpertTests", Guid.NewGuid().ToString());
        _ = Directory.CreateDirectory(_testDirectory);
        _logFile = Path.Join(_testDirectory, "app.log");
        _ = PluginRegistry.PluginRegistry.Create(_testDirectory, 100);
    }

    [TearDown]
    public void TearDown ()
    {
        if (Directory.Exists(_testDirectory))
        {
            Directory.Delete(_testDirectory, recursive: true);
        }
    }

    private static IEnumerable<TestCaseData> Contents ()
    {
        foreach (var (name, encoding) in new (string, Encoding)[]
        {
            ("utf-8", new UTF8Encoding(false)), ("utf-8 BOM", new UTF8Encoding(true)), ("latin1", Encoding.Latin1),
            ("utf-16 LE", new UnicodeEncoding(false, true)), ("utf-16 BE", new UnicodeEncoding(true, true)), ("utf-32", new UTF32Encoding(false, false)), ("utf-32 BOM", new UTF32Encoding(false, true)), ("utf-32 BE BOM", new UTF32Encoding(true, true))
        })
        {
            foreach (var (endingName, endings) in new (string, string[])[]
            {
                ("LF", ["\n"]), ("CRLF", ["\r\n"]), ("CR", ["\r"]), ("mixed", ["\r\n", "\n", "\r", "\n\r", "\r\r\n"])
            })
            {
                foreach (var tail in new[] { "", "no newline at the end", "ends in CR\r", "\r\n\r\n" })
                {
                    yield return new TestCaseData(encoding, endings, tail)
                        .SetName($"{{m}}({name}, {endingName}, '{tail.Replace("\r", "\\r", StringComparison.Ordinal).Replace("\n", "\\n", StringComparison.Ordinal)}')");
                }
            }
        }
    }

    // The block size is far below the file size, so terminators fall on block boundaries in every alignment.
    [TestCaseSource(nameof(Contents))]
    public void IndexedLoad_GivesTheSameLinesAndSizeAsTheSequentialLoad (Encoding encoding, string[] endings, string tail)
    {
        var text = new StringBuilder();
        for (var i = 0; i < 1_500; i++)
        {
            _ = text.Append("line ").Append(i).Append(' ').Append('ä', i % 23).Append(endings[i % endings.Length]);
        }

        File.WriteAllText(_logFile, text.Append(tail).ToString(), encoding);

        AssertSameContent(encoding);
    }

    [Test]
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Unit Tests")]
    public void IndexedLoad_OfBinaryContent_GivesTheSameLinesAsTheSequentialLoad ()
    {
        var binary = new byte[100_000];
        new Random(639).NextBytes(binary);
        File.WriteAllBytes(_logFile, binary);

        AssertSameContent(Encoding.UTF8);
    }

    [Test]
    public void IndexedLoad_LinesLongerThanABlock_AreReadWhole ()
    {
        File.WriteAllLines(_logFile, Enumerable.Range(0, 200).Select(i => new string((char)('a' + (i % 26)), i % 3 == 0 ? 9_000 : 5)));

        AssertSameContent(Encoding.UTF8);
    }

    [Test]
    public void IndexedLoad_KeepsOnlyTheLastBufferInMemory ()
    {
        WriteNumberedLines(1_000);
        using var reader = CreateReader(Encoding.UTF8, indexed: true);

        reader.ReadFiles();

        var buffers = reader.BufferIndex.CreateSnapshot().Buffers;
        Assert.Multiple(() =>
        {
            Assert.That(buffers.Count(buffer => !buffer.IsDisposed), Is.EqualTo(1));
            Assert.That(buffers[^1].IsDisposed, Is.False);
            Assert.That(buffers.Max(buffer => buffer.LineCount), Is.LessThanOrEqualTo(LINES_PER_BUFFER));
        });
    }

    [Test]
    public void SmallFile_IsStillLoadedIntoMemory ()
    {
        WriteNumberedLines(1_000);
        using var reader = CreateReader(Encoding.UTF8, indexed: false);

        reader.ReadFiles();

        Assert.That(reader.BufferIndex.CreateSnapshot().Buffers.Any(buffer => buffer.IsDisposed), Is.False);
    }

    [Test]
    public void IndexedLoad_WithPreProcessColumnizer_StillDropsLines ()
    {
        WriteNumberedLines(1_000);
        var dropOdd = new Mock<IPreProcessColumnizerMemory>();
        _ = dropOdd.Setup(columnizer => columnizer.PreProcessLine(It.IsAny<ReadOnlyMemory<char>>(), It.IsAny<int>(), It.IsAny<int>()))
            .Returns((ReadOnlyMemory<char> line, int _, int realLine) => realLine % 2 == 0 ? line : ReadOnlyMemory<char>.Empty);
        using var reader = CreateReader(Encoding.UTF8, indexed: true);
        reader.PreProcessColumnizer = dropOdd.Object;

        reader.ReadFiles();

        Assert.That(reader.LineCount, Is.EqualTo(500));
        Assert.That(reader.GetLogLineMemory(499).FullLine.ToString(), Is.EqualTo("line 998"));
    }

    // The columnizer gets the line number in the file, so it can hide the first line of every file.
    [Test]
    public void PreProcessColumnizer_WithSeveralFiles_GetsTheLineNumbersOfEachFile ()
    {
        var second = Path.Join(_testDirectory, "second.log");
        File.WriteAllLines(_logFile, Enumerable.Range(0, 730).Select(i => $"first {i}"));
        File.WriteAllLines(second, Enumerable.Range(0, 410).Select(i => $"second {i}"));
        List<string> wrong = [];
        var dropFirst = new Mock<IPreProcessColumnizerMemory>();
        _ = dropFirst.Setup(columnizer => columnizer.PreProcessLine(It.IsAny<ReadOnlyMemory<char>>(), It.IsAny<int>(), It.IsAny<int>()))
            .Returns((ReadOnlyMemory<char> line, int _, int realLine) =>
            {
                if (!line.ToString().EndsWith($" {realLine}", StringComparison.Ordinal))
                {
                    wrong.Add($"{line} got {realLine}");
                }

                return realLine == 0 ? ReadOnlyMemory<char>.Empty : line;
            });
        using var reader = new LogfileReader([_logFile, second], new EncodingOptions { Encoding = Encoding.UTF8 }, 2, LINES_PER_BUFFER,
            new MultiFileOptions(), PluginRegistry.PluginRegistry.Instance, 500, NullProgressReporter.Instance)
        { PreProcessColumnizer = dropFirst.Object };

        reader.ReadFiles();
        reader.BufferIndex.EvictLeastRecentlyUsed();
        Assert.That(reader.BufferIndex.CreateSnapshot().Buffers.Any(buffer => buffer.IsDisposed), Is.True, "some buffers have to be read again");
        var texts = Enumerable.Range(0, reader.LineCount).Select(line => reader.GetLogLineMemory(line).FullLine.ToString()).ToList();

        Assert.That(wrong, Is.Empty);
        Assert.That(texts, Is.EqualTo(Enumerable.Range(1, 729).Select(i => $"first {i}").Concat(Enumerable.Range(1, 409).Select(i => $"second {i}"))));
    }

    // Without its own lines, the buffer of the second file knows only the number of dropped ones.
    [Test]
    public void PreProcessColumnizer_LinesAppendedToAFileWithOnlyDroppedLines_KeepTheirNumbers ([Values] bool isEvicted)
    {
        var second = Path.Join(_testDirectory, "second.log");
        File.WriteAllLines(_logFile, Enumerable.Range(0, 2_000).Select(i => $"first {i}"));
        File.WriteAllLines(second, ["second 0"]);
        var dropFirst = new Mock<IPreProcessColumnizerMemory>();
        _ = dropFirst.Setup(columnizer => columnizer.PreProcessLine(It.IsAny<ReadOnlyMemory<char>>(), It.IsAny<int>(), It.IsAny<int>()))
            .Returns((ReadOnlyMemory<char> line, int _, int realLine) => realLine == 0 ? ReadOnlyMemory<char>.Empty : line);
        using var reader = new LogfileReader([_logFile, second], new EncodingOptions { Encoding = Encoding.UTF8 }, 2, LINES_PER_BUFFER,
            new MultiFileOptions(), PluginRegistry.PluginRegistry.Instance, 500, NullProgressReporter.Instance, useExplicitFileList: true)
        { PreProcessColumnizer = dropFirst.Object };
        reader.StartMonitoring();
        Assert.That(() => reader.BufferIndex.BufferCount > 0 && reader.BufferIndex.CreateSnapshot().Buffers[^1].LineCount == 0, Is.True.After(10_000, 20), "the second file is read");
        Assert.That(reader.LineCount, Is.EqualTo(1_999));

        for (var i = 1; i <= 3; i++)
        {
            if (isEvicted)
            {
                reader.BufferIndex.GetLastBuffer().EvictContent();
            }

            File.AppendAllLines(second, [$"second {i}"]);
            Assert.That(() => reader.LineCount, Is.EqualTo(1_999 + i).After(5_000, 20));
            Assert.That(reader.GetLogLineMemory(1_998 + i).FullLine.ToString(), Is.EqualTo($"second {i}"));
        }

        reader.StopMonitoring();
    }

    // An event is never split, so a buffer can get more lines than its maximum.
    [TestCase(20)]
    [TestCase(1_000)]
    public void XmlEvent_LongerThanTheRestOfItsBuffer_KeepsAllItsLines (int longEventLines)
    {
        int[] lineCounts = [.. Enumerable.Repeat(1, 45), longEventLines, .. Enumerable.Repeat(1, 1_000), longEventLines];
        var expected = lineCounts.SelectMany((count, id) => Enumerable.Range(0, count).Select(line => $"event {id} line {line}")).ToList();
        File.WriteAllLines(_logFile, lineCounts.Select((count, id) =>
            $"<log4j:event logger=\"t\" timestamp=\"1000\" level=\"INFO\" thread=\"m\"><log4j:message>{string.Join("\r\n", Enumerable.Range(0, count).Select(line => $"event {id} line {line}|"))}</log4j:message></log4j:event>"));
        using var reader = new LogfileReader(_logFile, new EncodingOptions { Encoding = Encoding.UTF8 }, false, 2, LINES_PER_BUFFER, new MultiFileOptions(),
            PluginRegistry.PluginRegistry.Instance, 5_000)
        { IsXmlMode = true, XmlLogConfig = new Log4jXmlColumnizer.Log4jXmlColumnizer().GetXmlLogConfiguration() };

        reader.ReadFiles();
        Assert.That(reader.LineCount, Is.EqualTo(expected.Count));
        AssertLines();
        reader.BufferIndex.EvictLeastRecentlyUsed();
        Assert.That(reader.BufferIndex.CreateSnapshot().Buffers.Any(buffer => buffer.IsDisposed), Is.True, "some buffers have to be read again");
        AssertLines();

        void AssertLines ()
        {
            var wrong = expected.Where((text, line) => reader.GetLogLineMemory(line)?.FullLine.ToString().Contains($"{text}|", StringComparison.Ordinal) != true);
            Assert.That(wrong, Is.Empty);
        }
    }

    [Test]
    public void IndexedLoad_OfSeveralFiles_NumbersLinesAcrossFiles ()
    {
        var second = Path.Join(_testDirectory, "second.log");
        File.WriteAllLines(_logFile, Enumerable.Range(0, 730).Select(i => $"first {i}"));
        File.WriteAllLines(second, Enumerable.Range(0, 410).Select(i => $"second {i}"));
        using var reader = new LogfileReader([_logFile, second], new EncodingOptions { Encoding = Encoding.UTF8 }, 100, LINES_PER_BUFFER,
            new MultiFileOptions(), PluginRegistry.PluginRegistry.Instance, 500, NullProgressReporter.Instance)
        { IndexedLoadThreshold = 0, IndexBlockSize = 256 };

        reader.ReadFiles();

        Assert.Multiple(() =>
        {
            Assert.That(reader.LineCount, Is.EqualTo(1_140));
            Assert.That(reader.GetLogLineMemory(729).FullLine.ToString(), Is.EqualTo("first 729"));
            Assert.That(reader.GetLogLineMemory(730).FullLine.ToString(), Is.EqualTo("second 0"));
            Assert.That(reader.GetNextMultiFileLine(0), Is.EqualTo(730));
            Assert.That(reader.GetRealLineNumForVirtualLineNum(1_139), Is.EqualTo(409));
        });
    }

    [Test]
    public void IndexedLoad_ThenAppend_ContinuesTheLastBuffer ()
    {
        using var loaded = new ManualResetEventSlim(false);
        var reporter = new Mock<ILoadProgressReporter>();
        _ = reporter.Setup(progress => progress.ReportLoadingFinished()).Callback(loaded.Set);
        WriteNumberedLines(1_000);
        using var reader = CreateReader(Encoding.UTF8, indexed: true, reporter.Object);
        reader.StartMonitoring();
        Assert.That(loaded.Wait(TimeSpan.FromSeconds(5)), Is.True, "Initial load did not finish");

        File.AppendAllLines(_logFile, Enumerable.Range(1_000, 200).Select(i => $"line {i}"));

        Assert.That(SpinWait.SpinUntil(() => reader.LineCount == 1_200, TimeSpan.FromSeconds(5)), Is.True, "Append was not read");
        AssertNumberedLines(reader, 1_200);
        reader.StopMonitoring();
    }

    [Test]
    public void EmptyFile_ThatGrowsPastTheThreshold_IsReadIntoItsExistingBuffer ()
    {
        using var loaded = new ManualResetEventSlim(false);
        var reporter = new Mock<ILoadProgressReporter>();
        _ = reporter.Setup(progress => progress.ReportLoadingFinished()).Callback(loaded.Set);
        File.WriteAllText(_logFile, string.Empty);
        using var reader = CreateReader(Encoding.UTF8, indexed: true, reporter.Object);
        reader.StartMonitoring();
        Assert.That(loaded.Wait(TimeSpan.FromSeconds(5)), Is.True, "Initial load did not finish");

        WriteNumberedLines(1_000);

        Assert.That(SpinWait.SpinUntil(() => reader.LineCount == 1_000, TimeSpan.FromSeconds(5)), Is.True, "Growth was not read");
        AssertNumberedLines(reader, 1_000);
        reader.StopMonitoring();
    }

    [Test]
    public void IndexedLoad_ThenRollover_GivesTheSameLinesAsTheSequentialLoad ()
    {
        string RolledFile (int index) => index == 0 ? _logFile : $"{_logFile}.{index}";
        for (var i = 0; i < 3; i++)
        {
            File.WriteAllLines(RolledFile(i), Enumerable.Range(0, 500 + i).Select(line => $"file {i} line {line}"));
        }

        using var sequential = CreateReader(Encoding.UTF8, indexed: false, multiFile: true);
        using var indexed = CreateReader(Encoding.UTF8, indexed: true, multiFile: true);
        sequential.ReadFiles();
        indexed.ReadFiles();
        Assert.That(indexed.LineCount, Is.EqualTo(1_503));

        for (var i = 2; i >= 0; i--)
        {
            File.Move(RolledFile(i), RolledFile(i + 1));
        }

        File.WriteAllLines(_logFile, Enumerable.Range(0, 300).Select(line => $"new file line {line}"));
        var sequentialOffset = sequential.ShiftBuffers();
        var indexedOffset = indexed.ShiftBuffers();

        Assert.Multiple(() =>
        {
            Assert.That(indexedOffset, Is.EqualTo(sequentialOffset));
            Assert.That(indexed.LineCount, Is.EqualTo(1_803));
            Assert.That(ReadAll(indexed), Is.EqualTo(ReadAll(sequential)));
        });
    }

    // The line array was exactly one entry too short when the lines per buffer matched an array pool size.
    [TestCase(false)]
    [TestCase(true)]
    public void Load_WithLinesPerBufferOfAPoolSize_LosesNoLine (bool indexed)
    {
        WriteNumberedLines(1_000);
        using var reader = CreateReader(Encoding.UTF8, indexed, linesPerBuffer: 64);

        reader.ReadFiles();

        Assert.That(reader.LineCount, Is.EqualTo(1_000));
        AssertNumberedLines(reader, 1_000);
    }

    private void WriteNumberedLines (int count)
    {
        File.WriteAllLines(_logFile, Enumerable.Range(0, count).Select(i => $"line {i}"));
    }

    private static void AssertNumberedLines (LogfileReader reader, int count)
    {
        var lines = Enumerable.Range(0, count).Select(i => reader.GetLogLineMemory(i)?.FullLine.ToString()).ToArray();
        Assert.That(lines, Is.EqualTo(Enumerable.Range(0, count).Select(i => $"line {i}")));
    }

    private void AssertSameContent (Encoding encoding)
    {
        using var sequential = CreateReader(encoding, indexed: false);
        using var indexed = CreateReader(encoding, indexed: true);
        sequential.ReadFiles();
        indexed.ReadFiles();

        Assert.Multiple(() =>
        {
            Assert.That(indexed.BufferIndex.CreateSnapshot().Buffers.Any(buffer => buffer.IsDisposed), Is.True, "The file was not indexed");
            Assert.That(indexed.LineCount, Is.EqualTo(sequential.LineCount));
            Assert.That(indexed.FileSize, Is.EqualTo(sequential.FileSize));
            Assert.That(ReadAll(indexed), Is.EqualTo(ReadAll(sequential)));
        });
    }

    private static string?[] ReadAll (LogfileReader reader)
    {
        return [.. Enumerable.Range(0, reader.LineCount).Select(i => reader.GetLogLineMemory(i)?.FullLine.ToString())];
    }

    private LogfileReader CreateReader (Encoding encoding, bool indexed, ILoadProgressReporter? reporter = null, int linesPerBuffer = LINES_PER_BUFFER, bool multiFile = false)
    {
        return new LogfileReader(_logFile, new EncodingOptions { Encoding = encoding }, multiFile, bufferCount: 100, linesPerBuffer,
            new MultiFileOptions { FormatPattern = "*$J(.)" }, PluginRegistry.PluginRegistry.Instance, maximumLineLength: 500, reporter ?? NullProgressReporter.Instance)
        {
            IndexedLoadThreshold = indexed ? 0 : long.MaxValue,
            IndexBlockSize = 256
        };
    }
}