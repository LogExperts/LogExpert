using System.Diagnostics;
using System.Runtime.ExceptionServices;
using System.Runtime.Versioning;

using ColumnizerLib;

using LogExpert.Core.Classes.Columnizer;
using LogExpert.Core.Config;
using LogExpert.Core.Entities;
using LogExpert.Core.Interfaces;
using LogExpert.UI.Controls.LogTabWindow;
using LogExpert.UI.Controls.LogWindow;

using Moq;

using NUnit.Framework;

using WeifenLuo.WinFormsUI.Docking;

namespace LogExpert.UI.Tests.Dialogs;

[TestFixture]
[Apartment(ApartmentState.STA)]
[NonParallelizable]
[SupportedOSPlatform("windows")]
public sealed class ColumnizerToolbarTests : IDisposable
{
    private static readonly string _defaultName = new DefaultLogfileColumnizer().GetName();
    private static readonly string _timestampName = new TimestampColumnizer().GetName();

    private string _directory = null!;
    private string _firstFile = null!;
    private string _secondFile = null!;
    private Settings _settings = null!;
    private Mock<IConfigManager> _config = null!;
    private readonly List<ILogLineMemoryColumnizer> _registered = [];
    private LogTabWindow? _window;
    private Exception? _uiException;
    private WinFormsSynchronizationScope? _synchronization;

    [SetUp]
    public void SetUp ()
    {
        _synchronization = new WinFormsSynchronizationScope();
        _uiException = null;
        _directory = Path.Join(Path.GetTempPath(), "LogExpertColumnizerToolbarTests", Guid.NewGuid().ToString("N"));
        _ = Directory.CreateDirectory(_directory);
        _firstFile = CreateFile("first.log");
        _secondFile = CreateFile("second.log");
        _settings = new Settings();
        _settings.Preferences.MultiFileOptions = new MultiFileOptions();
        _settings.Preferences.AskForClose = false;
        _settings.Preferences.AutoPick = false;
        _settings.Preferences.OpenLastFiles = false;
        _settings.Preferences.SaveSessions = false;
        _config = new Mock<IConfigManager>();
        _ = _config.Setup(config => config.Settings).Returns(_settings);
        _ = _config.Setup(config => config.ActiveConfigDir).Returns(_directory);
        _ = _config.Setup(config => config.ActiveSessionDir).Returns(_directory);
        _ = PluginRegistry.PluginRegistry.Create(_directory, 50);
        Register(new ReloadingColumnizer());
        Register(new AutoColumnizer());
        Register(new ConfigurableColumnizer());
        foreach (var columnizer in PluginRegistry.PluginRegistry.Instance.RegisteredColumnizers.OfType<ConfigurableColumnizer>())
        {
            columnizer.LoadConfig(_directory); // forgets the name another test has set
        }

        Application.ThreadException += OnUiException;
    }

    [TearDown]
    public void TearDown ()
    {
        try
        {
            if (_window != null)
            {
                _window.LogExpertProxy = null;
                _window.Close();
                _window.Dispose();
                _window = null;
            }
        }
        finally
        {
            Application.ThreadException -= OnUiException;
            _registered.ForEach(columnizer => PluginRegistry.PluginRegistry.Instance.RegisteredColumnizers.Remove(columnizer));
            _registered.Clear();
            _synchronization?.Dispose();
        }

        Directory.Delete(_directory, true);
    }

    [Test]
    public void WithoutAFile_ButtonIsDisabled ()
    {
        Open();

        Assert.That(Button.Enabled, Is.False);
        Assert.That(Button.Text, Is.EqualTo(Resources.LogTabWindow_UI_ToolStripDropDownButton_toolStripDropDownButtonColumnizer));
    }

    // Screen readers can trigger the default action of a disabled button.
    [Test]
    public void WithoutAFile_DefaultActionDoesNothing ()
    {
        Open();

        Assert.That(Button.AccessibilityObject.DoDefaultAction, Throws.Nothing);
    }

