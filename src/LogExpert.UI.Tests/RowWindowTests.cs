using System.Reflection;
using System.Runtime.Versioning;

using LogExpert.Core.Classes.Highlight;
using LogExpert.Core.Config;
using LogExpert.Core.Entities;
using LogExpert.Core.Interfaces;
using LogExpert.UI.Controls;
using LogExpert.UI.Controls.LogTabWindow;
using LogExpert.UI.Controls.LogWindow;

using Moq;

using NUnit.Framework;

namespace LogExpert.UI.Tests;

// The grid of a file with more than VisibleRows.WINDOW_SIZE lines holds only a window onto its rows.
[TestFixture]
[Apartment(ApartmentState.STA)]
[NonParallelizable]
[SupportedOSPlatform("windows")]
public sealed class RowWindowTests : IDisposable
{
    private const int LINE_COUNT = 250_000;
    private const int WINDOW_SIZE = VisibleRows.WINDOW_SIZE;

    private string _template = null!;
    private string _directory = null!;
    private string _fileName = null!;
    private Settings _settings = null!;
    private LogTabWindow? _window;
    private LogWindow _log = null!;
    private BufferedDataGridView _grid = null!;
    private WinFormsSynchronizationScope? _synchronization;

    [OneTimeSetUp]
    public void WriteTemplate ()
    {
        _template = Path.GetTempFileName();
        File.WriteAllLines(_template, Enumerable.Range(0, LINE_COUNT).Select(Text));
    }

    [OneTimeTearDown]
    public void DeleteTemplate () => File.Delete(_template);

    [SetUp]
    public void SetUp ()
    {
        _synchronization = new WinFormsSynchronizationScope();
        _directory = Path.Join(Path.GetTempPath(), "LogExpertRowWindowTests", Guid.NewGuid().ToString("N"));
        _ = Directory.CreateDirectory(_directory);
        _fileName = Path.Join(_directory, "large.log");
        File.Copy(_template, _fileName);
        _settings = new Settings();
        _settings.Preferences.MultiFileOptions = new MultiFileOptions();
        _settings.Preferences.AskForClose = false;
        _settings.Preferences.AutoPick = false;
        _settings.Preferences.OpenLastFiles = false;
        _settings.Preferences.SaveSessions = false;
        _settings.Preferences.HighlightGroupList = [new HighlightGroup { GroupName = "none" }, new HighlightGroup { GroupName = "hide", HighlightEntryList = [new HighlightEntry { SearchText = "OTHER", IsHideLine = true }] }];
        _ = PluginRegistry.PluginRegistry.Create(_directory, 50);

        Open();
        _log.FollowTailChanged(false, false);
        PumpOnce();
    }

    private void Open ()
    {
        var config = new Mock<IConfigManager>();
        _ = config.Setup(manager => manager.Settings).Returns(_settings);
        _ = config.Setup(manager => manager.ActiveConfigDir).Returns(_directory);
        _ = config.Setup(manager => manager.ActiveSessionDir).Returns(_directory);
        _window = new LogTabWindow([_fileName], 1, false, config.Object) { ShowInTaskbar = false, Opacity = 0 };
        _window.Show();
        PumpUntil(() => _window.CurrentLogWindow != null);
        _log = _window.CurrentLogWindow!;
        var loaded = Task.Run(_log.WaitForLoadingFinished);
        PumpUntil(() => loaded.IsCompleted);
        _grid = (BufferedDataGridView)_log.Controls.Find("dataGridView", true)[0];
    }

    [TearDown]
    public void TearDown ()
    {
        CloseWindow();
        _synchronization?.Dispose();
        Directory.Delete(_directory, true);
    }

    public void Dispose () => _window?.Dispose();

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

    private static string Text (int line) => $"2026-01-01 10:00:00.000 {(line % 4 == 0 ? "KEEP" : "OTHER")} line {line}";

    [Test]
    public void GridHoldsAtMostTheWindow ()
    {
        Assert.That(_grid.RowCount, Is.LessThanOrEqualTo(WINDOW_SIZE));
    }

    [TestCase(0)]
    [TestCase(95_000)]
    [TestCase(125_000)]
    [TestCase(LINE_COUNT - 1)]
    public void GotoLine_ShowsAndSelectsTheLine (int line)
    {
        _log.GotoLine(line);

        AssertCurrentLineIsDisplayed(line);
        Assert.That(SelectedLines(), Is.EqualTo(new[] { line }));
    }

    [Test]
    public void FileScrollBar_ReachesEveryLine ()
    {
        foreach (var line in new[] { 60_000, 220_000, 0, 177_777, LINE_COUNT - 1 })
        {
            ScrollFileTo(line);

            Assert.That(DisplayedLines(), Does.Contain(line));
        }
    }

    [Test]
    public void FileScrollBar_ShowsThePositionInTheWholeFile ()
    {
        _log.GotoLine(200_000);

        var scrollBar = FileScrollBar();
        Assert.That(scrollBar.Maximum, Is.EqualTo(LINE_COUNT - 1));
        Assert.That(scrollBar.Value, Is.EqualTo(DisplayedLines()[0]));
        Assert.That(scrollBar.Visible, Is.True);
    }

