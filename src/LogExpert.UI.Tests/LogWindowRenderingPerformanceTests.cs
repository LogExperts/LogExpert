using System.Diagnostics;
using System.Globalization;
using System.Reflection;
using System.Runtime.Versioning;

using LogExpert.Core.Classes.Columnizer;
using LogExpert.Core.Classes.Highlight;
using LogExpert.Core.Config;
using LogExpert.Core.Entities;
using LogExpert.Core.Interfaces;
using LogExpert.UI.Controls.LogTabWindow;
using LogExpert.UI.Controls.LogWindow;

using NUnit.Framework;

namespace LogExpert.UI.Tests;

// Times what the user waits for in a real Log Window with a large file. Results: docs/performance/log-window-rendering.md.
// LOGEXPERT_BENCH_LINES sets the number of lines, LOGEXPERT_BENCH_DIR where the generated log is written, LOGEXPERT_BENCH_FONT
// the font.
[TestFixture]
[Explicit("Rendering performance of a large file in a real window")]
[Apartment(ApartmentState.STA)]
[NonParallelizable]
[SupportedOSPlatform("windows")]
public sealed class LogWindowRenderingPerformanceTests : IDisposable
{
    private static readonly TimeSpan _timeout = TimeSpan.FromSeconds(60);

    private readonly int _lineCount = int.Parse(Environment.GetEnvironmentVariable("LOGEXPERT_BENCH_LINES") ?? "8500000", CultureInfo.InvariantCulture);
    private string _directory = null!;
    private string _fileName = null!;
    private Settings _settings = null!;
    private LogTabWindow? _window;
    private WinFormsSynchronizationScope? _synchronization;
    private TimeSpan _longestFreeze;

    [SetUp]
    public void SetUp ()
    {
        _synchronization = new WinFormsSynchronizationScope();
        _directory = Path.Join(Environment.GetEnvironmentVariable("LOGEXPERT_BENCH_DIR") ?? Path.GetTempPath(), "LogExpertRendering" + Guid.NewGuid().ToString("N"));
        _ = Directory.CreateDirectory(_directory);
        _fileName = Path.Join(_directory, "large.log");
        using (var writer = new StreamWriter(_fileName, false, new System.Text.UTF8Encoding(false), 1 << 20))
        {
            string[] levels = ["DEBUG", "INFO", "DEBUG", "WARN", "DEBUG", "INFO", "ERROR", "DEBUG"];
            for (var i = 0; i < _lineCount; i++)
            {
                writer.WriteLine($"2026-01-01 10:{i / 60_000 % 60:D2}:{i / 1000 % 60:D2}.{i % 1000:D3} {levels[i % levels.Length]} worker-{i % 16} request {i} took {i % 977} ms, status=ok");
            }
        }

        _settings = new Settings();
        _settings.Preferences.MultiFileOptions = new MultiFileOptions();
        _settings.Preferences.AskForClose = false;
        _settings.Preferences.OpenLastFiles = false;
        _settings.Preferences.SaveSessions = false;
        _settings.Preferences.ShowMarkerBar = true;
        _settings.Preferences.FontName = Environment.GetEnvironmentVariable("LOGEXPERT_BENCH_FONT") ?? "Courier New";
        _settings.Preferences.ColumnizerMaskList = [new ColumnizerMaskEntry { Mask = "large.log", ColumnizerName = new TimestampColumnizer().GetName() }];
        _settings.Preferences.HighlightGroupList = [new HighlightGroup
        {
            GroupName = "[Default]",
            HighlightEntryList =
            [
                new HighlightEntry { SearchText = "ERROR", IsCaseSensitive = true, BackgroundColor = Color.Red },
                new HighlightEntry { SearchText = "WARN", BackgroundColor = Color.Orange },
                new HighlightEntry { SearchText = "FATAL", BackgroundColor = Color.Purple },
                new HighlightEntry { SearchText = "exception", BackgroundColor = Color.Yellow },
                new HighlightEntry { SearchText = @"timeout after \d+", IsRegex = true, BackgroundColor = Color.LightBlue },
                new HighlightEntry { SearchText = @"took 9\d\d ms", IsRegex = true, BackgroundColor = Color.Pink },
                new HighlightEntry { SearchText = @"worker-\d+", IsRegex = true, IsWordMatch = true, ForegroundColor = Color.Blue },
                new HighlightEntry { SearchText = "status", IsWordMatch = true, BackgroundColor = Color.LightGreen }
            ]
        }];
        _ = PluginRegistry.PluginRegistry.Create(_directory, 50);
    }

    [TearDown]
    public void TearDown ()
    {
        if (_window != null)
        {
            _window.LogExpertProxy = null;
            _window.Close();
            _window.Dispose();
            _window = null;
        }

        _synchronization?.Dispose();
        Directory.Delete(_directory, true);
    }

    public void Dispose () => _window?.Dispose();