    [Test]
    public void OpenedList_OffersTheRegisteredColumnizers_AndChecksTheCurrentOne ()
    {
        Open(_firstFile);

        var rows = OpenList();

        Assert.That(Button.Enabled, Is.True);
        Assert.That(Button.Text, Is.EqualTo(_defaultName));
        Assert.That(rows.Select(row => row.Text), Is.EqualTo(PluginRegistry.PluginRegistry.Instance.RegisteredColumnizers.Select(columnizer => columnizer.GetName())));
        Assert.That(rows.Where(row => row.Checked).Select(row => row.Text), Is.EqualTo(new[] { _defaultName }));
    }

    [Test]
    public void List_CanBeOpenedByKeyboard_WithoutHavingBeenOpenedBefore ()
    {
        Open(_firstFile);

        // WinForms handles it like the Down and Enter keys.
        Button.AccessibilityObject.DoDefaultAction();

        Assert.That(Rows(), Has.Length.EqualTo(PluginRegistry.PluginRegistry.Instance.RegisteredColumnizers.Count));
    }

    [Test]
    public void ClickedCurrentColumnizer_ChangesNothing ()
    {
        Open(_firstFile);
        var columnizer = _window!.CurrentLogWindow.CurrentColumnizer;

        OpenList().Single(row => row.Checked).PerformClick();

        Assert.That(_window.CurrentLogWindow.CurrentColumnizer, Is.SameAs(columnizer));
        Assert.That(_settings.ColumnizerHistoryList, Is.Empty);
    }

    [Test]
    public void ClickedColumnizer_IsUsedAndRememberedForTheActiveFileOnly ()
    {
        Open(_firstFile, _secondFile);
        var active = _window!.CurrentLogWindow;

        Pick(_timestampName);

        Assert.That(active.CurrentColumnizer, Is.TypeOf<TimestampColumnizer>());
        Assert.That(Windows().Where(log => log != active).Select(log => log.CurrentColumnizer), Is.All.TypeOf<DefaultLogfileColumnizer>());
        Assert.That(_settings.ColumnizerHistoryList.Select(entry => (entry.FileName, entry.ColumnizerName)), Is.EqualTo(new[] { (active.FileName, _timestampName) }));
        Assert.That(OpenList().Where(row => row.Checked).Select(row => row.Text), Is.EqualTo(new[] { _timestampName }));
    }

    // The reload used to choose the columnizer again, from the history or from the masks.
    [TestCase(false, ColumnizerSelectionPriority.HistoryThenMask)]
    [TestCase(true, ColumnizerSelectionPriority.MaskOverridesPersistence)]
    public void ClickedColumnizerThatReloadsTheFile_IsKept (bool saveSessions, ColumnizerSelectionPriority priority)
    {
        _settings.Preferences.SaveSessions = saveSessions;
        _settings.Preferences.SaveLocation = SessionSaveLocation.SameDir;
        _settings.Preferences.ColumnizerSelectionPriority = priority;
        _settings.Preferences.ColumnizerMaskList = [new ColumnizerMaskEntry { Mask = "first.log", ColumnizerName = _defaultName }];
        Open(_firstFile);
        var log = _window!.CurrentLogWindow;

        OpenList().Single(row => row.Text == ReloadingColumnizer.NAME).PerformClick();
        PumpUntil(() => log.GatherSessionSnapshot().LineCount == 100 && Button.Enabled);

        Assert.That(log.CurrentColumnizer, Is.TypeOf<ReloadingColumnizer>());
        Assert.That(Button.Text, Is.EqualTo(ReloadingColumnizer.NAME));
    }