    [Test]
    public void ScrollingAway_KeepsCurrentLineAndSelection ()
    {
        _log.GotoLine(100);

        ScrollFileTo(225_000);
        Assert.That(_log.CurrentLineNum, Is.EqualTo(100));
        Assert.That(SelectedLines(), Is.EqualTo(new[] { 100 }));
        Assert.That(_grid.SelectedRows, Is.Empty, "no other line may look selected");

        ScrollFileTo(95);
        Assert.That(_grid.CurrentCellAddress.Y, Is.EqualTo(100));
        Assert.That(_grid.SelectedRows, Has.Count.EqualTo(1));
    }

    [TestCase(Keys.Down, 125_001)]
    [TestCase(Keys.Up, 124_999)]
    [TestCase(Keys.Control | Keys.End, LINE_COUNT - 1)]
    [TestCase(Keys.Control | Keys.Home, 0)]
    public void Key_MovesFromTheCurrentLine_EvenAfterScrollingAway (Keys key, int expectedLine)
    {
        _log.GotoLine(125_000);
        ScrollFileTo(2_000);

        Press(key);

        AssertCurrentLineIsDisplayed(expectedLine);
        Assert.That(SelectedLines(), Is.EqualTo(new[] { expectedLine }));
    }

    [Test]
    public void PageDown_CrossesTheEdgeOfTheWindow_WithoutSkippingLines ()
    {
        _ = SelectNearTheEdgeOfTheFirstWindow();
        var windowStart = _grid.Rows[0].Cells[1].Value.ToString();
        for (var i = 0; i < 12; i++)
        {
            var displayed = DisplayedLines();
            Press(Keys.PageDown);
            AssertCurrentLineIsDisplayed(_log.CurrentLineNum);
            Assert.That(DisplayedLines()[0], Is.InRange(displayed[0], displayed[^1] + 1), "no line may be skipped");
        }

        Assert.That(_grid.Rows[0].Cells[1].Value.ToString(), Is.Not.EqualTo(windowStart), "the window did not move");
    }

    [Test]
    public void CtrlA_SelectsTheWholeFile ()
    {
        Press(Keys.Control | Keys.A);

        Assert.That(SelectedLines(), Is.EqualTo(Enumerable.Range(0, LINE_COUNT)));
    }

    [Test]
    public void ShiftClick_FarFromTheCurrentLine_SelectsEverythingBetween ()
    {
        _log.GotoLine(500);
        ScrollFileTo(180_000);
        var clicked = DisplayedLines()[3];

        Assert.That(_grid.SelectRangeTo!(_grid.FirstDisplayedScrollingRowIndex + 3, 1), Is.True);

        Assert.That(SelectedLines(), Is.EqualTo(Enumerable.Range(500, clicked - 500 + 1)));
        Assert.That(_log.CurrentLineNum, Is.EqualTo(clicked));
        ScrollFileTo(90_000);
        Assert.That(_grid.Rows.GetRowState(_grid.FirstDisplayedScrollingRowIndex).HasFlag(DataGridViewElementStates.Selected), Is.True, "the range must look selected everywhere");
    }

    [Test]
    public void ANewSelection_ReplacesTheOneOutsideTheWindow ()
    {
        Press(Keys.Control | Keys.A);

        _log.GotoLine(160_000);

        Assert.That(SelectedLines(), Is.EqualTo(new[] { 160_000 }));
    }

    [Test]
    public void FollowTail_ShowsNewLinesAcrossSeveralWindows ()
    {
        _log.FollowTailChanged(true, false);
        var count = LINE_COUNT;
        for (var i = 0; i < 4; i++)
        {
            File.AppendAllLines(_fileName, Enumerable.Range(count, 30_000).Select(Text));
            count += 30_000;
            var expected = count;
            PumpUntil(() => DisplayedLines().Contains(expected - 1));
            Assert.That(_grid.RowCount, Is.LessThanOrEqualTo(WINDOW_SIZE));
        }
    }

    [Test]
    public void Append_WhileReadingElsewhere_ChangesNothingOnScreen ()
    {
        _log.GotoLine(120_000);
        var displayed = DisplayedLines();
        var scrollBar = FileScrollBar();

        File.AppendAllLines(_fileName, Enumerable.Range(LINE_COUNT, 500).Select(Text));
        PumpUntil(() => scrollBar.Maximum == LINE_COUNT + 500 - 1);

        Assert.That(DisplayedLines(), Is.EqualTo(displayed));
        Assert.That(_log.CurrentLineNum, Is.EqualTo(120_000));
    }

