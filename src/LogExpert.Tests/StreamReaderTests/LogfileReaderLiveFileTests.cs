using System.Text;

using LogExpert.Core.Classes.Log;
using LogExpert.Core.Entities;
using LogExpert.Core.Interfaces;

using NUnit.Framework;

namespace LogExpert.Tests.StreamReaderTests;

// Another program writes, renames and recreates the file while the reader loads and follows it.
[TestFixture]
internal sealed class LogfileReaderLiveFileTests
{
    private const int LINE_COUNT = 50_000;
    private static readonly TimeSpan _timeout = TimeSpan.FromSeconds(10);

    private string _testDirectory = null!;
    private string _logFile = null!;
    private int _nextLine;

    [SetUp]
    public void SetUp ()
    {
        _testDirectory = Path.Join(Path.GetTempPath(), "LogExpertTests", Guid.NewGuid().ToString());
        _ = Directory.CreateDirectory(_testDirectory);
        _logFile = Path.Join(_testDirectory, "app.log");
        _nextLine = 0;
        _ = PluginRegistry.PluginRegistry.Create(_testDirectory, 50);
    }

    [TearDown]
    public void TearDown ()
    {
        Directory.Delete(_testDirectory, recursive: true);
    }

    [Test]
    public void WrittenDuringAndAfterTheLoad_EveryLineArrivesOnce ([Values] bool indexed)
    {
        WriteNewFile(_logFile, LINE_COUNT);
        var reporter = new RecordingReporter();
        using var stopWriting = new CancellationTokenSource();
        var writer = Task.Run(() =>
        {
            while (!stopWriting.IsCancellationRequested)
            {
                Append(NextLines(20));
                Thread.Sleep(1);
            }
        });
        using var reader = CreateReader(indexed, reporter);

        reader.StartMonitoring();
        WaitFor(() => reporter.IsFinished, "Initial load did not finish");
        Thread.Sleep(500);
        stopWriting.Cancel();
        writer.Wait();

        WaitFor(() => reader.LineCount == _nextLine, "Appended lines are missing");
        AssertConsecutiveLines(reader, firstNumber: 0);
        Assert.That(reader.FileSize, Is.EqualTo(new FileInfo(_logFile).Length));
        Assert.That(reporter.NewFileCount, Is.Zero, "Growth was mistaken for a new file");
        reader.StopMonitoring();
    }

    [Test]
    public void WrittenInHalfLines_NoTextIsLost ([Values] bool indexed)
    {
        WriteNewFile(_logFile, LINE_COUNT);
        var reporter = new RecordingReporter();
        using var reader = CreateReader(indexed, reporter);
        reader.StartMonitoring();
        WaitFor(() => reporter.IsFinished, "Initial load did not finish");

        for (var i = 0; i < 3; i++)
        {
            var line = NextLines(1);
            foreach (var part in new[] { line[..6], line[6..] })
            {
                Append(part);
                WaitFor(() => reader.FileSize == new FileInfo(_logFile).Length, "Part of a line was not read");
            }
        }

        var text = string.Concat(Enumerable.Range(0, reader.LineCount).Select(i => reader.GetLogLineMemory(i).FullLine.ToString()));
        Assert.That(text, Is.EqualTo(File.ReadAllText(_logFile).ReplaceLineEndings(string.Empty)));
        reader.StopMonitoring();
    }

    [Test]
    public void RenamedAndRecreated_AsksForAReload ([Values] bool indexed)
    {
        WriteNewFile(_logFile, LINE_COUNT);
        var reporter = new RecordingReporter();
        using var reader = CreateReader(indexed, reporter);
        reader.StartMonitoring();
        WaitFor(() => reporter.IsFinished, "Initial load did not finish");

        Roll(newFileLines: 100);

        WaitFor(() => reporter.NewFileCount > 0, "The new file was not noticed");
        reader.StopMonitoring();
        using var reloaded = CreateReader(indexed, new RecordingReporter());
        reloaded.ReadFiles();
        Assert.That(reloaded.LineCount, Is.EqualTo(100));
        AssertConsecutiveLines(reloaded, firstNumber: LINE_COUNT);
    }

    [Test]
    public void RenamedAndRecreatedDuringTheLoad_AsksForAReload ([Values] bool indexed)
    {
        WriteNewFile(_logFile, LINE_COUNT);
        var reporter = new RecordingReporter { OnFirstProgress = () => Roll(newFileLines: 100) };
        using var reader = CreateReader(indexed, reporter);

        reader.StartMonitoring();

        WaitFor(() => reporter.NewFileCount > 0, "The new file was not noticed");
        Assert.That(reporter.ProgressError, Is.Null, "The reader blocked the rename");
        reader.StopMonitoring();
    }