    [Test]
    public void ClickedAutoColumnizer_IsReplacedByTheOneItFinds_ForTheReloadToo ()
    {
        var fileName = CreateFile(ReloadingColumnizer.BEST_FOR);
        _settings.ColumnizerHistoryList.Add(new ColumnizerHistoryEntry(fileName, _defaultName));
        Open(fileName);
        var log = _window!.CurrentLogWindow;

        OpenList().Single(row => row.Text == AutoColumnizer.NAME).PerformClick();
        PumpUntil(() => log.GatherSessionSnapshot().LineCount == 100 && Button.Enabled);

        Assert.That(log.CurrentColumnizer, Is.TypeOf<ReloadingColumnizer>());
        Assert.That(_settings.ColumnizerHistoryList.Select(entry => entry.ColumnizerName), Is.EqualTo(new[] { ReloadingColumnizer.NAME }));
    }

    // The CSV columnizer reads the column names while the file loads, a new instance wouldn't know them.
    [Test]
    public void ClickedAutoColumnizer_KeepsTheInstanceInUse_WhenItFindsTheSame ()
    {
        Open(CreateFile(ReloadingColumnizer.BEST_FOR));
        var log = _window!.CurrentLogWindow;
        var inUse = log.CurrentColumnizer;
        Assert.That(inUse, Is.TypeOf<ReloadingColumnizer>());

        OpenList().Single(row => row.Text == AutoColumnizer.NAME).PerformClick();

        Assert.That(log.CurrentColumnizer, Is.SameAs(inUse));
    }

    // The Square Bracket Columnizer detects its columns while the best columnizer is searched.
    [Test]
    public void ClickedAutoColumnizer_KeepsTheDetectedColumns ([Values] bool isSameColumnizerInUse)
    {
        File.WriteAllLines(_firstFile, Enumerable.Range(0, 100).Select(line => $"2022-03-21 11:34:34.505[one][two][three][four][five][six]Message {line}"));
        Open(_firstFile);
        if (isSameColumnizerInUse)
        {
            Pick(new SquareBracketColumnizer().GetName());
        }

        OpenList().Single(row => row.Text == AutoColumnizer.NAME).PerformClick();

        var columnizer = _window!.CurrentLogWindow.CurrentColumnizer;
        Assert.That(columnizer, Is.TypeOf<SquareBracketColumnizer>());
        Assert.That(columnizer.GetColumnNames(), Has.Length.EqualTo(9).And.Contains("Date").And.Contains("Time"));
        Assert.That(PluginRegistry.PluginRegistry.Instance.RegisteredColumnizers, Has.None.SameAs(columnizer));
    }

    [Test]
    public void ClickInAnOpenList_DoesNothing_OnceTheButtonIsLocked ()
    {
        Open(_firstFile);
        var row = OpenList().Single(row => row.Text == _timestampName);

        Button.Enabled = false;
        row.PerformClick();

        Assert.That(_window!.CurrentLogWindow.CurrentColumnizer, Is.TypeOf<DefaultLogfileColumnizer>());
    }

    [Test]
    public void ConfigureRow_IsDisabled_WhenTheActiveColumnizerHasNoSettings ()
    {
        Open(_firstFile);
        Assert.That(ConfigureRow().Enabled, Is.False);

        Pick(ConfigurableColumnizer.NAME);
        Assert.That(ConfigureRow().Enabled, Is.True);
    }

    [Test]
    public void ConfigureRow_AppliesTheNewSettings_ToEveryFileWithTheColumnizerAndToTheList ()
    {
        const string CONFIGURED = "Configurable (My app)";
        Open(_firstFile, _secondFile);
        var active = _window!.CurrentLogWindow;
        var other = Windows().Single(log => log != active);
        Pick(ConfigurableColumnizer.NAME);
        other.Activate();
        PumpUntil(() => Button.Text == _defaultName);
        Pick(ConfigurableColumnizer.NAME);

        ConfigureRow().PerformClick();
        PumpUntil(() => Button.Text == CONFIGURED);

        Assert.That(active.CurrentColumnizer.GetCustomName(), Is.EqualTo("My app"));
        Pick(_defaultName);
        Assert.That(OpenList().Select(row => row.Text), Has.One.EqualTo(CONFIGURED));
    }

