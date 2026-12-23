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
public class LogfileReaderXmlModeTests
{
    private string _tempFile;

    [SetUp]
    public void Setup ()
    {
        _tempFile = Path.GetTempFileName();
        _ = PluginRegistry.PluginRegistry.Create(Path.GetDirectoryName(_tempFile)!, 500);
    }

    [TearDown]
    public void Cleanup ()
    {
        if (File.Exists(_tempFile))
        {
            File.Delete(_tempFile);
        }
    }

    [Test]
    public void ReadFiles_XmlMode_ReadsOneLinePerEvent ()
    {
        File.WriteAllText(_tempFile,
            "<log4j:event logger=\"a\">first</log4j:event>\n<log4j:event logger=\"b\">second</log4j:event>\n",
            Encoding.UTF8);

        using var reader = CreateXmlReader();
        reader.ReadFiles();

        Assert.That(reader.LineCount, Is.EqualTo(2));
        Assert.That(reader.GetLogLineMemory(0)?.FullLine.ToString(), Does.Contain("first"));
        Assert.That(reader.GetLogLineMemory(1)?.FullLine.ToString(), Does.Contain("second"));
    }

    // An evicted buffer is read again through ReReadBuffer.
    [Test]
    public void GetLogLineMemory_XmlMode_ReReadsEvictedBuffer ()
    {
        File.WriteAllText(_tempFile,
            "<log4j:event logger=\"a\">first</log4j:event>\n<log4j:event logger=\"b\">second</log4j:event>\n",
            Encoding.UTF8);

        using var reader = CreateXmlReader();
        reader.ReadFiles();

        foreach (var buffer in reader.BufferIndex.EnumerateBuffers())
        {
            buffer.EvictContent();
        }

        Assert.That(reader.GetLogLineMemory(0)?.FullLine.ToString(), Does.Contain("first"));
        Assert.That(reader.GetLogLineMemory(1)?.FullLine.ToString(), Does.Contain("second"));
    }

    // Issue #757: characters outside the BMP and invalid bytes were counted with too many bytes, so buffers after the
    // first one started at the wrong place in the file.
    [Test]
    public void GetLogLineMemory_XmlMode_ReReadsEvictedBuffersAtTheRightPlace ([Values] XmlContent content)
    {
        File.WriteAllBytes(_tempFile, CreateEvents(content, count: 1_000));

        using var reader = CreateXmlReader(linesPerBuffer: 200);
        reader.ReadFiles();

        var buffers = reader.BufferIndex.EnumerateBuffers().ToList();
        Assert.That(buffers, Has.Count.GreaterThan(3));

        var linesBefore = ReadLines(reader);
        Assert.That(linesBefore, Has.Count.EqualTo(1_000));

        foreach (var buffer in buffers)
        {
            buffer.EvictContent();
        }

        Assert.That(ReadLines(reader), Is.EqualTo(linesBefore));

        static List<string> ReadLines (LogfileReader reader)
        {
            return [.. Enumerable.Range(0, reader.LineCount).Select(line => reader.GetLogLineMemory(line)?.FullLine.ToString())];
        }
    }

    // Issue #757: the file seemed to be smaller than what had been read, so every append looked like a new file.
    [Test]
    public void Monitoring_XmlMode_GrowingFile_TakesGrowthPathNotNewFile ([Values] XmlContent content)
    {
        File.WriteAllBytes(_tempFile, CreateEvents(content, count: 100));

        using var loadingFinished = new ManualResetEventSlim(false);
        var newFileReported = false;
        var progressReporterMock = new Mock<ILoadProgressReporter>();
        _ = progressReporterMock
            .Setup(reporter => reporter.ReportLoadingFinished())
            .Callback(() => loadingFinished.Set());
        _ = progressReporterMock
            .Setup(reporter => reporter.ReportNewFile(It.IsAny<string>(), It.IsAny<long>(), It.IsAny<long>()))
            .Callback(() => Volatile.Write(ref newFileReported, true));

        using var reader = CreateXmlReader(progressReporter: progressReporterMock.Object);
        reader.StartMonitoring();
        Assert.That(loadingFinished.Wait(TimeSpan.FromSeconds(5)), Is.True, "Initial load did not finish");
        Assert.That(reader.FileSize, Is.EqualTo(new FileInfo(_tempFile).Length), "Size read after the initial load");

        File.AppendAllText(_tempFile, "<log4j:event logger=\"n\">appended</log4j:event>\n");

        var newLength = new FileInfo(_tempFile).Length;
        Assert.That(SpinWait.SpinUntil(() => reader.FileSize == newLength || Volatile.Read(ref newFileReported), TimeSpan.FromSeconds(5)), Is.True, "Growth was not read");
        Assert.Multiple(() =>
        {
            Assert.That(Volatile.Read(ref newFileReported), Is.False, "Growth was mistaken for a new file");
            Assert.That(reader.LineCount, Is.EqualTo(101));
            Assert.That(reader.GetLogLineMemory(100)?.FullLine.ToString(), Does.Contain("appended"));
        });
    }

