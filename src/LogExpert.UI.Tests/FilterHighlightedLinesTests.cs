using System.Diagnostics;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Runtime.ExceptionServices;
using System.Runtime.Versioning;

using ColumnizerLib;

using LogExpert.Core.Classes.Highlight;
using LogExpert.Core.Config;
using LogExpert.Core.Entities;
using LogExpert.Core.Interfaces;
using LogExpert.UI.Controls.LogTabWindow;
using LogExpert.UI.Controls.LogWindow;

using Moq;

using NUnit.Framework;

namespace LogExpert.UI.Tests;

[TestFixture]
[Apartment(ApartmentState.STA)]
[NonParallelizable]
[SupportedOSPlatform("windows")]
public sealed class FilterHighlightedLinesTests : IDisposable
{
    private const int LINE_COUNT = 30;

    private string _directory = null!;
    private string _fileName = null!;
    private Settings _settings = null!;
    private Mock<IConfigManager> _config = null!;
    private LogTabWindow? _window;
    private Exception? _uiException;
    private WinFormsSynchronizationScope? _synchronization;

    [SetUp]
    public void SetUp ()
    {
        _synchronization = new WinFormsSynchronizationScope();
        _uiException = null;
        _directory = Path.Join(Path.GetTempPath(), "LogExpertFilterHighlightedTests", Guid.NewGuid().ToString("N"));
        _ = Directory.CreateDirectory(_directory);
        _fileName = Path.Join(_directory, "filter.log");
        File.WriteAllLines(_fileName, Enumerable.Range(0, LINE_COUNT).Select(Text));
        _settings = new Settings();
        _settings.Preferences.MultiFileOptions = new MultiFileOptions();
        _settings.Preferences.FollowTail = true;
        _settings.Preferences.AskForClose = false;
        _settings.Preferences.AutoPick = false;
        _settings.Preferences.OpenLastFiles = false;
        _settings.Preferences.SaveSessions = false;
        _settings.Preferences.SaveLocation = SessionSaveLocation.SameDir;
        _settings.Preferences.HighlightGroupList = [Group("errors", "ERROR"), Group("warnings", "WARN")];
        _config = new Mock<IConfigManager>();
        _ = _config.Setup(config => config.Settings).Returns(_settings);
        _ = _config.Setup(config => config.ActiveConfigDir).Returns(_directory);
        _ = _config.Setup(config => config.ActiveSessionDir).Returns(_directory);
        _ = PluginRegistry.PluginRegistry.Create(_directory, 50);
        Application.ThreadException += OnUiException;
    }

    [TearDown]
    public void TearDown ()
    {
        _settings.Preferences.SaveSessions = false;
        try
        {
            CloseWindow();
        }
        finally
        {
            Application.ThreadException -= OnUiException;
            _synchronization?.Dispose();
        }

        Directory.Delete(_directory, true);
    }

    public void Dispose ()
    {
        _window?.Dispose();
        _synchronization?.Dispose();
    }

    [Test]
    public void WithoutSearchText_ShowsAllHighlightedLines ()
    {
        var log = Open("errors");

        Filter(log, "", onlyHighlighted: true);

        WaitForLines(log, Lines(0));
    }

    [Test]
    public void WithSearchText_ShowsHighlightedLinesThatMatch ()
    {
        var log = Open("errors");

        Filter(log, "disk 1", onlyHighlighted: true);

        WaitForLines(log, 12, 15, 18);
    }

    [Test]
    public void SwitchedOffAgain_WithoutSearchText_ClearsTheResult ()
    {
        var log = Open("errors");
        Filter(log, "", onlyHighlighted: true);
        WaitForLines(log, Lines(0));

        Filter(log, "", onlyHighlighted: false);

        WaitForLines(log);
    }

    [Test]
    public void AnotherHighlightGroup_FiltersAgain ()
    {
        var log = Open("errors");
        Filter(log, "", onlyHighlighted: true);
        WaitForLines(log, Lines(0));

        log.SetCurrentHighlightGroup("warnings");

        WaitForLines(log, Lines(1));
    }

    [Test]
    public void AnotherHighlightGroup_LeavesTheFocusInTheLogView ()
    {
        var log = Open("errors");
        Filter(log, "", onlyHighlighted: true);
        WaitForLines(log, Lines(0));
        Assert.That(ActiveControl(log), Is.SameAs(FilterGrid(log)), "a filter that the user starts moves the focus to its result");
        _ = Find<DataGridView>(log, "dataGridView").Focus();

        log.SetCurrentHighlightGroup("warnings");

        WaitForLines(log, Lines(1));
        Assert.That(ActiveControl(log), Is.SameAs(Find<DataGridView>(log, "dataGridView")));
    }