    [TestCase(false)]
    [TestCase(true)]
    public void SettingsFromTheColumnizerDialog_ReachEveryFileWithTheColumnizer (bool applyToAll)
    {
        Open(_firstFile, _secondFile);
        foreach (var log in Windows())
        {
            log.ForceColumnizer(new ConfigurableColumnizer());
        }

        using var timer = new System.Windows.Forms.Timer { Interval = 50 };
        timer.Tick += (_, _) =>
        {
            if (Application.OpenForms["FilterSelectorForm"] is { } dialog)
            {
                timer.Stop();
                try
                {
                    ((Button)dialog.Controls["configButton"]!).PerformClick();
                    ((CheckBox)dialog.Controls["applyToAllCheckBox"]!).Checked = applyToAll;
                    ((Button)dialog.Controls["okButton"]!).PerformClick();
                }
                catch
                {
                    dialog.Close(); // an open window would block the test run
                    throw;
                }
            }
        };
        timer.Start();

        _window!.MainMenuStrip!.Items.Find("columnizerToolStripMenuItem", true).Single().PerformClick();

        Assert.That(Windows().Select(log => log.CurrentColumnizer.GetCustomName()), Is.All.EqualTo("My app"));
        Assert.That(OpenList().Select(row => row.Text), Has.One.EqualTo("Configurable (My app)"));
    }

    // Without session, history and mask, a reload searches the best columnizer again.
    [Test]
    public void ColumnizerFoundByAReload_KeepsItsDetectedColumnsAndTimeShift ()
    {
        File.WriteAllLines(_firstFile, Enumerable.Range(0, 100).Select(line => $"2022-03-21 11:34:34.505[one][two][three][four][five][six]Message {line}"));
        Open(_firstFile);
        var log = _window!.CurrentLogWindow;

        log.Reload();
        PumpUntil(() => !log.IsLoading && Button.Enabled);
        var found = log.CurrentColumnizer;
        Assert.That(found, Is.TypeOf<SquareBracketColumnizer>());
        Assert.That(found.GetColumnNames(), Has.Length.EqualTo(9).And.Contains("Date").And.Contains("Time"));
        Assert.That(PluginRegistry.PluginRegistry.Instance.RegisteredColumnizers, Has.None.SameAs(found));

        found.SetTimeOffset(1_000);
        log.Reload();
        PumpUntil(() => !log.IsLoading && Button.Enabled);

        Assert.That(log.CurrentColumnizer.GetColumnNames(), Has.Length.EqualTo(9));
        Assert.That(log.CurrentColumnizer.GetTimeOffset(), Is.EqualTo(1_000));
    }

    [Test]
    public void AutoPick_FindsTheColumnizerAndItsColumns ()
    {
        _settings.Preferences.AutoPick = true;
        string[] fileNames = [_firstFile, _secondFile, CreateFile("third.log"), CreateFile("fourth.log")];
        for (var i = 0; i < fileNames.Length; i++)
        {
            var fields = string.Concat(Enumerable.Range(0, i + 2).Select(field => $"[field{field}]"));
            File.WriteAllLines(fileNames[i], Enumerable.Range(0, 100).Select(line => $"2022-03-21 11:34:34.505{fields}Message {line}"));
        }

        Open([.. fileNames]); // the window sorts the array it gets

        // Date, time and message, and a column for each field in brackets.
        Assert.That(fileNames.Select(fileName => Windows().Single(log => log.FileName == fileName).CurrentColumnizer), Is.All.TypeOf<SquareBracketColumnizer>());
        Assert.That(fileNames.Select(fileName => Windows().Single(log => log.FileName == fileName).CurrentColumnizer.GetColumnCount()), Is.EqualTo(new[] { 5, 6, 7, 8 }));
    }