    [Test]
    public void MultiFile_RolledWhileWritten_KeepsAllLinesInOrder ([Values] bool indexed)
    {
        const int rolls = 3;
        WriteNewFile($"{_logFile}.1", LINE_COUNT / 5);
        WriteNewFile(_logFile, LINE_COUNT / 5);
        var reporter = new RecordingReporter();
        using var reader = CreateReader(indexed, reporter, multiFile: true);
        var noticedRolls = 0;
        reader.FileSizeChanged += (_, args) => noticedRolls += args.IsRollover ? 1 : 0;
        reader.StartMonitoring();
        WaitFor(() => reporter.IsFinished, "Initial load did not finish");

        for (var roll = 1; roll <= rolls; roll++)
        {
            // The reader tells a new file by its smaller size, so it must have seen more than the 50 lines of the next file.
            Append(NextLines(400));
            WaitFor(() => reader.LineCount == _nextLine, "Appended lines are missing");

            // Not read before the roll: these lines must turn up in the renamed file.
            Append(NextLines(5));
            Roll(newFileLines: 50);
            WaitFor(() => Volatile.Read(ref noticedRolls) == roll, "A roll was not noticed");
        }

        Append(NextLines(20));

        WaitFor(() => reader.LineCount == _nextLine, "Lines are missing");
        Assert.That(reader.GetLogFileInfoList(), Has.Count.EqualTo(2 + rolls));
        AssertConsecutiveLines(reader, firstNumber: 0);
        reader.StopMonitoring();
    }

    private string NextLines (int count)
    {
        var text = new StringBuilder();
        for (var i = 0; i < count; i++)
        {
            _ = text.Append("line ").Append(_nextLine++).Append(" of a live log\r\n");
        }

        return text.ToString();
    }

    private void WriteNewFile (string path, int lines)
    {
        File.WriteAllText(path, NextLines(lines));
    }

    private void Append (string text)
    {
        using var stream = new FileStream(_logFile, FileMode.Append, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete);
        stream.Write(Encoding.UTF8.GetBytes(text));
    }

    private void Roll (int newFileLines)
    {
        for (var i = 9; i >= 0; i--)
        {
            var file = i == 0 ? _logFile : $"{_logFile}.{i}";
            if (File.Exists(file))
            {
                File.Move(file, $"{_logFile}.{i + 1}");
            }
        }

        WriteNewFile(_logFile, newFileLines);
    }

    private static void WaitFor (Func<bool> condition, string message)
    {
        Assert.That(SpinWait.SpinUntil(condition, _timeout), Is.True, message);
    }

    private static void AssertConsecutiveLines (LogfileReader reader, int firstNumber)
    {
        var lines = Enumerable.Range(0, reader.LineCount).Select(i => reader.GetLogLineMemory(i)?.FullLine.ToString());
        Assert.That(lines, Is.EqualTo(Enumerable.Range(firstNumber, reader.LineCount).Select(number => $"line {number} of a live log")));
    }

    private LogfileReader CreateReader (bool indexed, RecordingReporter reporter, bool multiFile = false)
    {
        return new LogfileReader(_logFile, new EncodingOptions { Encoding = Encoding.UTF8 }, multiFile, bufferCount: 100, linesPerBuffer: 500,
            new MultiFileOptions { FormatPattern = "*$J(.)" }, PluginRegistry.PluginRegistry.Instance, maximumLineLength: 500, reporter)
        {
            IndexedLoadThreshold = indexed ? 0 : long.MaxValue,
            IndexBlockSize = 64 * 1024
        };
    }

    private sealed class RecordingReporter : ILoadProgressReporter
    {
        private int _progressCount;
        private volatile bool _isFinished;
        private volatile int _newFileCount;

        public Action? OnFirstProgress { get; init; }

        public Exception? ProgressError { get; private set; }

        public bool IsFinished => _isFinished;

        public int NewFileCount => _newFileCount;

        // Called by the loading threads, so the file is only partly read.
        public void ReportProgress (string fileName, long position, long fileLength)
        {
            if (Interlocked.Increment(ref _progressCount) != 1)
            {
                return;
            }

            try
            {
                OnFirstProgress?.Invoke();
            }
            catch (IOException ex)
            {
                ProgressError = ex;
            }
        }

        public void ReportComplete (string fileName, long position, long fileLength) { }

        public void ReportNewFile (string fileName, long position, long fileLength) => Interlocked.Increment(ref _newFileCount);

        public void ReportLoadingStarted (string fileName) { }

        public void ReportLoadingFinished () => _isFinished = true;

        public void Dispose () { }
    }
}