    [Test]
    public void AnotherHighlightGroup_IgnoresTextThatWasNotSearchedYet ()
    {
        var log = Open("errors");
        Filter(log, "1", onlyHighlighted: true);
        WaitForLines(log, 12, 15, 18, 21);
        Find<ComboBox>(log, "filterComboBox").Text = "(";
        Find<CheckBox>(log, "filterRegexCheckBox").Checked = true;

        log.SetCurrentHighlightGroup("warnings");

        WaitForLines(log, 1, 10, 13, 16, 19);
        Assert.That(Find<ComboBox>(log, "filterComboBox").Text, Is.EqualTo("("));
    }

    [Test]
    public void AnotherHighlightGroup_DoesNotStartAFilterWithoutTheOption ()
    {
        var log = Open("errors");
        Filter(log, "INFO", onlyHighlighted: false);
        WaitForLines(log, Lines(2));

        AssertNoNewRun(log, () => log.SetCurrentHighlightGroup("warnings"));
    }

    [Test]
    public void AnotherHighlightGroup_AfterAnInvalidRegex_RunsTheLastValidFilter ()
    {
        var log = Open("errors");
        Filter(log, "1", onlyHighlighted: true);
        WaitForLines(log, 12, 15, 18, 21);
        Find<CheckBox>(log, "filterRegexCheckBox").Checked = true;
        Filter(log, "(", onlyHighlighted: true);

        log.SetCurrentHighlightGroup("warnings");

        WaitForLines(log, 1, 10, 13, 16, 19);
    }

    [Test]
    public void ChangedSettings_WithTheSameRules_DoNotFilterAgain ()
    {
        var log = Open("errors");
        Filter(log, "", onlyHighlighted: true);
        WaitForLines(log, Lines(0));

        AssertNoNewRun(log, () =>
        {
            _settings.Preferences.HighlightGroupList[0].HighlightEntryList[0].BackgroundColor = Color.Blue;
            _window!.NotifySettingsChanged(null!, SettingsFlags.HighlightSettings);
        });
    }

    // The columnizer changes its column list when a line has new fields.
    [Test]
    public void RuleInWordMode_InALogWithChangingFields_FindsAllLines ()
    {
        const int LINES = 60_000;
        File.WriteAllLines(_fileName, Enumerable.Range(0, LINES).Select(i => $$"""{"level":"{{(i % 3 == 0 ? "error" : "info")}}","field{{i / 500}}":{{i}}}"""));
        _settings.Preferences.HighlightGroupList = [new HighlightGroup
        {
            GroupName = "word",
            HighlightEntryList = [new HighlightEntry { SearchText = "^error$", IsRegex = true, IsWordMatch = true, BackgroundColor = Color.Red }]
        }];
        var log = Open("word");
        log.ForceColumnizer(new JsonColumnizer.JsonColumnizer());

        Filter(log, "", onlyHighlighted: true);

        PumpUntil(() => FilterGrid(log).RowCount > 0 && Find<Button>(log, "filterSearchButton").Enabled);
        Assert.That(FilterGrid(log).RowCount, Is.EqualTo(LINES / 3));
    }

    [Test]
    public void EditedHighlightGroup_FiltersAgain ()
    {
        var log = Open("errors");
        Filter(log, "", onlyHighlighted: true);
        WaitForLines(log, Lines(0));

        _settings.Preferences.HighlightGroupList[0].HighlightEntryList[0].SearchText = "INFO";
        _window!.NotifySettingsChanged(null!, SettingsFlags.HighlightSettings);

        WaitForLines(log, Lines(2));
    }

    [TestCase(1)]
    [TestCase(2)]
    public void AnotherHighlightGroup_WhileFilterTabsAreWritten_FiltersAfterwards (int tabs)
    {
        const int LINES = 300_000;
        File.WriteAllLines(_fileName, Enumerable.Range(0, LINES).Select(Text));
        var log = Open("errors");
        Filter(log, "", onlyHighlighted: true);
        PumpUntil(() => FilterGrid(log).RowCount == LINES / 3 && Find<Button>(log, "filterSearchButton").Enabled);

        for (var i = 0; i < tabs; i++)
        {
            FilterToTab(log);
        }

        log.SetCurrentHighlightGroup("warnings");

        PumpUntil(() => _window!.CurrentLogWindow is { FilterPipe: not null });
        var tab = _window!.CurrentLogWindow;
        WaitForLoaded(tab);
        Assert.That(tab.GatherSessionSnapshot().LineCount, Is.EqualTo(LINES / 3));
        PumpUntil(() => FilterGrid(log).RowCount == LINES / 3 && ShownLines(log, 3).SequenceEqual([1, 4, 7]));
    }