    // It has hidden or changed lines, so the loaded lines can look like another format.
    [Test]
    public void AutoPick_KeepsAColumnizerThatChangesTheLoadedLines ()
    {
        _settings.Preferences.AutoPick = true;

        Open(CreateFile(ReloadingColumnizer.FOUND_BY_NAME));

        var log = _window!.CurrentLogWindow;
        Assert.That(log.CurrentColumnizer, Is.TypeOf<ReloadingColumnizer>());

        log.Reload();
        PumpUntil(() => !log.IsLoading && Button.Enabled);
        Assert.That(log.CurrentColumnizer, Is.TypeOf<ReloadingColumnizer>());
    }

    [TestCase(true)]
    [TestCase(false)]
    public void ChangedSettings_ReloadTheFile_OnlyIfTheLinesChange (bool isReloadRequired)
    {
        Open(CreateFile(ReloadingColumnizer.BEST_FOR));
        var log = _window!.CurrentLogWindow;
        ((ReloadingColumnizer)log.CurrentColumnizer).IsReloadRequired = isReloadRequired;

        log.ColumnizerConfigChanged();

        Assert.That(log.IsLoading, Is.EqualTo(isReloadRequired));
        ((ReloadingColumnizer)log.CurrentColumnizer).IsReloadRequired = false;
        PumpUntil(() => !log.IsLoading && Button.Enabled);
    }

    // Without a message loop in between, the loaded file cannot restore its saved state before the second step.
    [TestCase(false)]
    [TestCase(true)]
    public void SavedStateOfAFile_SurvivesAReloadOrACloseWhileItLoads (bool isClosed)
    {
        _settings.Preferences.SaveSessions = true;
        _settings.Preferences.SaveLocation = SessionSaveLocation.SameDir;
        Open(_firstFile);
        var log = _window!.CurrentLogWindow;
        log.FollowTailChanged(false, false);
        log.ToggleBookmark(10);
        log.GotoLine(50);
        log.ChangeEncoding(System.Text.Encoding.Latin1); // reloads the file
        PumpUntilBookmarksAreRestored(log);
        log.Reload();

        if (isClosed)
        {
            _window.LogExpertProxy = null;
            _window.Close();
            _window.Dispose();
            Open(_firstFile);
            log = _window.CurrentLogWindow;
        }
        else
        {
            log.Reload();
            PumpUntilBookmarksAreRestored(log);
        }

        PumpUntil(() => log.WhenLineVisibilityIdle().IsCompleted && log.CurrentLineNum == 50);
        var state = log.GatherSessionSnapshot();
        _settings.Preferences.SaveSessions = false;
        Assert.That(state.BookmarkList.Keys, Is.EqualTo(new[] { 10 }));
        Assert.That(state.Encoding, Is.EqualTo(System.Text.Encoding.Latin1));
    }

    [Test]
    public void EncodingChangedWhileAFileLoads_IsUsed_AndTheSavedStateSurvives ()
    {
        _settings.Preferences.SaveSessions = true;
        _settings.Preferences.SaveLocation = SessionSaveLocation.SameDir;
        Open(_firstFile);
        var log = _window!.CurrentLogWindow;
        log.ToggleBookmark(10);
        log.Reload();

        log.ChangeEncoding(System.Text.Encoding.Latin1);
        PumpUntilBookmarksAreRestored(log);

        var state = log.GatherSessionSnapshot();
        _settings.Preferences.SaveSessions = false;
        Assert.That(state.Encoding, Is.EqualTo(System.Text.Encoding.Latin1));
        Assert.That(state.BookmarkList.Keys, Is.EqualTo(new[] { 10 }));
    }