    // The reader waits less than half a second for the rest of an event. A slower logger must not lose it.
    [Test]
    public void Monitoring_XmlMode_EventCompletedAfterTheWait_IsRead ([Values(0, 1)] int eventsBefore)
    {
        var before = string.Concat(Enumerable.Repeat("<log4j:event logger=\"a\">first</log4j:event>\n", eventsBefore));
        File.WriteAllText(_tempFile, before + "<log4j:event logger=\"b\">sec");

        using var loadingFinished = new ManualResetEventSlim(false);
        var progressReporterMock = new Mock<ILoadProgressReporter>();
        _ = progressReporterMock
            .Setup(reporter => reporter.ReportLoadingFinished())
            .Callback(() => loadingFinished.Set());

        using var reader = CreateXmlReader(progressReporter: progressReporterMock.Object);
        reader.StartMonitoring();
        Assert.That(loadingFinished.Wait(TimeSpan.FromSeconds(5)), Is.True, "Initial load did not finish");
        Assert.That(reader.LineCount, Is.EqualTo(eventsBefore));

        File.AppendAllText(_tempFile, "ond</log4j:event>\n");

        Assert.That(SpinWait.SpinUntil(() => reader.LineCount == eventsBefore + 1, TimeSpan.FromSeconds(5)), Is.True, "The completed event was not read");
        Assert.That(reader.GetLogLineMemory(eventsBefore)?.FullLine.ToString(), Is.EqualTo("<log4j:event logger=\"b\">second</log4j:event>"));
    }

    // While an event is incomplete, the reader stays at its start. A new file that is larger than that, but smaller than
    // the old one, must not look like growth.
    [Test]
    public void Monitoring_XmlMode_FileReplacedWhileAnEventIsIncomplete_ReportsNewFile ()
    {
        const string EVENT = "<log4j:event logger=\"a\">old</log4j:event>\n";
        File.WriteAllText(_tempFile, EVENT + "<log4j:event logger=\"b\">" + new string('x', 1_000));

        using var loadingFinished = new ManualResetEventSlim(false);
        using var newFileReported = new ManualResetEventSlim(false);
        var progressReporterMock = new Mock<ILoadProgressReporter>();
        _ = progressReporterMock
            .Setup(reporter => reporter.ReportLoadingFinished())
            .Callback(() => loadingFinished.Set());
        _ = progressReporterMock
            .Setup(reporter => reporter.ReportNewFile(It.IsAny<string>(), It.IsAny<long>(), It.IsAny<long>()))
            .Callback(() => newFileReported.Set());

        using var reader = CreateXmlReader(progressReporter: progressReporterMock.Object);
        reader.StartMonitoring();
        Assert.That(loadingFinished.Wait(TimeSpan.FromSeconds(5)), Is.True, "Initial load did not finish");

        File.WriteAllText(_tempFile, string.Concat(Enumerable.Repeat(EVENT.Replace("old", "new", StringComparison.Ordinal), 3)));

        Assert.That(newFileReported.Wait(TimeSpan.FromSeconds(5)), Is.True, "The new file was mistaken for growth");
    }

    public enum XmlContent
    {
        InvalidBytes,
        Emoji
    }

    private static byte[] CreateEvents (XmlContent content, int count)
    {
        byte[] special = content == XmlContent.InvalidBytes ? [0x80, 0x81, 0xFF] : [.. "🙂"u8];
        using var stream = new MemoryStream();
        for (var i = 0; i < count; i++)
        {
            stream.Write([.. Encoding.UTF8.GetBytes($"<log4j:event logger=\"{i}\">"), .. special, .. "</log4j:event>\n"u8]);
        }

        return stream.ToArray();
    }

    private LogfileReader CreateXmlReader (int linesPerBuffer = 500, ILoadProgressReporter progressReporter = null)
    {
        return new LogfileReader(
            _tempFile,
            new EncodingOptions { Encoding = Encoding.UTF8 },
            multiFile: false,
            bufferCount: 100,
            linesPerBuffer,
            new MultiFileOptions(),
            PluginRegistry.PluginRegistry.Instance,
            maximumLineLength: 500,
            progressReporter: progressReporter ?? NullProgressReporter.Instance)
        {
            IsXmlMode = true,
            XmlLogConfig = new PlainXmlConfig()
        };
    }

    private sealed class PlainXmlConfig : IXmlLogConfiguration
    {
        public string XmlStartTag => "<log4j:event";

        public string XmlEndTag => "</log4j:event>";

        public string Stylesheet => null;

        public string[] GetNamespaceDeclaration () => null;
    }
}