    [Test]
    public void FilterTab_KeepsTheRulesItStartedWith ()
    {
        var log = Open("errors");
        Filter(log, "", onlyHighlighted: true);
        WaitForLines(log, Lines(0));
        FilterToTab(log);
        PumpUntil(() => _window!.CurrentLogWindow is { FilterPipe: not null });
        var tab = _window!.CurrentLogWindow;
        WaitForLoaded(tab);
        log.SetCurrentHighlightGroup("warnings");
        WaitForLines(log, Lines(1));

        File.AppendAllLines(_fileName, ["WARN new", "ERROR new"]);

        WaitForLines(log, [.. Lines(1), LINE_COUNT]);
        PumpUntil(() => tab.GatherSessionSnapshot().LineCount == LINE_COUNT / 3 + 1);
        Assert.That(tab.FilterPipe.GetOriginalLineNum(LINE_COUNT / 3), Is.EqualTo(LINE_COUNT + 1));
    }

    [Test]
    public void QuickChangesOfTheHighlightGroup_ShowOnlyTheLinesOfTheLastOne ()
    {
        const int LINES = 300_000;
        File.WriteAllLines(_fileName, Enumerable.Range(0, LINES).Select(Text));
        var log = Open("errors");
        Filter(log, "", onlyHighlighted: true);

        foreach (var group in new[] { "warnings", "errors", "warnings", "errors", "warnings" })
        {
            log.SetCurrentHighlightGroup(group);
            PumpFor(TimeSpan.FromMilliseconds(15));
        }

        PumpUntil(() => FilterGrid(log).RowCount > 0 && Find<Button>(log, "filterSearchButton").Enabled);
        PumpFor(TimeSpan.FromMilliseconds(500));
        Assert.That(FilterGrid(log).RowCount, Is.EqualTo(LINES / 3));
        Assert.That(ShownLines(log, 5), Is.EqualTo(new[] { 1, 4, 7, 10, 13 }));
    }

    [Test]
    public void NewLines_AreAddedIfTheyAreHighlighted ()
    {
        var log = Open("errors");
        Find<CheckBox>(log, "filterTailCheckBox").Checked = true;
        Filter(log, "", onlyHighlighted: true);
        WaitForLines(log, Lines(0));

        File.AppendAllLines(_fileName, ["INFO new", "ERROR new"]);

        WaitForLines(log, [.. Lines(0), LINE_COUNT + 1]);
    }

    [Test]
    public void SavedSession_RestoresTheOption ()
    {
        _settings.Preferences.SaveSessions = true;
        _settings.Preferences.SaveFilters = true;
        var log = Open("warnings");
        Filter(log, "", onlyHighlighted: true);
        WaitForLines(log, Lines(1));
        CloseWindow();

        log = Open(null);

        Assert.That(Find<CheckBox>(log, "onlyHighlightedCheckBox").Checked, Is.True);
        WaitForLines(log, Lines(1));
    }