    [Test]
    public void ReloadWhileTheLastOneFinishes_KeepsTheSavedState ()
    {
        _settings.Preferences.SaveSessions = true;
        _settings.Preferences.SaveLocation = SessionSaveLocation.SameDir;
        File.WriteAllLines(_firstFile, Enumerable.Range(0, 300_000).Select(line => $"INFO line {line}"));
        Open(_firstFile);
        var log = _window!.CurrentLogWindow;
        log.ToggleBookmark(10);
        var isReloadedAgain = false;
        var isLoadingAgain = false;
        log.GuiStateUpdate += (_, _) =>
        {
            isLoadingAgain |= isReloadedAgain && log.IsLoading;
            if (!log.IsLoading && !isReloadedAgain)
            {
                // Runs after the lines are there, but before the saved state is restored.
                isReloadedAgain = true;
                _ = log.BeginInvoke(log.Reload);
            }
        };

        log.Reload();
        PumpUntil(() => isLoadingAgain);
        PumpUntilBookmarksAreRestored(log);

        var state = log.GatherSessionSnapshot();
        _settings.Preferences.SaveSessions = false;
        Assert.That(state.BookmarkList.Keys, Is.EqualTo(new[] { 10 }));
    }

    [TestCase(false)]
    [TestCase(true)]
    public void StateOfADeletedFile_ComesBackWithTheFile (bool isClosedBefore)
    {
        _settings.Preferences.SaveSessions = true;
        _settings.Preferences.SaveLocation = SessionSaveLocation.SameDir;
        _settings.Preferences.AutoPick = true;
        File.WriteAllLines(_firstFile, Enumerable.Range(0, 100).Select(line => $"2022-03-21 11:34:34.505[one][two][three][four][five][six]Message {line}"));
        Open(_firstFile);
        var log = _window!.CurrentLogWindow;
        log.ToggleBookmark(10);
        log.Text = "My tab";
        var isDead = false;
        log.FileNotFound += (_, _) => isDead = true;
        var content = File.ReadAllBytes(_firstFile);
        File.Delete(_firstFile);
        PumpUntil(() => isDead);

        if (isClosedBefore)
        {
            _window.LogExpertProxy = null;
            _window.Close();
            _window.Dispose();
        }

        File.WriteAllBytes(_firstFile, content);
        if (isClosedBefore)
        {
            Open(_firstFile);
            log = _window.CurrentLogWindow;
        }

        PumpUntilBookmarksAreRestored(log);
        var state = log.GatherSessionSnapshot();
        _settings.Preferences.SaveSessions = false;
        Assert.That(state.BookmarkList.Keys, Is.EqualTo(new[] { 10 }));
        Assert.That(state.TabName, Is.EqualTo("My tab"));
        Assert.That(state.Columnizer, Is.TypeOf<SquareBracketColumnizer>());
        if (!isClosedBefore)
        {
            Assert.That(state.Columnizer.GetColumnCount(), Is.EqualTo(9), "the detected columns");
        }
    }

    // It would fix the columnizer before AutoPick has seen a line.
    [Test]
    public void FileClosedDuringItsFirstLoad_SavesNoState ()
    {
        Open(_firstFile);
        var log = _window!.CurrentLogWindow;
        log.Reload();
        _settings.Preferences.SaveSessions = true;
        _settings.Preferences.SaveLocation = SessionSaveLocation.SameDir;

        log.Close(true);

        _settings.Preferences.SaveSessions = false;
        Assert.That(Directory.GetFiles(_directory, "*.lxp"), Is.Empty);
    }

    // The CSV columnizer keeps the column names of the file it has loaded.
    [Test]
    public void AutomaticallyFoundColumnizer_IsNotSharedBetweenFiles ()
    {
        _ = Directory.CreateDirectory(Path.Join(_directory, "other"));
        Open(CreateFile(ReloadingColumnizer.BEST_FOR), CreateFile(Path.Join("other", ReloadingColumnizer.BEST_FOR)));

        var columnizers = Windows().Select(log => log.CurrentColumnizer).ToArray();

        Assert.That(columnizers, Is.All.TypeOf<ReloadingColumnizer>());
        Assert.That(columnizers[0], Is.Not.SameAs(columnizers[1]));
    }

