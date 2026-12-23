using System.Diagnostics;
using System.Reflection;
using System.Runtime.ExceptionServices;
using System.Runtime.Versioning;

using ColumnizerLib;

using CsvColumnizer;

using LogExpert.Core.Classes.Columnizer;
using LogExpert.Core.Config;
using LogExpert.Core.Entities;
using LogExpert.Core.Interfaces;
using LogExpert.UI.Controls.LogTabWindow;
using LogExpert.UI.Controls.LogWindow;
using LogExpert.UI.Interface;

using Moq;

using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

using NUnit.Framework;

using WeifenLuo.WinFormsUI.Docking;

namespace LogExpert.UI.Tests.Dialogs;

[TestFixture]
[Apartment(ApartmentState.STA)]
[NonParallelizable]
[SupportedOSPlatform("windows")]
public sealed class ColumnizerToolbarTests : IDisposable
{
    // The files of the CSV tests start with "a;b;c,d", and ';' is the detected delimiter.
    private const string CSV_NAME = "CSV Columnizer";
    private const string FIELD_NAMES = "a|b|c,d";
    private const string NO_FIELD_NAMES = "Column 1|Column 2|Column 3";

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
        Register(new CsvColumnizer.CsvColumnizer());
        foreach (var columnizer in PluginRegistry.PluginRegistry.Instance.RegisteredColumnizers.Where(columnizer => columnizer is ConfigurableColumnizer or CsvColumnizer.CsvColumnizer))
        {
            ((IColumnizerConfiguratorMemory)columnizer).LoadConfig(_directory); // forgets what another test has set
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

    [Test]
    public void CsvSettings_BelongToTheFile_AndComeBackWithIt ()
    {
        SaveSessions();
        var first = CreateCsvFile("first.csv");
        var second = CreateCsvFile("second.csv");
        Open(first, second);

        ConfigureCsv(WindowOf(second), dialog => FieldNames(dialog).Checked = false);
        Assert.That(Columns(first, second), Is.EqualTo(new[] { FIELD_NAMES, NO_FIELD_NAMES }));

        var opensForTheFirstTime = CreateCsvFile("third.csv");
        Reopen(first, second, opensForTheFirstTime);
        Assert.That(Columns(first, second, opensForTheFirstTime), Is.EqualTo(new[] { FIELD_NAMES, NO_FIELD_NAMES, NO_FIELD_NAMES }));
        Assert.That(WindowOf(first).GatherSessionSnapshot().LineCount, Is.EqualTo(20));
        Assert.That(WindowOf(second).GatherSessionSnapshot().LineCount, Is.EqualTo(21), "the first line is shown");
    }

    [Test]
    public void ChosenCsvDelimiter_IsForItsFileOnly_AndComesBackWithIt ()
    {
        SaveSessions();
        var first = CreateCsvFile("first.csv");
        var second = CreateCsvFile("second.csv");
        Open(first, second);

        ConfigureCsv(WindowOf(first), dialog => Delimiter(dialog).Text = ",");
        Assert.That(Columns(first, second), Is.EqualTo(new[] { "a;b;c|d", FIELD_NAMES }));

        var opensForTheFirstTime = CreateCsvFile("third.csv");
        Reopen(first, second, opensForTheFirstTime);
        Assert.That(Columns(first, second, opensForTheFirstTime), Is.EqualTo(new[] { "a;b;c|d", FIELD_NAMES, FIELD_NAMES }));
    }

    // Older versions have saved it, or the file was closed with another columnizer.
    [Test]
    public void SessionFileWithoutCsvSettings_UsesTheLastChosenOnes ()
    {
        SaveSessions();
        var file = CreateCsvFile("first.csv");
        Open(file);
        CloseWindow();
        var sessionFile = Directory.GetFiles(_directory, "*.lxp").Single();
        var session = JObject.Parse(File.ReadAllText(sessionFile));
        _ = session.Remove("ColumnizerSettings");
        File.WriteAllText(sessionFile, session.ToString());
        SetLastChosenCsvSettings(hasFieldNames: false);

        Open(file);

        Assert.That(Columns(file), Is.EqualTo(new[] { NO_FIELD_NAMES }));
    }

    [Test]
    public void CsvSettingsFromTheColumnizerDialog_ReachOtherFiles_OnlyIfAppliedToAll ([Values] bool applyToAll)
    {
        var first = CreateCsvFile("first.csv");
        var second = CreateCsvFile("second.csv");
        Open(first, second);

        ConfigureCsvInTheColumnizerDialog(WindowOf(second), applyToAll, dialog =>
        {
            FieldNames(dialog).Checked = false;
            Delimiter(dialog).Text = ",";
        });

        Assert.That(Columns(first, second), Is.EqualTo(new[] { applyToAll ? NO_FIELD_NAMES : FIELD_NAMES, "Column 1|Column 2" }));
    }

    [Test]
    public void CsvDelimiterFromTheColumnizerDialog_IsForTheActiveFileOnly_WhenItBecomesACsvFile ([Values] bool applyToAll)
    {
        var first = CreateCsvFile("first.txt");
        var second = CreateCsvFile("second.txt");
        Open(first, second);
        Assert.That(WindowOf(second).CurrentColumnizer, Is.TypeOf<DefaultLogfileColumnizer>());

        ConfigureCsvInTheColumnizerDialog(WindowOf(second), applyToAll, dialog => Delimiter(dialog).Text = ",");
        Assert.That(Columns(first, second), Is.EqualTo(new[] { applyToAll ? FIELD_NAMES : "Text", "a;b;c|d" }));

        var opensForTheFirstTime = CreateCsvFile("third.csv");
        Reopen(opensForTheFirstTime);
        Assert.That(Columns(opensForTheFirstTime), Is.EqualTo(new[] { FIELD_NAMES }));
    }

    // The settings are saved for new files when the CSV window is closed with OK, whatever happens to the first window.
    [Test]
    public void CsvSettingsFromACancelledColumnizerDialog_AreTheLastChosenOnes ()
    {
        var first = CreateCsvFile("first.txt");
        var second = CreateCsvFile("second.csv");
        Open(first);

        ConfigureCsvInTheColumnizerDialog(WindowOf(first), applyToAll: false, dialog => FieldNames(dialog).Checked = false, "cancelButton");
        Assert.That(WindowOf(first).CurrentColumnizer, Is.TypeOf<DefaultLogfileColumnizer>());
        Pick(CSV_NAME);
        PumpUntilLoaded();
        Assert.That(Columns(first), Is.EqualTo(new[] { NO_FIELD_NAMES }));

        Reopen(second);
        Assert.That(Columns(second), Is.EqualTo(new[] { NO_FIELD_NAMES }));
    }

    [Test]
    public void CsvSettings_StayWithTheOpenFile_WithoutASessionFile ()
    {
        var file = CreateCsvFile("first.txt");
        Open(file);
        var log = WindowOf(file);
        Pick(CSV_NAME); // the history chooses it when the file has rolled over
        PumpUntilLoaded();
        ConfigureCsv(log, dialog => FieldNames(dialog).Checked = false);
        SetLastChosenCsvSettings(hasFieldNames: true);

        log.Reload();
        PumpUntilLoaded();
        Assert.That(Columns(file), Is.EqualTo(new[] { NO_FIELD_NAMES }));

        _ = CreateCsvFile("first.txt", 5);
        PumpUntil(() => log.GatherSessionSnapshot().LineCount is 5 or 6);
        PumpUntilLoaded();
        Assert.That(Columns(file), Is.EqualTo(new[] { NO_FIELD_NAMES }));
    }

    [Test]
    public void CsvSettings_ComeBack_WhenAMaskChoosesTheColumnizer ()
    {
        SaveSessions();
        _settings.Preferences.ColumnizerSelectionPriority = ColumnizerSelectionPriority.MaskOverridesPersistence;
        _settings.Preferences.ColumnizerMaskList = [new ColumnizerMaskEntry { Mask = "*.csv", ColumnizerName = CSV_NAME }];
        var file = CreateCsvFile("first.csv");
        Open(file);
        ConfigureCsv(WindowOf(file), dialog => FieldNames(dialog).Checked = false);
        SetLastChosenCsvSettings(hasFieldNames: true);

        Reopen(file);

        Assert.That(Columns(file), Is.EqualTo(new[] { NO_FIELD_NAMES }));
    }

    // Its Session File is the one of the last file. The tab would overwrite the settings in there.
    [Test]
    public void MultiFileTab_TakesTheCsvSettingsOfItsSessionFile ()
    {
        SaveSessions();
        var first = CreateCsvFile("first.csv");
        var second = CreateCsvFile("second.csv");
        Open(second);
        ConfigureCsv(WindowOf(second), dialog => FieldNames(dialog).Checked = false);
        SetLastChosenCsvSettings(hasFieldNames: true);

        Reopen();
        var log = OpenAsMultiFileTab(first, second);
        PumpUntil(() => log.CurrentColumnizer is CsvColumnizer.CsvColumnizer);
        PumpUntilLoaded();

        Assert.That(Columns(second), Is.EqualTo(new[] { NO_FIELD_NAMES }));
        Assert.That(log.GatherSessionSnapshot().LineCount, Is.EqualTo(42));
    }

    [Test]
    public void MultiFileTab_ShowsCsvColumns_AndHidesTheFieldNamesOfEveryFile ()
    {
        var first = CreateCsvFile("first.csv");
        var second = CreateCsvFile("second.csv");
        Open();
        var log = OpenAsMultiFileTab(first, second);
        PumpUntil(() => log.CurrentColumnizer is CsvColumnizer.CsvColumnizer);
        PumpUntilLoaded();
        Assert.That(Columns(second), Is.EqualTo(new[] { FIELD_NAMES }));
        Assert.That(log.GatherSessionSnapshot().LineCount, Is.EqualTo(40));

        ConfigureCsv(log, dialog => FieldNames(dialog).Checked = false);
        Assert.That(Columns(second), Is.EqualTo(new[] { NO_FIELD_NAMES }));
        Assert.That(log.GatherSessionSnapshot().LineCount, Is.EqualTo(42));
    }

    [Test]
    public void MultiFileTab_ShowsLog4jXmlEvents ()
    {
        Register(new Log4jXmlColumnizer.Log4jXmlColumnizer());
        string[] files = [Path.Join(_directory, "first.xml"), Path.Join(_directory, "second.xml")];
        foreach (var file in files)
        {
            // Every event has three lines.
            File.WriteAllLines(file, Enumerable.Range(0, 5).Select(i => $"<log4j:event logger=\"test\" timestamp=\"1000\" level=\"INFO\" thread=\"main\">\r\n<log4j:message>{i}</log4j:message>\r\n</log4j:event>"));
        }

        Open();
        var log = OpenAsMultiFileTab(files);
        PumpUntil(() => log.CurrentColumnizer is Log4jXmlColumnizer.Log4jXmlColumnizer);
        PumpUntilLoaded();

        Assert.That(log.GatherSessionSnapshot().LineCount, Is.EqualTo(10));
    }

    [Test]
    public void MultiFileTab_ClosedDuringItsFirstLoad_KeepsTheSavedCsvSettings ()
    {
        SaveSessions();
        var first = CreateCsvFile("first.csv", 300_000);
        var second = CreateCsvFile("second.csv");
        Open(second);
        ConfigureCsv(WindowOf(second), dialog => FieldNames(dialog).Checked = false);
        SetLastChosenCsvSettings(hasFieldNames: true);
        Reopen();
        var log = OpenAsMultiFileTab(first, second);
        PumpUntil(() => log.IsLoading);

        log.Close(true);

        var session = JObject.Parse(File.ReadAllText(Directory.GetFiles(_directory, "second.csv*.lxp").Single()));
        Assert.That(session["Columnizer"]!["DisplayName"]!.ToString(), Is.EqualTo(CSV_NAME));
        Assert.That(session["ColumnizerSettings"]!.ToString(), Does.Contain("\"HasFieldNames\":false"));
    }

    [Test]
    public void CancelledCsvSettings_ChangeNothing ()
    {
        var file = CreateCsvFile("first.csv");
        Open(file);
        ConfigureCsv(WindowOf(file), dialog => FieldNames(dialog).Checked = false);
        SetLastChosenCsvSettings(hasFieldNames: true);

        ConfigureCsv(WindowOf(file), dialog => Delimiter(dialog).Text = ",", "cancelButton");

        Assert.That(Columns(file), Is.EqualTo(new[] { NO_FIELD_NAMES }));
    }

    // The windows are modal, but messages still arrive: the log file changes, or another program opens a file. Such a file
    // becomes the active one when the window closes.
    [Test]
    public void CsvSettings_ReachTheFile_ThatRollsOverWhileTheyAreEdited ([Values] bool inTheColumnizerDialog)
    {
        SaveSessions();
        var file = CreateCsvFile("first.csv");
        Open(file);
        var log = WindowOf(file);
        void Edit (Form dialog)
        {
            var columnizer = log.CurrentColumnizer;
            _ = CreateCsvFile("first.csv", 5);
            PumpUntil(() => log.CurrentColumnizer != columnizer && !log.IsLoading);
            FieldNames(dialog).Checked = false;
        }

        if (inTheColumnizerDialog)
        {
            ConfigureCsvInTheColumnizerDialog(log, applyToAll: false, Edit);
        }
        else
        {
            ConfigureCsv(log, Edit);
        }

        Assert.That(Columns(file), Is.EqualTo(new[] { NO_FIELD_NAMES }));
    }

    [Test]
    public void CsvSettings_ReachTheirFile_WhenAnotherOneIsOpenedWhileTheyAreEdited ([Values] bool inTheColumnizerDialog)
    {
        var first = CreateCsvFile("first.csv");
        var second = CreateCsvFile("second.txt");
        Open(first);
        void Edit (Form dialog)
        {
            _window!.LoadFiles([second]);
            PumpUntil(() => Windows().Length == 2 && WindowOf(second).GatherSessionSnapshot().LineCount == 21 && !WindowOf(second).IsLoading);

            FieldNames(dialog).Checked = false;
        }

        if (inTheColumnizerDialog)
        {
            ConfigureCsvInTheColumnizerDialog(WindowOf(first), applyToAll: false, Edit);
        }
        else
        {
            ConfigureCsv(WindowOf(first), Edit);
        }

        Assert.That(Columns(first, second), Is.EqualTo(new[] { NO_FIELD_NAMES, "Text" }));
        Assert.That(WindowOf(first).GatherSessionSnapshot().LineCount, Is.EqualTo(21), "the file is loaded again");
    }

    // The last chosen settings can come from a third file.
    [Test]
    public void AppliedToAll_CancelledCsvSettings_AreThoseOfTheActiveFile ()
    {
        var first = CreateCsvFile("first.csv");
        var second = CreateCsvFile("second.csv");
        var third = CreateCsvFile("third.txt");
        Open(first, second, third);
        ConfigureCsv(WindowOf(second), dialog => FieldNames(dialog).Checked = false);
        SetLastChosenCsvSettings(hasFieldNames: true);

        ConfigureCsvInTheColumnizerDialog(WindowOf(second), applyToAll: true, _ => { }, csvCloseButton: "cancelButton");

        Assert.That(Columns(first, second, third), Is.EqualTo(new[] { NO_FIELD_NAMES, NO_FIELD_NAMES, NO_FIELD_NAMES }));
    }

    [Test]
    public void AppliedToAll_WithoutCsvSettings_LeavesThoseOfTheOtherFiles ()
    {
        var first = CreateCsvFile("first.csv");
        var second = CreateCsvFile("second.csv");
        Open(first, second);
        ConfigureCsv(WindowOf(first), dialog => FieldNames(dialog).Checked = false);
        SetLastChosenCsvSettings(hasFieldNames: true);

        UseColumnizerDialog(WindowOf(second), dialog =>
        {
            Select<ConfigurableColumnizer>(dialog);
            ((Button)dialog.Controls["configButton"]!).PerformClick();
            Select<CsvColumnizer.CsvColumnizer>(dialog);
            ((CheckBox)dialog.Controls["applyToAllCheckBox"]!).Checked = true;
        });

        Assert.That(Columns(first, second), Is.EqualTo(new[] { NO_FIELD_NAMES, FIELD_NAMES }));
    }

    [TestCase("list")]
    [TestCase("dialog")]
    [TestCase("auto")]
    public void CsvSettings_ComeBack_WhenTheFileGetsTheCsvColumnizerAgain (string route)
    {
        SaveSessions();
        var file = CreateCsvFile("first.csv");
        Open(file);
        ConfigureCsv(WindowOf(file), dialog =>
        {
            FieldNames(dialog).Checked = false;
            Delimiter(dialog).Text = ",";
        });
        SetLastChosenCsvSettings(hasFieldNames: true);
        Pick(_defaultName);
        PumpUntilLoaded();

        switch (route)
        {
            case "list":
                Pick(CSV_NAME);
                break;
            case "dialog":
                UseColumnizerDialog(WindowOf(file), Select<CsvColumnizer.CsvColumnizer>);
                break;
            default:
                OpenList().Single(row => row.Text == AutoColumnizer.NAME).PerformClick();
                PumpUntil(() => Button.Text == CSV_NAME);
                break;
        }

        PumpUntilLoaded();
        Assert.That(Columns(file), Is.EqualTo(new[] { "Column 1|Column 2" }));
    }

    // The file with the last chosen settings is empty after a crash while it was saved.
    [Test]
    public void CsvSettings_ComeBack_WhenTheLastChosenOnesAreLost ()
    {
        SaveSessions();
        var file = CreateCsvFile("first.csv");
        Open(file);
        ConfigureCsv(WindowOf(file), dialog => FieldNames(dialog).Checked = false);
        CloseWindow();
        File.WriteAllText(Path.Join(_directory, "csvcolumnizer.json"), string.Empty);

        Open(file);

        Assert.That(Columns(file), Is.EqualTo(new[] { NO_FIELD_NAMES }));
    }

    [Test]
    public void EmptiedCsvDelimiter_IsDetectedAgain ()
    {
        SaveSessions();
        var file = CreateCsvFile("first.csv");
        Open(file);
        ConfigureCsv(WindowOf(file), dialog => Delimiter(dialog).Text = ",");
        Assert.That(Columns(file), Is.EqualTo(new[] { "a;b;c|d" }));

        ConfigureCsv(WindowOf(file), dialog => Delimiter(dialog).Text = string.Empty);
        Assert.That(Columns(file), Is.EqualTo(new[] { FIELD_NAMES }));

        Reopen(file);
        Assert.That(Columns(file), Is.EqualTo(new[] { FIELD_NAMES }));
    }

    [Test]
    public void FilterTab_StartsWithTheCsvSettingsOfItsFile_AndKeepsItsOwn ()
    {
        SaveSessions();
        var file = CreateCsvFile("first.csv");
        Open(file);
        var log = WindowOf(file);
        ConfigureCsv(log, dialog => FieldNames(dialog).Checked = false);
        SetLastChosenCsvSettings(hasFieldNames: true);

        var tab = FilterToTab(log, 21);
        Assert.That(tab.CurrentColumnizer.GetColumnNames(), Is.EqualTo(NO_FIELD_NAMES.Split('|')));

        ConfigureCsv(tab, dialog => Delimiter(dialog).Text = ",");
        SetLastChosenCsvSettings(hasFieldNames: true);
        Reopen(file);
        PumpUntil(() => Windows().Any(window => window.FilterPipe != null));
        PumpUntilLoaded();

        Assert.That(Columns(file), Is.EqualTo(new[] { NO_FIELD_NAMES }));
        Assert.That(Windows().Single(window => window.FilterPipe != null).CurrentColumnizer.GetColumnNames(), Is.EqualTo(new[] { "Column 1", "Column 2" }));
    }

    [Test]
    public void MultiFileTab_ClosedBeforeItsColumnizerIsChosen_KeepsTheSavedOne ()
    {
        SaveSessions();
        File.WriteAllLines(_firstFile, Enumerable.Range(0, 300_000).Select(line => $"INFO line {line}"));
        Open(_secondFile);
        Pick(_timestampName);
        Reopen();
        _settings.ColumnizerHistoryList.Clear();
        var log = OpenAsMultiFileTab(_firstFile, _secondFile);
        PumpUntil(() => log.IsLoading);
        Assert.That(log.CurrentColumnizer, Is.TypeOf<DefaultLogfileColumnizer>(), "the lines decide after the load");

        log.Close(true);

        var session = JObject.Parse(File.ReadAllText(Directory.GetFiles(_directory, "second.log*.lxp").Single()));
        Assert.That(session["Columnizer"]!["DisplayName"]!.ToString(), Is.EqualTo(_timestampName));
    }

    // The real "Auto Columnizer" can't split lines, so it must be replaced before it is used.
    [Test]
    public void MultiFileTab_WithAMaskForTheAutoColumnizer_DoesNotLoadWithIt ()
    {
        _settings.Preferences.ColumnizerMaskList = [new ColumnizerMaskEntry { Mask = "*.log", ColumnizerName = AutoColumnizer.NAME }];
        File.WriteAllLines(_firstFile, Enumerable.Range(0, 300_000).Select(line => $"INFO line {line}"));
        Open();

        var log = OpenAsMultiFileTab(_firstFile, _secondFile);
        PumpUntil(() => log.IsLoading);
        Assert.That(log.CurrentColumnizer.GetName(), Is.EqualTo(_defaultName));

        PumpUntilLoaded();
        Assert.That(log.CurrentColumnizer.GetName(), Is.Not.EqualTo(AutoColumnizer.NAME));
    }

    // Its first line is a hit and not the line with the field names.
    [Test]
    public void FilterTab_OfACsvFile_ShowsEveryHitAndTheFieldNames ()
    {
        SaveSessions();
        var file = CreateCsvFile("first.csv");
        Open(file);
        var tab = FilterToTab(WindowOf(file), 20);
        AssertShowsAllHits(tab, FIELD_NAMES);
        Assert.That(tab.GetCellValue(3, 2).DisplayValue.ToString(), Is.EqualTo("3"), "'locate line' uses the row number");

        tab.Reload();
        PumpUntilLoaded();
        AssertShowsAllHits(tab, FIELD_NAMES);

        ConfigureCsv(tab, dialog => FieldNames(dialog).Checked = false);
        AssertShowsAllHits(tab, NO_FIELD_NAMES);
        ConfigureCsv(tab, dialog => numericUpDown(dialog).Value = 9);
        AssertShowsAllHits(tab, "Text");
        ConfigureCsv(tab, dialog =>
        {
            FieldNames(dialog).Checked = true;
            numericUpDown(dialog).Value = 0;
        });
        AssertShowsAllHits(tab, FIELD_NAMES);

        Pick(_defaultName);
        PumpUntilLoaded();
        Pick(CSV_NAME);
        PumpUntilLoaded();
        AssertShowsAllHits(tab, FIELD_NAMES);

        Reopen(file);
        PumpUntil(() => Windows().Any(window => window.FilterPipe != null));
        PumpUntilLoaded();
        AssertShowsAllHits(Windows().Single(window => window.FilterPipe != null), FIELD_NAMES);

        static NumericUpDown numericUpDown (Form dialog) => (NumericUpDown)dialog.Controls.Find("numericUpDownMinColumns", true).Single();
    }

    private static void AssertShowsAllHits (LogWindow tab, string columns, int hits = 20)
    {
        Assert.That(string.Join('|', tab.CurrentColumnizer.GetColumnNames()), Is.EqualTo(columns));
        Assert.That(tab.GatherSessionSnapshot().LineCount, Is.EqualTo(hits));
    }

    [Test]
    public void FilterTab_KeepsTheCsvColumns_WhenItsFileRollsOver ()
    {
        var file = CreateCsvFile("first.csv");
        Open(file);
        var tab = FilterToTab(WindowOf(file), 20);

        _ = CreateCsvFile("first.csv", 5);
        PumpUntil(() => tab.GatherSessionSnapshot().LineCount == 5);
        PumpUntilLoaded();

        AssertShowsAllHits(tab, FIELD_NAMES, hits: 5);
    }

    [Test]
    public void FilterTab_WithOneHit_ShowsItWithTheNewDelimiter ()
    {
        var file = CreateCsvFile("first.csv", 1);
        Open(file);
        var tab = FilterToTab(WindowOf(file), 1);
        Assert.That(tab.GetCellValue(0, 2).DisplayValue.ToString(), Is.EqualTo("0"));

        ConfigureCsv(tab, dialog => Delimiter(dialog).Text = ",");

        Assert.That(tab.GetCellValue(0, 2).DisplayValue.ToString(), Is.EqualTo("0;1;2"));
    }

    // The lines come from the CSV file in the end, whatever the tab in between shows.
    [Test]
    public void FilterTab_OfAFilterTab_ShowsEveryHitAsCsv ()
    {
        var file = CreateCsvFile("first.csv");
        Open(file);
        var tab = FilterToTab(WindowOf(file), 20);
        Pick(_defaultName);
        PumpUntilLoaded();
        var nested = FilterToTab(tab, 20);
        Assert.That(nested.CurrentColumnizer, Is.TypeOf<DefaultLogfileColumnizer>());

        Pick(CSV_NAME);
        PumpUntilLoaded();

        AssertShowsAllHits(nested, FIELD_NAMES);
    }

    [Test]
    public void FilterTab_OfAMultiFileTab_ComesBackWithEveryHit ()
    {
        SaveSessions();
        var first = CreateCsvFile("first.csv");
        var second = CreateCsvFile("second.csv");
        Open();
        var log = OpenAsMultiFileTab(first, second);
        PumpUntil(() => log.CurrentColumnizer is CsvColumnizer.CsvColumnizer);
        PumpUntilLoaded();
        AssertShowsAllHits(FilterToTab(log, 40), FIELD_NAMES, hits: 40);

        Reopen();
        _ = OpenAsMultiFileTab(first, second);
        PumpUntil(() => Windows().Any(window => window.FilterPipe != null));
        PumpUntilLoaded();

        var tab = Windows().Single(window => window.FilterPipe != null);
        AssertShowsAllHits(tab, FIELD_NAMES, hits: 40);
    }

    // A log with a CSV block. The first hit has the field names, not the first line of the file. A second load of the
    // restored tab would set its options to the preferences.
    [Test]
    public void FilterTab_ShownAsCsv_OfAFileWithAnotherColumnizer_ComesBackWithItsOptions ()
    {
        SaveSessions();
        _settings.Preferences.FilterTail = false;
        var file = CreateCsvFile("first.txt");
        File.WriteAllLines(file, ["Log started", .. File.ReadAllLines(file)]);
        Open(file);
        var tab = FilterToTab(WindowOf(file), 21);
        Pick(CSV_NAME);
        PumpUntilLoaded();
        AssertShowsAllHits(tab, FIELD_NAMES);
        FilterTail(tab).Checked = true;
        _ = FilterToTab(tab, 20);

        Reopen(file);
        PumpUntil(() => Windows().Length == 3);
        PumpUntilLoaded();

        var restored = Windows().Single(window => window.FilterPipe?.OriginWindow == WindowOf(file));
        AssertShowsAllHits(restored, FIELD_NAMES);
        Assert.That(FilterTail(restored).Checked, Is.True);
        AssertShowsAllHits(Windows().Single(window => window.FilterPipe?.OriginWindow == restored), FIELD_NAMES);

        static CheckBox FilterTail (LogWindow log) => (CheckBox)log.Controls.Find("filterTailCheckBox", true).Single();
    }

    [Test]
    public void CsvLinesAppendedToAFileWithOnlyFieldNames_AreShown ([Values] bool isMultiFile)
    {
        var file = CreateCsvFile("second.csv", 0);
        if (isMultiFile)
        {
            Open();
            _ = OpenAsMultiFileTab(CreateCsvFile("first.csv"), file);
            PumpUntil(() => WindowOf(file).CurrentColumnizer is CsvColumnizer.CsvColumnizer);
            PumpUntilLoaded();
        }
        else
        {
            Open(file);
        }

        var log = WindowOf(file);
        var count = log.GatherSessionSnapshot().LineCount;
        Assert.That(count, Is.EqualTo(isMultiFile ? 20 : 0));
        for (var i = 1; i <= 3; i++)
        {
            File.AppendAllLines(file, [$"new {i};1;2,3"]);
            PumpUntil(() => log.GatherSessionSnapshot().LineCount == count + i);
        }

        Assert.That(Columns(file), Is.EqualTo(new[] { FIELD_NAMES }));
    }

    [Test]
    public void MultiFileTab_ShowsTheFirstLineOfAFileWithoutFieldNames ()
    {
        var first = CreateCsvFile("first.csv");
        var second = Path.Join(_directory, "second.csv");
        File.WriteAllLines(second, Enumerable.Range(0, 5).Select(i => $"{i}|more,1|2")); // another delimiter would be detected here
        Open();
        var log = OpenAsMultiFileTab(first, second);
        PumpUntil(() => log.CurrentColumnizer is CsvColumnizer.CsvColumnizer);
        PumpUntilLoaded();

        AssertShowsAllHits(log, FIELD_NAMES, hits: 25);
        Assert.That(log.GetCellValue(3, 2).DisplayValue.ToString(), Is.EqualTo("3"));
    }

    [Test]
    public void ColumnizerPickedForADeletedFile_IsSaved ()
    {
        SaveSessions();
        Open(_firstFile);
        var isDead = false;
        _window!.CurrentLogWindow.FileNotFound += (_, _) => isDead = true;
        File.Delete(_firstFile);
        PumpUntil(() => isDead);

        Pick(_timestampName);
        CloseWindow();

        var session = JObject.Parse(File.ReadAllText(Directory.GetFiles(_directory, "*.lxp").Single()));
        Assert.That(session["Columnizer"]!["DisplayName"]!.ToString(), Is.EqualTo(_timestampName));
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

    private void CloseWindow ()
    {
        _window!.LogExpertProxy = null;
        _window.Close();
        _window.Dispose();
    }

    private void Reopen (params string[] fileNames)
    {
        CloseWindow();
        Open(fileNames);
    }

    private LogWindow OpenAsMultiFileTab (params string[] fileNames)
    {
        var files = (IFileOperationService)typeof(LogTabWindow).GetField("_fileOperationService", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(_window)!;
        return files.AddMultiFileTab(fileNames)!;
    }

    private void SaveSessions ()
    {
        _settings.Preferences.SaveSessions = true;
        _settings.Preferences.SaveLocation = SessionSaveLocation.SameDir;
    }

    private string CreateCsvFile (string name, int lineCount = 20)
    {
        var fileName = Path.Join(_directory, name);
        File.WriteAllLines(fileName, ["a;b;c,d", .. Enumerable.Range(0, lineCount).Select(line => $"{line};1;2,3")]);
        return fileName;
    }

    private void SetLastChosenCsvSettings (bool hasFieldNames)
    {
        CsvColumnizerConfig config = new();
        config.InitDefaults();
        config.HasFieldNames = hasFieldNames;
        File.WriteAllText(Path.Join(_directory, "csvcolumnizer.json"), JsonConvert.SerializeObject(config));
        PluginRegistry.PluginRegistry.Instance.RegisteredColumnizers.OfType<CsvColumnizer.CsvColumnizer>().Single().LoadConfig(_directory);
    }

    private LogWindow WindowOf (string fileName) => Windows().Single(log => log.FileName == fileName);

    private string[] Columns (params string[] fileNames) => [.. fileNames.Select(fileName => string.Join('|', WindowOf(fileName).CurrentColumnizer.GetColumnNames()))];

    private static CheckBox FieldNames (Form dialog) => (CheckBox)dialog.Controls.Find("checkBoxFieldNames", true).Single();

    private static TextBox Delimiter (Form dialog) => (TextBox)dialog.Controls.Find("delimiterTextBox", true).Single();

    private void ConfigureCsv (LogWindow log, Action<Form> edit, string closeButton = "okButton")
    {
        Activate(log);
        using var timer = WhenOpened("CsvColumnizerConfigDlg", edit, closeButton);
        ConfigureRow().PerformClick();
        PumpUntilLoaded();
    }

    private void ConfigureCsvInTheColumnizerDialog (LogWindow log, bool applyToAll, Action<Form> edit, string closeButton = "okButton", string csvCloseButton = "okButton")
    {
        UseColumnizerDialog(log, dialog =>
        {
            Select<CsvColumnizer.CsvColumnizer>(dialog);
            using var csvTimer = WhenOpened("CsvColumnizerConfigDlg", edit, csvCloseButton);
            ((Button)dialog.Controls["configButton"]!).PerformClick();
            ((CheckBox)dialog.Controls["applyToAllCheckBox"]!).Checked = applyToAll;
        }, closeButton);
    }

    private void UseColumnizerDialog (LogWindow log, Action<Form> edit, string closeButton = "okButton")
    {
        Activate(log);
        using var timer = WhenOpened("FilterSelectorForm", edit, closeButton);
        _window!.MainMenuStrip!.Items.Find("columnizerToolStripMenuItem", true).Single().PerformClick();
        PumpUntilLoaded();
    }

    private static void Select<TColumnizer> (Form columnizerDialog)
    {
        var columnizers = (ComboBox)columnizerDialog.Controls["filterComboBox"]!;
        columnizers.SelectedItem = columnizers.Items.OfType<TColumnizer>().Single();
    }

    private static System.Windows.Forms.Timer WhenOpened (string formName, Action<Form> edit, string closeButton)
    {
        var timer = new System.Windows.Forms.Timer { Interval = 50 };
        timer.Tick += (_, _) =>
        {
            if (Application.OpenForms[formName] is { } dialog)
            {
                timer.Stop();
                try
                {
                    edit(dialog);
                    ((Button)dialog.Controls.Find(closeButton, true).Single()).PerformClick();
                }
                catch
                {
                    dialog.Close(); // an open window would block the test run
                    throw;
                }
            }
        };
        timer.Start();
        return timer;
    }

    private void Activate (LogWindow log)
    {
        log.Activate();
        PumpUntil(() => _window!.CurrentLogWindow == log && Button.Enabled);
    }

    // IsLoading is false before the load starts, and at its end before the columnizer is chosen.
    private void PumpUntilLoaded () => PumpUntil(() => Windows().All(IsLoadComplete) && Button.Enabled);

    private static bool IsLoadComplete (LogWindow log) => (bool)typeof(LogWindow).GetField("_isLoadComplete", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(log)!;

    private LogWindow FilterToTab (LogWindow log, int hits)
    {
        Button SearchButton () => (Button)log.Controls.Find("filterSearchButton", true).Single();
        Activate(log);
        if (!SearchButton().Visible)
        {
            log.ToggleFilterPanel();
        }

        PumpUntil(() => SearchButton() is { Visible: true, Enabled: true });
        log.Controls.Find("filterComboBox", true).Single().Text = ";";
        SearchButton().PerformClick();
        PumpUntil(() => ((DataGridView)log.Controls.Find("filterGridView", true).Single()).RowCount == hits && SearchButton().Enabled);
        ((ToolStripMenuItem)typeof(LogWindow).GetField("filterToTabToolStripMenuItem", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(log)!).PerformClick();
        PumpUntil(() => _window!.CurrentLogWindow is { FilterPipe: not null } tab && tab != log);
        PumpUntilLoaded();
        return _window!.CurrentLogWindow;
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