    // The threads that have filtered keep their column splitters.
    [TestCase(false)]
    [TestCase(true)]
    public void ClosedWindow_IsReleased (bool onlyHighlighted)
    {
        var log = FilterAndClose(onlyHighlighted);

        for (var i = 0; i < 20 && log.IsAlive; i++)
        {
            PumpFor(TimeSpan.FromMilliseconds(50));
            GC.Collect();
            GC.WaitForPendingFinalizers();
        }

        Assert.That(log.IsAlive, Is.False);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private WeakReference FilterAndClose (bool onlyHighlighted)
    {
        var log = Open("errors");
        Filter(log, "ERROR", onlyHighlighted);
        WaitForLines(log, Lines(0));
        CloseWindow();
        return new WeakReference(log);
    }

    private static string Text (int line)
    {
        return (line % 3) switch
        {
            0 => $"ERROR disk {line}",
            1 => $"WARN net {line}",
            _ => $"INFO {line}"
        };
    }

    private static int[] Lines (int remainder)
    {
        return [.. Enumerable.Range(0, LINE_COUNT).Where(line => line % 3 == remainder)];
    }

    private static HighlightGroup Group (string name, string text)
    {
        return new HighlightGroup { GroupName = name, HighlightEntryList = [new HighlightEntry { SearchText = text, BackgroundColor = Color.Red }] };
    }

    private LogWindow Open (string? highlightGroup)
    {
        _window = new LogTabWindow([_fileName], 1, false, _config.Object) { ShowInTaskbar = false, Opacity = 0 };
        Find<WeifenLuo.WinFormsUI.Docking.DockPanel>(_window, "dockPanel").ShowDocumentIcon = false;
        _window.Show();
        PumpUntil(() => _window.CurrentLogWindow != null);
        var log = _window.CurrentLogWindow;
        WaitForLoaded(log);
        if (highlightGroup != null)
        {
            log.SetCurrentHighlightGroup(highlightGroup);
        }

        return log;
    }

    private void WaitForLoaded (LogWindow log)
    {
        var loaded = Task.Run(log.WaitForLoadingFinished);
        PumpUntil(() => loaded.IsCompleted);
        loaded.GetAwaiter().GetResult();
    }

    private void CloseWindow ()
    {
        if (_window != null)
        {
            _window.LogExpertProxy = null;
            _window.Close();
            _window.Dispose();
            _window = null;
        }
    }

    private void Filter (LogWindow log, string text, bool onlyHighlighted)
    {
        var search = Find<Button>(log, "filterSearchButton");
        if (!search.Visible)
        {
            log.ToggleFilterPanel();
        }

        PumpUntil(() => search.Visible && search.Enabled);
        Find<ComboBox>(log, "filterComboBox").Text = text;
        Find<CheckBox>(log, "onlyHighlightedCheckBox").Checked = onlyHighlighted;
        search.PerformClick();
    }

    // Unlike Focused, it does not depend on the active window of the desktop.
    private static Control ActiveControl (LogWindow log)
    {
        Control active = log;
        while (active is IContainerControl { ActiveControl: { } inner })
        {
            active = inner;
        }

        return active;
    }

    private static void FilterToTab (LogWindow log)
    {
        FilterGrid(log).ContextMenuStrip!.Items.Find("filterToTabToolStripMenuItem", true).Single().PerformClick();
    }

    private static DataGridView FilterGrid (LogWindow log)
    {
        return Find<DataGridView>(log, "filterGridView");
    }

    private void WaitForLines (LogWindow log, params int[] expected)
    {
        PumpUntil(() => FilterGrid(log).RowCount == expected.Length && Find<Button>(log, "filterSearchButton").Enabled
            && ShownLines(log, expected.Length).SequenceEqual(expected));
    }

    private void AssertNoNewRun (LogWindow log, Action action)
    {
        var isCleared = false;
        FilterGrid(log).RowsRemoved += (_, _) => isCleared = true; // every run starts with an empty list

        action();
        PumpFor(TimeSpan.FromMilliseconds(500));

        Assert.That(isCleared, Is.False);
    }

    private static int[] ShownLines (LogWindow log, int count)
    {
        // The second column shows the line number, starting at 1.
        return [.. Enumerable.Range(0, count).Select(row => int.Parse(((IColumnMemory)FilterGrid(log)[1, row].Value!).FullValue.Span, CultureInfo.InvariantCulture) - 1)];
    }

    private static TControl Find<TControl> (Control parent, string name) where TControl : Control
    {
        return (TControl)parent.Controls.Find(name, true).Single();
    }

    private void OnUiException (object sender, ThreadExceptionEventArgs eventArgs)
    {
        _uiException = eventArgs.Exception;
    }

    private void PumpOnce ()
    {
        Application.DoEvents();
        if (_uiException != null)
        {
            ExceptionDispatchInfo.Throw(_uiException);
        }
    }

    private void PumpFor (TimeSpan duration)
    {
        var timer = Stopwatch.StartNew();
        while (timer.Elapsed < duration)
        {
            PumpOnce();
            Thread.Sleep(1);
        }
    }

    private void PumpUntil (Func<bool> condition)
    {
        var timer = Stopwatch.StartNew();
        while (!condition() && timer.Elapsed < TimeSpan.FromSeconds(30))
        {
            PumpOnce();
            Thread.Sleep(1);
        }

        Assert.That(condition(), Is.True, "Timed out waiting for the filter.");
    }
}