    [Test]
    public void Button_FollowsTheActiveFile ()
    {
        Open(_firstFile, _secondFile);
        var changed = _window!.CurrentLogWindow;
        var other = Windows().Single(log => log != changed);
        Pick(_timestampName);

        other.Activate();
        PumpUntil(() => Button.Text == _defaultName);

        changed.Activate();
        PumpUntil(() => Button.Text == _timestampName);

        changed.Close();
        other.Close();
        PumpUntil(() => !Button.Enabled);
        Assert.That(Button.Text, Is.EqualTo(Resources.LogTabWindow_UI_ToolStripDropDownButton_toolStripDropDownButtonColumnizer));
    }

    [Test]
    public void RunningSearch_LocksTheButtonLikeTheMenu ()
    {
        Open(_firstFile);
        List<bool> states = [];
        Button.EnabledChanged += (_, _) => states.Add(Button.Enabled);
        _window!.SearchParams.SearchText = "INFO";

        _window.CurrentLogWindow.StartSearch();

        PumpUntil(() => states.Count == 2);
        Assert.That(states, Is.EqualTo(new[] { false, true }));
    }

    // A reload during the load would overwrite the saved bookmarks and filters before they are restored.
    [Test]
    public void LoadingFile_LocksTheButton ()
    {
        File.WriteAllLines(_firstFile, Enumerable.Range(0, 300_000).Select(line => $"INFO line {line}"));
        Open(_firstFile);
        PumpUntil(() => Button.Enabled);
        List<bool> states = [];
        Button.EnabledChanged += (_, _) => states.Add(Button.Enabled);

        _window!.CurrentLogWindow.Reload();

        PumpUntil(() => states.Count == 2);
        Assert.That(states, Is.EqualTo(new[] { false, true }));
    }

    [Test]
    public void AmpersandInAName_IsShownAsIs ()
    {
        Open(_firstFile);
        Register(Mock.Of<ILogLineMemoryColumnizer>(columnizer => columnizer.GetName() == "R&D"));

        Assert.That(OpenList()[^1].Text, Is.EqualTo("R&&D"));
    }

    public void Dispose ()
    {
        _window?.Dispose();
        _synchronization?.Dispose();
    }

    private ToolStripDropDownButton Button => (ToolStripDropDownButton)((ToolStrip)_window!.Controls.Find("buttonToolStrip", true).Single()).Items["toolStripDropDownButtonColumnizer"]!;

    // The plugin loader finds the test columnizers by itself, but in Debug builds only.
    private void Register (ILogLineMemoryColumnizer columnizer)
    {
        var registered = PluginRegistry.PluginRegistry.Instance.RegisteredColumnizers;
        if (!registered.Any(other => other.GetType() == columnizer.GetType()))
        {
            registered.Add(columnizer);
            _registered.Add(columnizer);
        }
    }

    private string CreateFile (string name)
    {
        var fileName = Path.Join(_directory, name);
        File.WriteAllLines(fileName, Enumerable.Range(0, 100).Select(line => $"2026-01-01 10:00:00.{line:D3} INFO line {line}"));
        return fileName;
    }

    private void Open (params string[] fileNames)
    {
        _window = new LogTabWindow(fileNames, 1, false, _config.Object) { ShowInTaskbar = false, Opacity = 0 };
        ((DockPanel)_window.Controls.Find("dockPanel", true).Single()).ShowDocumentIcon = false;
        _window.Show();
        PumpUntil(() => Windows().Length == fileNames.Length);
        foreach (var log in Windows())
        {
            var loaded = Task.Run(log.WaitForLoadingFinished);
            PumpUntil(() => loaded.IsCompleted);
            loaded.GetAwaiter().GetResult();
        }

        PumpUntil(() => fileNames.Length == 0 || Button.Enabled);
    }