    [Test]
    public void LargeFile_ReportsWhatTheUserWaitsFor ()
    {
        _window = new LogTabWindow([], 1, false, new ConfigManagerStub(_settings, _directory)) { ShowInTaskbar = false, Opacity = 0, Size = new Size(1920, 1080) };
        _window.Show();
        PumpUntil(() => _window.IsHandleCreated);

        var timer = Stopwatch.StartNew();
        _longestFreeze = TimeSpan.Zero;
        _window.LoadFiles([_fileName]);
        PumpUntil(() => _window.CurrentLogWindow != null);
        var log = _window.CurrentLogWindow!;
        var loaded = Task.Run(log.WaitForLoadingFinished);
        PumpUntil(() => loaded.IsCompleted);
        Report("open the file until its lines are shown", timer.Elapsed);

        var grid = (DataGridView)log.Controls.Find("dataGridView", true)[0];
        Assert.That(LastDisplayedLine(grid), Is.EqualTo(_lineCount), "the end of the file is shown");
        log.FollowTailChanged(false, false);
        PumpFor(TimeSpan.FromSeconds(2));

        var page = grid.DisplayedRowCount(false);
        Report($"repaint the {page} visible lines", Median(30, _ => grid.Refresh()));
        Report("scroll by one page", Median(30, i => ScrollTo(grid, (_lineCount / 4) + (i * page))));
        Report("scroll by three lines", Median(30, i => ScrollTo(grid, (_lineCount / 2) + (i * 3))));
        Report("jump to the end", Median(5, i => ScrollTo(grid, i % 2 == 0 ? _lineCount - page : _lineCount / 2)));
        Report("jump to a distant line and select it", Median(5, i => log.GotoLine(i % 2 == 0 ? _lineCount - 10 : 10)));

        log.FollowTailChanged(true, false);
        PumpFor(TimeSpan.FromSeconds(1));
        var appended = _lineCount;
        _longestFreeze = TimeSpan.Zero;
        Report("follow the file: one new line", Median(5, _ =>
        {
            File.AppendAllText(_fileName, $"2026-01-01 11:00:00.000 INFO worker-1 appended line {appended++}\r\n");
            PumpUntil(() => LastDisplayedLine(grid) == appended);
            grid.Update();
        }));
        Report("  longest freeze of the UI meanwhile", _longestFreeze);

        log.FollowTailChanged(false, false);
        Report("change the columnizer", Median(3, i => log.ForceColumnizer(i % 2 == 0 ? new SquareBracketColumnizer() : new TimestampColumnizer())));
        TestContext.Progress.WriteLine($"managed memory: {GC.GetTotalMemory(true) / 1_048_576.0:F0} MB");
    }

    // With the scroll bar of the whole file, if the grid has one: then it holds only some of the lines. By name, so that this test
    // also builds on versions without it.
    private static void ScrollTo (DataGridView grid, int line)
    {
        const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
        if (grid.GetType().GetProperty("FileScrollBar", flags)?.GetValue(grid) is ScrollBar { Visible: true } scrollBar)
        {
            _ = typeof(ScrollBar).GetMethod("OnScroll", flags)!.Invoke(scrollBar, [new ScrollEventArgs(ScrollEventType.EndScroll, line)]);
        }
        else
        {
            grid.FirstDisplayedScrollingRowIndex = line;
        }

        grid.Update();
    }

    // Number in the line number column, 0 without rows.
    private static int LastDisplayedLine (DataGridView grid)
    {
        var row = grid.FirstDisplayedScrollingRowIndex + grid.DisplayedRowCount(true) - 1;
        return row < 0 || grid[1, row].Value?.ToString() is not { } number ? 0 : int.Parse(number, CultureInfo.InvariantCulture);
    }

    private static TimeSpan Median (int count, Action<int> action)
    {
        var times = new List<TimeSpan>(count);
        for (var i = 0; i < count; i++)
        {
            var timer = Stopwatch.StartNew();
            action(i);
            times.Add(timer.Elapsed);
        }

        return times.Order().ElementAt(count / 2);
    }

    private static void Report (string operation, TimeSpan time)
    {
        TestContext.Progress.WriteLine(string.Create(CultureInfo.InvariantCulture, $"{operation,-45} {time.TotalMilliseconds,9:F1} ms"));
    }

    private void PumpFor (TimeSpan duration)
    {
        var timer = Stopwatch.StartNew();
        PumpUntil(() => timer.Elapsed > duration);
    }

    private void PumpUntil (Func<bool> condition)
    {
        var timer = Stopwatch.StartNew();
        while (!condition())
        {
            Assert.That(timer.Elapsed, Is.LessThan(_timeout), "Timed out waiting for the Log Window");
            var pump = Stopwatch.StartNew();
            Application.DoEvents();
            _longestFreeze = pump.Elapsed > _longestFreeze ? pump.Elapsed : _longestFreeze;
            Thread.Sleep(1);
        }
    }

    // Not a mock: painting reads the settings for every cell, and an intercepted call takes longer than that.
    private sealed class ConfigManagerStub (Settings settings, string directory) : IConfigManager
    {
        public event EventHandler<Core.EventArguments.ConfigChangedEventArgs> ConfigChanged
        {
            add { }
            remove { }
        }

        public Settings Settings => settings;

        public string PortableModeDir => directory;

        public string PortableConfigDir => directory;

        public string ConfigDir => directory;

        public string PortableModeSettingsFileName => string.Empty;

        public string PortableSessionDir => directory;

        public string ActiveSessionDir => directory;

        public string ActiveConfigDir => directory;

        public void Initialize (string applicationStartupPath, Rectangle virtualScreenBounds) { }

        public void Export (FileInfo fileInfo, SettingsFlags highlightSettings) { }

        public void Export (FileInfo fileInfo) { }

        public ImportResult Import (FileInfo fileInfo, ExportImportFlags importFlags) => throw new NotSupportedException();

        public void ImportHighlightSettings (FileInfo fileInfo, ExportImportFlags importFlags) { }

        public void Save (SettingsFlags flags) { }

        public void AddToFileHistory (string fileName) { }

        public void ClearFileHistory () { }

        public void ClearLastOpenFilesList () { }

        public void CopyConfigToPortable () { }

        public void MoveConfigFromPortable () { }
    }
}