    [Test]
    public void FocusOrNewLines_WhileTheCurrentLineIsElsewhere_KeepTheSelection ([Values] bool selectAll)
    {
        _log.GotoLine(100);
        if (selectAll)
        {
            Press(Keys.Control | Keys.A);
        }

        ScrollFileTo(LINE_COUNT - 1);
        var selected = SelectedLines();

        _ = typeof(Control).GetMethod("OnEnter", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(_grid, [EventArgs.Empty]);
        Assert.That(SelectedLines(), Is.EqualTo(selected), "after getting the focus");

        File.AppendAllLines(_fileName, Enumerable.Range(LINE_COUNT, 50).Select(Text));
        PumpUntil(() => _grid.FileScrollBar!.Maximum == LINE_COUNT + 50 - 1);
        Assert.That(SelectedLines(), Is.EqualTo(selected), "after new lines");
        Assert.That(_log.CurrentLineNum, Is.EqualTo(100));
    }

    [Test]
    public void ChangingTheColumnizer_WhileTheCurrentLineIsElsewhere_KeepsIt ()
    {
        _log.GotoLine(100);
        ScrollFileTo(225_000);
        var displayed = DisplayedLines();

        _log.ForceColumnizer(new LogExpert.Core.Classes.Columnizer.TimestampColumnizer());
        PumpOnce();

        Assert.That(_log.CurrentLineNum, Is.EqualTo(100));
        Assert.That(SelectedLines(), Is.EqualTo(new[] { 100 }));
        Assert.That(DisplayedLines()[0], Is.EqualTo(displayed[0]));
    }

    [Test]
    public void HidingLines_BelowTheWindowSize_UsesTheGridsOwnScrollBarAgain ()
    {
        _log.GotoLine(160_000);

        _log.SetCurrentHighlightGroup("hide");
        PumpUntil(() => _log.HiddenLineCount == LINE_COUNT / 4 * 3);
        PumpOnce();

        AssertCurrentLineIsDisplayed(160_000);
        Assert.That(DisplayedLines(), Has.All.Matches<int>(line => line % 4 == 0));
        Assert.That(_grid.RowCount, Is.EqualTo(LINE_COUNT / 4));
        Assert.That(_grid.FileScrollBar!.Visible, Is.False);
    }

    [Test]
    public void DisplayedText_IsThatOfTheLine ()
    {
        ScrollFileTo(177_123);

        var row = _grid.FirstDisplayedScrollingRowIndex;
        Assert.That(_grid.Rows[row].Cells[1].Value.ToString(), Is.EqualTo("177124"));
        Assert.That(((ColumnizerLib.IColumnMemory)_grid.Rows[row].Cells[2].Value).DisplayValue.ToString(), Is.EqualTo(Text(177_123)));
    }

    // Line 1 is current while the end is shown: the state after opening a file that is followed.
    [TestCase(Keys.Control | Keys.Home, 0)]
    [TestCase(Keys.Down, 1)]
    [TestCase(Keys.PageUp, 0)]
    [TestCase(Keys.None, 3)]
    public void LeavingTheEnd_StopsFollowing (Keys key, int expectedLine)
    {
        _log.FollowTailChanged(true, false);
        PumpOnce();
        Assert.That(DisplayedLines(), Does.Contain(LINE_COUNT - 1));

        if (key == Keys.None)
        {
            _log.GotoLine(expectedLine);
        }
        else
        {
            Press(key);
        }

        AssertCurrentLineIsDisplayed(expectedLine);
        AppendAndWait(10);
        AssertCurrentLineIsDisplayed(expectedLine);
    }

    [Test]
    public void FollowingAgain_AfterScrollingAway_ShowsNewLines ()
    {
        _log.GotoLine(3);
        _log.FollowTailChanged(true, false);

        AppendAndWait(10);

        Assert.That(DisplayedLines(), Does.Contain(LINE_COUNT + 9));
    }

    [TestCase(Keys.Left)]
    [TestCase(Keys.Right)]
    [TestCase(Keys.Home)]
    [TestCase(Keys.End)]
    public void ColumnKeys_AfterScrollingAway_StayInTheCurrentLine (Keys key)
    {
        _log.GotoLine(125_000);
        ScrollFileTo(2_000);

        Press(key);

        AssertCurrentLineIsDisplayed(125_000);
        Assert.That(SelectedLines(), Is.EqualTo(new[] { 125_000 }));
    }

    [TestCase(Keys.Down, 100, 101)]
    [TestCase(Keys.Up, 99, 100)]
    [TestCase(Keys.Control | Keys.End, 100, LINE_COUNT - 1)]
    [TestCase(Keys.Control | Keys.Home, 0, 100)]
    public void ShiftKey_AfterScrollingAway_ExtendsTheSelectionFromTheCurrentLine (Keys key, int first, int last)
    {
        _log.GotoLine(100);
        ScrollFileTo(200_000);
        var statusLine = -1;
        _log.StatusLineEvent += (_, args) => statusLine = args.CurrentLineNum;

        Press(key | Keys.Shift);

        Assert.That(SelectedLines(), Is.EqualTo(Enumerable.Range(first, last - first + 1)));
        AssertCurrentLineIsDisplayed(first == 100 ? last : first);
        Assert.That(statusLine, Is.EqualTo(_log.CurrentLineNum + 1), "status line");
    }

    [Test]
    public void ShiftPageDown_CrossesTheEdgeOfTheWindow ()
    {
        var start = SelectNearTheEdgeOfTheFirstWindow();
        var firstRow = _grid.Rows[0].Cells[1].Value.ToString();
        for (var i = 0; i < 10; i++)
        {
            Press(Keys.PageDown | Keys.Shift);
        }

        Assert.That(_log.CurrentLineNum, Is.GreaterThan(start + 100));
        Assert.That(_grid.Rows[0].Cells[1].Value.ToString(), Is.Not.EqualTo(firstRow), "the window did not move");
        Assert.That(SelectedLines(), Is.EqualTo(Enumerable.Range(start, _log.CurrentLineNum - start + 1)));
        AssertCurrentLineIsDisplayed(_log.CurrentLineNum);
    }

    [Test]
    public void SecondShiftClick_StillStartsAtTheFirstClickedLine ()
    {
        _log.GotoLine(125_000);
        Assert.That(_grid.SelectRangeTo!(_grid.CurrentCellAddress.Y + 10, 1), Is.True);
        ScrollFileTo(168_000);
        var clicked = DisplayedLines()[2];

        Assert.That(_grid.SelectRangeTo!(_grid.FirstDisplayedScrollingRowIndex + 2, 2), Is.True);

        Assert.That(SelectedLines(), Is.EqualTo(Enumerable.Range(125_000, clicked - 125_000 + 1)));
        Assert.That(_grid.CurrentCellAddress.X, Is.EqualTo(2));
    }

    [Test]
    public void Bookmark_AfterScrollingAway_IsSetAtTheCurrentLine ()
    {
        _log.GotoLine(100);
        ScrollFileTo(200_000);

        _log.ToggleBookmark();

        ScrollFileTo(95);
        Assert.That(_log.GetBookmarkForLine(100), Is.Not.Null);
    }

    [Test]
    public void RowHeight_AfterScrollingAway_ChangesAtTheCurrentLine ()
    {
        _log.GotoLine(100);
        var height = _grid.Rows[100].Height;
        ScrollFileTo(200_000);

        _ = typeof(LogWindow).GetMethod("ChangeRowHeight", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(_log, [false]);

        ScrollFileTo(95);
        Assert.That(_grid.Rows[100].Height, Is.GreaterThan(height));
        Assert.That(_grid.Rows[101].Height, Is.EqualTo(height));
    }

    [Test]
    public void CurrentColumn_StaysWhenTheWindowMoves ([Values] bool hideFirstColumn)
    {
        _log.GotoLine(100);
        _grid.CurrentCell = _grid.Rows[100].Cells[2];
        _grid.Columns[0].Visible = !hideFirstColumn;

        ScrollFileTo(200_000);
        ScrollFileTo(95);

        Assert.That(_grid.CurrentCellAddress, Is.EqualTo(new Point(2, 100)));
    }

    [Test]
    public void SelectedCells_SurviveScrollingAway_AndCanBeCopiedThere ()
    {
        using var turn = new ClipboardTurn();
        _log.SetCellSelectionMode(true);
        _log.GotoLine(100);
        _grid.ClearSelection();
        _grid.Rows[100].Cells[2].Selected = true;
        _grid.Rows[101].Cells[2].Selected = true;
        ScrollFileTo(200_000);
        Assert.That(_grid.SelectedCells, Is.Empty);
        var displayed = DisplayedLines();

        Clipboard.Clear();
        Copy();

        Assert.That(ClipboardText.Read(), Does.Contain("line 100").And.Contain("line 101"));
        Assert.That(DisplayedLines(), Is.EqualTo(displayed), "copying must not scroll");
        ScrollFileTo(95);
        Assert.That(_grid.SelectedCells.Cast<DataGridViewCell>().Select(cell => cell.RowIndex).Order(), Is.EqualTo(new[] { 100, 101 }));
    }

    [Test]
    public void SelectedCells_TooFarApart_AreNotCopied ()
    {
        using var turn = new ClipboardTurn();
        _log.SetCellSelectionMode(true);
        _log.GotoLine(100);
        ScrollFileTo(200_000);
        _log.GotoLine(200_000);
        var cells = (List<(int Row, int Column)>)typeof(VisibleRows).GetField("_cellsOutside", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(Rows())!;
        cells.Add((100, 2));
        var error = string.Empty;
        _log.StatusLineEvent += (_, args) => error = args.StatusText;

        Clipboard.SetText("before");
        Copy();

        Assert.That(error, Is.EqualTo(Resources.LogWindow_UI_StatusLineError_CellSelectionTooLarge));
        Assert.That(ClipboardText.Read(), Is.EqualTo("before"));
    }

    // The grid can not take back whole rows that are selected in cell mode.
    [Test]
    public void SwitchingToCellMode_AfterScrollingAway_LeavesNoSelectedRows ()
    {
        _log.GotoLine(100);
        ScrollFileTo(200_000);

        _log.SetCellSelectionMode(true);
        ScrollFileTo(95);

        Assert.That(_grid.Rows.GetRowCount(DataGridViewElementStates.Selected), Is.Zero);
        Assert.That(_log.CurrentLineNum, Is.EqualTo(100));
    }

    [Test]
    public void SavedPosition_InCellMode_SelectsOnlyACell ()
    {
        _log.SetCellSelectionMode(true);

        Rows().RestorePosition(new GridPosition(CurrentLine: 40_000, FirstDisplayedLine: 210_000));
        ScrollFileTo(39_995);

        Assert.That(_grid.Rows.GetRowCount(DataGridViewElementStates.Selected), Is.Zero);
        Assert.That(_grid.SelectedCells.Cast<DataGridViewCell>().Select(cell => _grid.Rows[cell.RowIndex].Cells[1].Value.ToString()), Is.EqualTo(new[] { "40001" }));
    }

    // The control for the time would clamp to an upper limit of the year 1.
    [Test]
    public void EndOfFileWithoutTimestamps_LeavesTheTimeUnlimited ()
    {
        CloseWindow();
        File.WriteAllLines(_fileName, Enumerable.Range(0, 100).Select(Text).Concat(Enumerable.Repeat("no time", 10_100)));
        Open();
        var state = (Core.EventArguments.GuiStateEventArgs)typeof(LogWindow).GetField("_guiStateArgs", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(_log)!;
        _log.ForceColumnizer(new Core.Classes.Columnizer.TimestampColumnizer());

        _log.TimeshiftEnabled(false, string.Empty);

        Assert.That(state.MinTimestamp, Is.EqualTo(new DateTime(2026, 1, 1, 10, 0, 0)));
        Assert.That(state.MaxTimestamp, Is.EqualTo(DateTime.MaxValue));
    }

    [Test]
    public void CtrlA_InCellMode_ShowsAMessage ()
    {
        _log.SetCellSelectionMode(true);
        _log.GotoLine(100);
        var error = string.Empty;
        _log.StatusLineEvent += (_, args) => error = args.StatusText;

        var selectedRows = _grid.Rows.GetRowCount(DataGridViewElementStates.Selected);
        Press(Keys.Control | Keys.A);

        Assert.That(error, Is.EqualTo(Resources.LogWindow_UI_StatusLineError_CellSelectionTooLarge));
        Assert.That(_grid.Rows.GetRowCount(DataGridViewElementStates.Selected), Is.EqualTo(selectedRows));
    }

    [Test]
    public void OpenEdit_IsWrittenToItsLine_WhenTheWindowMoves ()
    {
        _log.GotoLine(100);
        _grid.CurrentCell = _grid.Rows[100].Cells[2];
        var editedLine = string.Empty;
        _grid.CellValuePushed += (_, args) => editedLine = _grid.Rows[args.RowIndex].Cells[1].Value.ToString()!;
        Assert.That(_grid.BeginEdit(false), Is.True);
        _grid.EditingControl!.Text = "changed";
        _grid.NotifyCurrentCellDirty(true);

        ScrollFileTo(200_000);

        Assert.That(editedLine, Is.EqualTo("101"));
    }

    [Test]
    public void RecreatedHandle_KeepsCurrentLineAndSelection ()
    {
        _log.GotoLine(100);
        ScrollFileTo(200_000);

        _ = typeof(Control).GetMethod("RecreateHandle", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(_grid, null);
        PumpOnce();

        Assert.That(_log.CurrentLineNum, Is.EqualTo(100));
        Assert.That(SelectedLines(), Is.EqualTo(new[] { 100 }));
    }

    [Test]
    public void MouseWheel_AtTheEdgeOfTheWindow_GoesOn ()
    {
        _ = SelectNearTheEdgeOfTheFirstWindow();
        var firstRow = _grid.Rows[0].Cells[1].Value.ToString();
        var wheel = typeof(Control).GetMethod("OnMouseWheel", BindingFlags.Instance | BindingFlags.NonPublic)!;
        var first = DisplayedLines()[0];
        for (var i = 0; i < 30; i++)
        {
            _ = wheel.Invoke(_grid, [new HandledMouseEventArgs(MouseButtons.None, 0, 10, 10, -120)]);
            var next = DisplayedLines()[0];
            Assert.That(next, Is.EqualTo(first + SystemInformation.MouseWheelScrollLines));
            first = next;
        }

        Assert.That(_grid.Rows[0].Cells[1].Value.ToString(), Is.Not.EqualTo(firstRow), "the window did not move");
    }

    [Test]
    public void Truncation_WhileTheWindowIsAtTheEnd_ShowsTheNewContent ([Values(300, 150_000)] int newLineCount)
    {
        _log.GotoLine(LINE_COUNT - 1);

        File.WriteAllLines(_fileName, Enumerable.Range(1_000_000, newLineCount).Select(Text));

        PumpUntil(() => ((ILogLineSource)_log).LineCount == newLineCount && _grid.RowCount > 0);
        PumpFor(500);
        _log.GotoLine(newLineCount - 1);
        AssertCurrentLineIsDisplayed(newLineCount - 1);
        Assert.That(DisplayedText(_grid.CurrentCellAddress.Y), Does.EndWith($" line {1_000_000 + newLineCount - 1}"));
        Assert.That(_grid.FileScrollBar!.Visible, Is.EqualTo(newLineCount > WINDOW_SIZE));
    }

    [Test]
    public void NewFile_WhileFollowing_KeepsFollowing ([Values(300, 150_000)] int newLineCount)
    {
        _log.FollowTailChanged(true, false);
        PumpOnce();

        var next = Path.Join(_directory, "next.tmp");
        File.WriteAllLines(next, Enumerable.Range(1_000_000, newLineCount).Select(Text));
        File.Move(_fileName, _fileName + ".old");
        File.Move(next, _fileName);
        PumpUntil(() => ((ILogLineSource)_log).LineCount == newLineCount && _grid.RowCount > 0);
        PumpFor(500);
        File.AppendAllLines(_fileName, [Text(1_000_000 + newLineCount)]);
        PumpUntil(() => ((ILogLineSource)_log).LineCount == newLineCount + 1);
        PumpFor(500);

        Assert.That(_log.GatherSessionSnapshot().FollowTail, Is.True, "follow tail");
        Assert.That(DisplayedLines()[^1], Is.EqualTo(newLineCount));
        Assert.That(DisplayedText(_grid.RowCount - 1), Does.EndWith($" line {1_000_000 + newLineCount}"));
    }

    [Test]
    public void GrowingPastTheWindowSize_WhileFollowing_KeepsShowingTheEnd ()
    {
        CloseWindow();
        File.WriteAllLines(_fileName, Enumerable.Range(0, WINDOW_SIZE - 50).Select(Text));
        Open();
        Assert.That(_grid.FileScrollBar?.Visible ?? false, Is.False);

        var count = WINDOW_SIZE - 50;
        for (var i = 0; i < 4; i++)
        {
            File.AppendAllLines(_fileName, Enumerable.Range(count, 40).Select(Text));
            count += 40;
            var last = count - 1;
            PumpUntil(() => DisplayedLines().Contains(last));
        }

        Assert.That(_grid.FileScrollBar!.Visible, Is.True);
        Assert.That(_grid.RowCount, Is.LessThanOrEqualTo(WINDOW_SIZE));
    }

    [Test]
    public void SavedPosition_IsRestoredInTheMiddleOfTheFile ()
    {
        var rows = Rows();

        rows.RestorePosition(new GridPosition(CurrentLine: 40_000, FirstDisplayedLine: 210_000));

        Assert.That(DisplayedLines()[0], Is.EqualTo(210_000));
        Assert.That(_log.CurrentLineNum, Is.EqualTo(40_000));
        Assert.That(SelectedLines(), Is.EqualTo(new[] { 40_000 }));
        Assert.That(() => rows.SelectLines(LINE_COUNT - 2, LINE_COUNT + 500), Throws.Nothing);
        Assert.That(SelectedLines(), Is.EqualTo(new[] { 40_000, LINE_COUNT - 2, LINE_COUNT - 1 }));
    }

    private VScrollBar FileScrollBar () => _grid.FileScrollBar!;

    // The next steps down move the window.
    private int SelectNearTheEdgeOfTheFirstWindow ()
    {
        const int line = WINDOW_SIZE - (WINDOW_SIZE / 10) - 40;
        _log.GotoLine(0);
        ScrollFileTo(line - 5);
        Assert.That(_grid.Rows[0].Cells[1].Value.ToString(), Is.EqualTo("1"), "the window must still start at the first line");
        _grid.CurrentCell = _grid.Rows[line].Cells[0];
        return line;
    }

    private void ScrollFileTo (int line)
    {
        var scrollBar = FileScrollBar();
        var scroll = typeof(ScrollBar).GetMethod("OnScroll", BindingFlags.Instance | BindingFlags.NonPublic)!;
        _ = scroll.Invoke(scrollBar, [new ScrollEventArgs(ScrollEventType.ThumbTrack, line)]);
        _ = scroll.Invoke(scrollBar, [new ScrollEventArgs(ScrollEventType.EndScroll, line)]);
        _log.FollowTailChanged(false, false);
        PumpOnce();
    }

    private void Press (Keys key)
    {
        _ = typeof(Control).GetMethod("OnKeyDown", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(_grid, [new KeyEventArgs(key)]);
        PumpOnce();
    }

    private List<int> SelectedLines () => _log.GetSelectedContent();

    private int[] DisplayedLines ()
    {
        return [.. Enumerable.Range(_grid.FirstDisplayedScrollingRowIndex, _grid.DisplayedRowCount(true)).Select(row => int.Parse(_grid.Rows[row].Cells[1].Value.ToString()!, System.Globalization.CultureInfo.InvariantCulture) - 1)];
    }

    private void AssertCurrentLineIsDisplayed (int line)
    {
        Assert.That(_log.CurrentLineNum, Is.EqualTo(line));
        Assert.That(DisplayedLines(), Does.Contain(line));
        Assert.That(_grid.CurrentCellAddress.Y, Is.InRange(_grid.FirstDisplayedScrollingRowIndex, _grid.FirstDisplayedScrollingRowIndex + _grid.DisplayedRowCount(true)));
    }

    // Tab with Ctrl changes the file; the grid gets the key as well.
    [TestCase(Keys.Control | Keys.Tab)]
    [TestCase(Keys.Control | Keys.Shift | Keys.Tab)]
    [TestCase(Keys.Space)]
    [TestCase(Keys.Alt | Keys.Space)]
    public void KeysThatDoNotMove_WhileFollowing_KeepFollowing (Keys key)
    {
        _log.FollowTailChanged(true, false);
        PumpOnce();

        Press(key);

        Assert.That(DisplayedLines(), Does.Contain(LINE_COUNT - 1));
        AppendAndWait(10);
        Assert.That(DisplayedLines(), Does.Contain(LINE_COUNT + 9));
    }

    [Test]
    public void ShiftDown_AfterDraggingTheMouse_StartsWhereTheDragBegan ()
    {
        ScrollFileTo(125_000);
        var first = _grid.FirstDisplayedScrollingRowIndex;
        Mouse("OnMouseDown", CellCenter(first + 2));
        Mouse("OnMouseMove", CellCenter(first + 6));
        Mouse("OnMouseUp", CellCenter(first + 6));
        Assert.That(SelectedLines(), Is.EqualTo(Enumerable.Range(125_002, 5)), "dragging");

        Press(Keys.Shift | Keys.Down);

        Assert.That(SelectedLines(), Is.EqualTo(Enumerable.Range(125_002, 6)));
    }

    [Test]
    public void ShiftDown_AfterRestoringAPosition_StartsAtItsLine ()
    {
        var statusLine = -1;
        _log.StatusLineEvent += (_, args) => statusLine = args.CurrentLineNum;
        Rows().RestorePosition(new GridPosition(CurrentLine: 40_000, FirstDisplayedLine: 210_000));
        Assert.That(statusLine, Is.EqualTo(40_001), "status line");

        Press(Keys.Shift | Keys.Down);

        Assert.That(SelectedLines(), Is.EqualTo(new[] { 40_000, 40_001 }));
    }

    [TestCase(Keys.Shift | Keys.Down)]
    [TestCase(Keys.Control | Keys.A)]
    public void Selecting_KeepsTheCurrentColumn (Keys key)
    {
        _log.GotoLine(125_000);
        _grid.CurrentCell = _grid.Rows[_grid.CurrentCellAddress.Y].Cells[2];

        Press(key);

        Assert.That(_grid.CurrentCellAddress.X, Is.EqualTo(2));
    }

    [Test]
    public void ClickOnAColumnHeader_AfterScrollingAway_KeepsTheSelection ()
    {
        _log.GotoLine(100);
        ScrollFileTo(200_000);
        var header = _grid.GetCellDisplayRectangle(2, -1, false);

        Mouse("OnMouseDown", new Point(header.Left + 20, header.Top + 5));
        Mouse("OnMouseUp", new Point(header.Left + 20, header.Top + 5));

        Assert.That(SelectedLines(), Is.EqualTo(new[] { 100 }));
        Assert.That(_log.CurrentLineNum, Is.EqualTo(100));
    }

    [Test]
    public void SelectedCellOutside_IsDropped_WhenTheColumnsChange ()
    {
        _log.ForceColumnizer(new Core.Classes.Columnizer.TimestampColumnizer());
        _log.SetCellSelectionMode(true);
        _log.GotoLine(100);
        _grid.CurrentCell = _grid.Rows[100].Cells[_grid.ColumnCount - 1];
        ScrollFileTo(200_000);

        _log.ForceColumnizer(new LogExpert.Core.Entities.DefaultLogfileColumnizer());
        ScrollFileTo(95);

        Assert.That(DisplayedLines()[0], Is.EqualTo(95));
        Assert.That(_log.CurrentLineNum, Is.EqualTo(100));
        Assert.That(_grid.SelectedCells, Is.Empty);
    }

    // The window for the copy and the one that is displayed have rows in common.
    [Test]
    public void CopyingACellOutside_OfANeighboringWindow_DoesNotScroll ()
    {
        _log.SetCellSelectionMode(true);
        _log.GotoLine(60_000);
        _log.GotoLine(120_000);
        ScrollFileTo(10);
        var displayed = DisplayedLines();
        Assert.That(_grid.SelectedCells, Is.Empty, "the cell must be outside");

        Copy();

        Assert.That(DisplayedLines(), Is.EqualTo(displayed));
    }

    [Test]
    public void LeftKey_InTheFirstColumn_DoesNotShowOtherLines ()
    {
        var line = SelectNearTheEdgeOfTheFirstWindow();
        _grid.CurrentCell = _grid.Rows[line + 1_000].Cells[0];
        _grid.FirstDisplayedScrollingRowIndex = 10_000;

        Press(Keys.Left);

        Assert.That(DisplayedLines()[0], Is.EqualTo(10_000));
    }

    [Test]
    public void ShiftEnd_InCellMode_ShowsAMessage ()
    {
        _log.SetCellSelectionMode(true);
        _log.GotoLine(100);
        var error = string.Empty;
        _log.StatusLineEvent += (_, args) => error = args.StatusText;

        Press(Keys.Control | Keys.Shift | Keys.End);

        Assert.That(error, Is.EqualTo(Resources.LogWindow_UI_StatusLineError_CellSelectionTooLarge));
        AssertCurrentLineIsDisplayed(100);
    }

    [TestCase(Keys.Control | Keys.Insert)]
    [TestCase(Keys.Control | Keys.Shift | Keys.C)]
    public void CopyKeysOfTheGrid_AfterScrollingAway_CopyTheSelectedLine (Keys key)
    {
        using var turn = new ClipboardTurn();
        _log.GotoLine(100);
        ScrollFileTo(200_000);
        Clipboard.Clear();

        Press(key);

        Assert.That(ClipboardText.Read().Trim(), Does.EndWith(Text(100)));
    }

    // The grid resizes a column with these.
    [TestCase(Keys.Alt | Keys.Left)]
    [TestCase(Keys.Alt | Keys.Right)]
    public void AltKeys_AfterScrollingAway_KeepTheCurrentLine (Keys key)
    {
        _log.GotoLine(100);
        ScrollFileTo(200_000);

        Press(key);

        AssertCurrentLineIsDisplayed(100);
        Assert.That(SelectedLines(), Is.EqualTo(new[] { 100 }));
    }

    [Test]
    public void ShiftClick_InCellMode_AfterScrollingAway_ShowsAMessage ()
    {
        _log.SetCellSelectionMode(true);
        _log.GotoLine(100);
        ScrollFileTo(200_000);
        var error = string.Empty;
        _log.StatusLineEvent += (_, args) => error = args.StatusText;

        Assert.That(_grid.SelectRangeTo!(_grid.FirstDisplayedScrollingRowIndex + 2, 2), Is.True);

        Assert.That(error, Is.EqualTo(Resources.LogWindow_UI_StatusLineError_CellSelectionTooLarge));
        Assert.That(_log.CurrentLineNum, Is.EqualTo(100));
    }

    [Test]
    public void MultiFileRollover_ShiftsTheLines ([Values] bool isFollowing)
    {
        const int dropped = 30_000;
        CloseWindow();
        File.WriteAllLines(_fileName + ".1", Enumerable.Range(1_000_000, dropped).Select(Text));
        Open();
        var finished = false;
        _log.ProgressBarUpdate += (_, progress) => finished |= !progress.Visible;
        _log.SwitchMultiFile(true);
        PumpUntil(() => finished && ((ILogLineSource)_log).LineCount == dropped + LINE_COUNT && _grid.RowCount > 0);
        var loaded = Task.Run(_log.WaitForLoadingFinished);
        PumpUntil(() => loaded.IsCompleted);
        _log.GotoLine(dropped + 130_000);
        _log.FollowTailChanged(isFollowing, false);
        PumpOnce();

        var next = Path.Join(_directory, "next.tmp");
        File.WriteAllLines(next, Enumerable.Range(LINE_COUNT, 3).Select(Text));
        File.Delete(_fileName + ".1");
        File.Move(_fileName, _fileName + ".1");
        File.Move(next, _fileName);
        PumpUntil(() => ((ILogLineSource)_log).LineCount == LINE_COUNT + 3 && _grid.FileScrollBar!.Maximum == LINE_COUNT + 2);
        PumpFor(500);

        if (isFollowing)
        {
            Assert.That(DisplayedLines()[^1], Is.EqualTo(LINE_COUNT + 2));
            Assert.That(DisplayedText(_grid.RowCount - 1), Does.EndWith($" line {LINE_COUNT + 2}"));
            Assert.That(_log.CurrentLineNum, Is.Zero, "as without a window");
        }
        else
        {
            AssertCurrentLineIsDisplayed(130_000);
            Assert.That(SelectedLines(), Is.EqualTo(new[] { 130_000 }));
            Assert.That(DisplayedText(_grid.CurrentCellAddress.Y), Does.EndWith(" line 130000"));
        }
    }

    private Point CellCenter (int gridRow)
    {
        var cell = _grid.GetCellDisplayRectangle(2, gridRow, true);
        return new Point(cell.Left + (cell.Width / 2), cell.Top + (cell.Height / 2));
    }

    private void Mouse (string method, Point location)
    {
        _ = typeof(Control).GetMethod(method, BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(_grid, [new MouseEventArgs(MouseButtons.Left, 1, location.X, location.Y, 0)]);
    }

    private VisibleRows Rows () => (VisibleRows)typeof(LogWindow).GetField("_visibleRows", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(_log)!;

    private void Copy ()
    {
        _ = typeof(LogWindow).GetMethod("CopyMarkedLinesToClipboard", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(_log, null);
    }

    private void AppendAndWait (int count)
    {
        File.AppendAllLines(_fileName, Enumerable.Range(LINE_COUNT, count).Select(Text));
        PumpUntil(() => _grid.FileScrollBar!.Maximum == LINE_COUNT + count - 1);
        PumpFor(200);
    }

    private string DisplayedText (int gridRow) => string.Join(' ', Enumerable.Range(2, _grid.ColumnCount - 2).Select(column => ((ColumnizerLib.IColumnMemory)_grid.Rows[gridRow].Cells[column].Value).DisplayValue.ToString()));

    private static void PumpFor (int milliseconds)
    {
        var timer = System.Diagnostics.Stopwatch.StartNew();
        PumpUntil(() => timer.ElapsedMilliseconds > milliseconds);
    }

    private static void PumpOnce () => Application.DoEvents();

    private static void PumpUntil (Func<bool> condition)
    {
        var timer = System.Diagnostics.Stopwatch.StartNew();
        while (!condition())
        {
            Assert.That(timer.Elapsed, Is.LessThan(TimeSpan.FromSeconds(15)), "Timed out waiting for the Log Window");
            PumpOnce();
            Thread.Sleep(1);
        }
    }
}