    private LogWindow[] Windows () => [.. ((DockPanel)_window!.Controls.Find("dockPanel", true).Single()).Contents.OfType<LogWindow>()];

    private ToolStripMenuItem[] OpenList ()
    {
        Button.ShowDropDown();
        Button.HideDropDown();
        return Rows();
    }

    private ToolStripMenuItem[] Rows () => [.. Button.DropDownItems.OfType<ToolStripMenuItem>().Where(row => row.Tag is ILogLineMemoryColumnizer)];

    private ToolStripItem ConfigureRow ()
    {
        _ = OpenList();
        return Button.DropDownItems["configureColumnizerToolStripMenuItem"]!;
    }

    private void Pick (string name)
    {
        OpenList().Single(row => row.Text == name).PerformClick();
        PumpUntil(() => Button.Text == name);
    }

    private void PumpUntilBookmarksAreRestored (LogWindow log)
    {
        PumpUntil(() => !log.IsLoading && log.GatherSessionSnapshot().BookmarkList.Count > 0);
    }

    private void OnUiException (object sender, ThreadExceptionEventArgs eventArgs)
    {
        _uiException = eventArgs.Exception;
    }

    private void PumpUntil (Func<bool> condition)
    {
        var timer = Stopwatch.StartNew();
        while (!condition() && timer.Elapsed < TimeSpan.FromSeconds(30))
        {
            Application.DoEvents();
            if (_uiException != null)
            {
                ExceptionDispatchInfo.Throw(_uiException);
            }

            Thread.Sleep(1);
        }

        Assert.That(condition(), Is.True, "Timed out waiting for the main window.");
    }

    private sealed class AutoColumnizer : TimestampColumnizer, ILogLineMemoryColumnizer
    {
        public const string NAME = "Auto Columnizer";

        string ILogLineMemoryColumnizer.GetName () => NAME;

        string ILogLineMemoryColumnizer.GetCustomName () => NAME;
    }

    private sealed class ConfigurableColumnizer : TimestampColumnizer, ILogLineMemoryColumnizer, IColumnizerConfiguratorMemory
    {
        public const string NAME = "Configurable";

        private string _customName = NAME;

        string ILogLineMemoryColumnizer.GetName () => NAME;

        string ILogLineMemoryColumnizer.GetCustomName () => _customName;

        public void Configure (ILogLineMemoryColumnizerCallback callback, string configDir)
        {
            File.WriteAllText(Path.Join(configDir, NAME), "My app");
            LoadConfig(configDir);
        }

        public void LoadConfig (string configDir)
        {
            var fileName = Path.Join(configDir, NAME);
            _customName = File.Exists(fileName) ? File.ReadAllText(fileName) : NAME;
        }
    }

    private sealed class ReloadingColumnizer : TimestampColumnizer, ILogLineMemoryColumnizer, IPreProcessColumnizerMemory, IColumnizerPriorityMemory
    {
        public const string NAME = "Reloading";
        public const string BEST_FOR = "reloading.log";
        public const string FOUND_BY_NAME = "byname.log";

        string ILogLineMemoryColumnizer.GetName () => NAME;

        string ILogLineMemoryColumnizer.GetCustomName () => NAME;

        Priority IColumnizerPriorityMemory.GetPriority (string fileName, IEnumerable<ILogLineMemory> samples)
        {
            return Path.GetFileName(fileName) switch
            {
                BEST_FOR => Priority.PerfectlySupport,
                FOUND_BY_NAME => Priority.CanSupport,
                _ => Priority.NotSupport
            };
        }

        public bool IsReloadRequired { get; set; }

        public string PreProcessLine (string logLine, int lineNum, int realLineNum) => logLine;

        public ReadOnlyMemory<char> PreProcessLine (ReadOnlyMemory<char> logLine, int lineNum, int realLineNum) => logLine;
    }
}