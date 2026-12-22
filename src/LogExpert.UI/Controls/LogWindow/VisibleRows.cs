using System.ComponentModel;

using LogExpert.Core.Classes.Highlight;

namespace LogExpert.UI.Controls.LogWindow;

/// <summary>The selected and first displayed original lines of the main grid; -1 when there is none.</summary>
internal readonly record struct GridPosition (int CurrentLine, int FirstDisplayedLine);

/// <summary>What <see cref="VisibleRows"/> needs from the Log Window that owns the grid.</summary>
internal interface IVisibleRowsHost
{
    bool IsFollowTail { get; }

    bool HasRowHeights { get; }

    void MarkPrefetchStale ();

    // The displayed rows changed without a Scroll event of the grid.
    void RowsScrolled ();

    // Cells can only be selected in the window and copied from it.
    void CellSelectionTooLarge ();

    void CopySelection ();
}

/// <summary>
/// The rows of a Log Window's main grid after hiding: publishes a <see cref="LineVisibilityTracker"/>'s map to the grid
/// and keeps the selection and scroll position by original line. UI thread only, except <see cref="Map"/>.
/// </summary>
/// <remarks>
/// A DataGridView visits each of its rows on every layout, so with millions of them each new line froze the window for
/// about a second. Beyond <see cref="WINDOW_SIZE"/> rows the grid therefore holds only a window onto the map's rows, which
/// moves along when the user gets near its edge. "Grid row" means a row of the grid, "row" a row of the map.
/// </remarks>
internal sealed class VisibleRows
{
    private readonly BufferedDataGridView _grid;
    private readonly LineVisibilityTracker _tracker;
    private readonly IVisibleRowsHost _host;

    // Other threads read it once into a local.
    private volatile LineVisibilityMap _map = LineVisibilityMap.Empty;
    private LineVisibilityMap _appliedTrackedMap = LineVisibilityMap.Empty;
    private GridPosition? _pendingPosition;

    private int _windowStart;
    private int _currentRowOutside = -1;
    private int _currentColumn;
    private int _anchorRow = -1;
    private readonly RowRanges _selectedOutside = new();
    private readonly List<(int Row, int Column)> _cellsOutside = [];
    private bool _isChangingSelection;

    public VisibleRows (BufferedDataGridView grid, LineVisibilityTracker tracker, IVisibleRowsHost host)
    {
        _grid = grid;
        _tracker = tracker;
        _host = host;

        grid.CurrentCellChanged += OnCurrentCellChanged;
        grid.SelectionChanged += OnSelectionChanged;
        grid.KeyDown += OnKeyDown;
        grid.Scroll += (_, _) => UpdateFileScrollBar();
        grid.Resize += (_, _) => UpdateFileScrollBar();
        grid.WheelScrolling += (_, _) => ShowRow(FirstDisplayedRow);
        grid.FileScroll += OnFileScroll;
        grid.AnchorChanged += OnAnchorChanged;
        grid.Columns.CollectionChanged += OnColumnsChanged;
        grid.SelectRangeTo = SelectRangeTo;
        grid.KeepSelection = KeepSelection;
    }

    // Most rows the grid holds.
    internal const int WINDOW_SIZE = 100_000;

    /// <summary>The map the grid displays.</summary>
    public LineVisibilityMap Map => _map;

    /// <summary>The per-window "Show hidden lines" override; takes effect on the next <see cref="Publish"/>.</summary>
    public bool ShowHiddenLines { get; set; }

    public bool IsUpToDate => ReferenceEquals(_appliedTrackedMap, _tracker.Map);

    // Row that the first grid row displays.
    public int WindowStart => _windowStart;

    // Rows the grid should have.
    public int GridRowCount => Math.Min(_map.VisibleCount - _windowStart, WINDOW_SIZE);

    /// <summary>Original line of the current row, or -1.</summary>
    public int CurrentLine => _map.RowToLine(CurrentRow);

    // The user sees the end of the file.
    public bool IsLastRowDisplayed => _windowStart + _grid.RowCount >= _map.VisibleCount
        && _grid.FirstDisplayedScrollingRowIndex + _grid.DisplayedRowCount(false) >= _grid.RowCount;

    // The grid scrolls as part of a move of the window, not because of the user.
    public bool IsMovingWindow { get; private set; }

    // The grid's selection is empty after this, so the rows and cells outside must be, too.
    public void SetSelectionMode (DataGridViewSelectionMode mode)
    {
        if (_grid.SelectionMode != mode)
        {
            _grid.SelectionMode = mode;
            ClearSelectionOutside();
        }
    }

    public int SelectedRowCount => _grid.Rows.GetRowCount(DataGridViewElementStates.Selected) + _selectedOutside.Count;

    private bool IsWindowed => _map.VisibleCount > WINDOW_SIZE;

    private bool IsRowSelection => _grid.SelectionMode == DataGridViewSelectionMode.FullRowSelect;

    private int CurrentRow => _currentRowOutside >= 0 ? _currentRowOutside : ToRow(_grid.CurrentCellAddress.Y);

    private int CurrentColumn => _grid.CurrentCellAddress.X >= 0 ? _grid.CurrentCellAddress.X : _currentColumn;

    private int FirstDisplayedRow => ToRow(_grid.FirstDisplayedScrollingRowIndex);

    /// <summary>The content is gone: no rows until the next load publishes.</summary>
    public void Reset ()
    {
        _pendingPosition = null;
        ResetWindow();
        _map = LineVisibilityMap.Empty;
        _appliedTrackedMap = _tracker.Map;
        UpdateFileScrollBar();
    }

    /// <summary>
    /// Switches the grid to the tracker's current map, with selected and first displayed lines moved up by
    /// <paramref name="rolloverOffset"/>; returns whether the displayed map changed.
    /// </summary>
    public bool Publish (int rolloverOffset)
    {
        var tracked = _tracker.Map;
        var newMap = EffectiveMap(tracked);
        _appliedTrackedMap = tracked;

        var changed = !ReferenceEquals(newMap, _map);
        if (changed)
        {
            SetMap(newMap, rolloverOffset);
        }

        if (_pendingPosition is { } position && !_tracker.IsLoadPending)
        {
            _pendingPosition = null;
            SelectAndScrollTo(position);
        }

        return changed;
    }

    /// <summary>Restores a saved or reload position, deferred until the load's first scan has published the rows.</summary>
    public void RestorePosition (GridPosition position)
    {
        if (_tracker.IsLoadPending && !ShowHiddenLines)
        {
            _pendingPosition = position;
            return;
        }

        SelectAndScrollTo(position);
    }

    // Original line of a grid row, or -1.
    public int GridRowToLine (int gridRow)
    {
        return _map.RowToLine(ToRow(gridRow));
    }

    // Moves the window if necessary and returns the grid row of an original line, or of the nearest visible one when it is
    // hidden; -1 when there are no rows.
    public int ShowLine (int line)
    {
        var row = NearestRow(line);
        if (row < 0)
        {
            return -1;
        }

        ShowRow(row);
        return row - _windowStart;
    }

    public void ScrollToEnd ()
    {
        ScrollToRow(_map.VisibleCount - 1);
    }

    // The selected original lines in ascending order, including those outside the window.
    public List<int> GetSelectedLines ()
    {
        RowRanges selected = new();
        foreach (var (first, last) in _selectedOutside.Ranges)
        {
            selected.Add(first, last);
        }

        AddSelectedGridRows(selected);
        return [.. selected.Rows.Select(_map.RowToLine).Where(line => line >= 0)];
    }

    // Adds the visible ones of a range of original lines to the selection.
    public void SelectLines (int firstLine, int lastLine)
    {
        lastLine = Math.Min(lastLine, _map.LineCount - 1);
        while (lastLine >= firstLine && _map.IsHidden(lastLine))
        {
            lastLine--;
        }

        if (lastLine >= firstLine)
        {
            ChangeSelection(() => AddToSelection(_map.NearestRow(firstLine), _map.LineToRow(lastLine)));
        }
    }

    // The selected cells in the format of the clipboard, null without any. Only the grid can create it, so the window moves to
    // them for that moment. Returns false when they are too far apart.
    public bool TryGetClipboardContent (out DataObject? content)
    {
        content = null;
        var (start, firstDisplayed) = (_windowStart, FirstDisplayedRow);
        if (_cellsOutside.Count > 0)
        {
            var rows = _cellsOutside.Select(cell => cell.Row).Concat(_grid.SelectedCells.Cast<DataGridViewCell>().Select(cell => ToRow(cell.RowIndex)));
            var (first, last) = (rows.Min(), rows.Max());
            if (last - first >= WINDOW_SIZE / 2)
            {
                return false;
            }

            _ = MoveWindow(WindowStartAround(first + ((last - first) / 2)));
        }

        content = _grid.GetClipboardContent();
        _ = MoveWindow(start);
        if (FirstDisplayedRow != firstDisplayed)
        {
            _grid.FirstDisplayedScrollingRowIndex = firstDisplayed - _windowStart;
        }

        return true;
    }

    /// <summary>
    /// No rows while the load's first scan runs, the tracked map itself, or, with the override on, an identity map
    /// that keeps growing in place so tail appends stay appends.
    /// </summary>
    private LineVisibilityMap EffectiveMap (LineVisibilityMap tracked)
    {
        var current = _map;
        if (!ShowHiddenLines)
        {
            if (!_tracker.IsLoadPending)
            {
                return tracked;
            }

            return current.LineCount == 0 ? current : LineVisibilityMap.Empty;
        }

        return current.HiddenCount == 0 && current.LineCount <= tracked.LineCount && tracked.IsAppendOf(_appliedTrackedMap)
            ? current.Append(tracked.LineCount, [])
            : LineVisibilityMap.Identity(tracked.LineCount);
    }

    /// <summary>An append only grows the row count; any other change rebuilds the rows and keeps the position.</summary>
    private void SetMap (LineVisibilityMap newMap, int rolloverOffset)
    {
        if (newMap.IsAppendOf(_map) && rolloverOffset == 0)
        {
            _map = newMap;
            KeepSelection(() => _grid.RowCount = GridRowCount);
            UpdateFileScrollBar();
            return;
        }

        var position = Shifted(new GridPosition(CurrentLine, GridRowToLine(_grid.FirstDisplayedScrollingRowIndex)), rolloverOffset);

        _grid.RowCount = 0;
        _host.MarkPrefetchStale();
        ResetWindow();
        _map = newMap;
        _windowStart = WindowStartAround(NearestRow(position.FirstDisplayedLine));
        _grid.RowCount = GridRowCount;
        UpdateFileScrollBar();
        if (_grid.RowCount == 0)
        {
            return;
        }

        if (_host.HasRowHeights)
        {
            _grid.UpdateRowHeightInfo(0, true);
        }

        // While following, the callers scroll to the end. Not to the old position first: leaving the end stops following.
        if (!_host.IsFollowTail)
        {
            SelectAndScrollTo(position);
        }
        else if (_windowStart > 0)
        {
            // The grid makes its first row current; that is only the first line without a window.
            _anchorRow = 0;
            SelectRange(0, 0, 0, CurrentColumn);
        }
    }

    /// <summary>Selects and scrolls to a position; a hidden line resolves to the nearest visible row.</summary>
    private void SelectAndScrollTo (GridPosition position)
    {
        var first = NearestRow(position.FirstDisplayedLine);
        _ = KeepWindowAround(first);

        var row = NearestRow(position.CurrentLine);
        if (row >= 0 && IsInWindow(row))
        {
            _grid.CurrentCell = _grid.Rows[row - _windowStart].Cells[0];
            _grid.Rows[row - _windowStart].Selected = true;
        }
        else if (row >= 0)
        {
            _anchorRow = row;
            SelectRange(row, row, row, CurrentColumn);
        }

        ScrollToRow(first);
    }

    private void ScrollToRow (int row)
    {
        if (row < 0)
        {
            return;
        }

        var hasMoved = KeepWindowAround(row);
        _grid.FirstDisplayedScrollingRowIndex = row - _windowStart;
        if (hasMoved)
        {
            _host.RowsScrolled();
        }
    }

    private void ShowRow (int row)
    {
        if (KeepWindowAround(row))
        {
            _host.RowsScrolled();
        }
    }

    private int NearestRow (int line)
    {
        return line >= 0 ? _map.NearestRow(line) : -1;
    }

    private static GridPosition Shifted (GridPosition position, int offset)
    {
        return new GridPosition(
            position.CurrentLine < 0 ? -1 : Math.Max(0, position.CurrentLine - offset),
            position.FirstDisplayedLine < 0 ? -1 : Math.Max(0, position.FirstDisplayedLine - offset));
    }

    #region Window

    private int ToRow (int gridRow)
    {
        return gridRow < 0 ? -1 : gridRow + _windowStart;
    }

    private bool IsInWindow (int row)
    {
        return row >= _windowStart && row < _windowStart + _grid.RowCount;
    }

    private void ResetWindow ()
    {
        _windowStart = 0;
        _currentRowOutside = -1;
        _anchorRow = -1;
        _currentColumn = 0;
        ClearSelectionOutside();
    }

    // Half a window before the row; at the end of the file half a window stays free for new lines.
    private int WindowStartAround (int row)
    {
        return IsWindowed && row >= 0 ? Math.Clamp(row - (WINDOW_SIZE / 2), 0, _map.VisibleCount - (WINDOW_SIZE / 2)) : 0;
    }

    // Moves the window when the row is outside or so near its edge that the user's next step could leave it. Returns whether
    // other rows are displayed now.
    private bool KeepWindowAround (int row)
    {
        const int margin = WINDOW_SIZE / 10;
        var windowEnd = _windowStart + _grid.RowCount;
        return IsWindowed && row >= 0
            && ((_windowStart > 0 && row < _windowStart + margin) || (windowEnd < _map.VisibleCount && row >= windowEnd - margin))
            && MoveWindow(WindowStartAround(row));
    }

    private bool MoveWindow (int start)
    {
        if (start == _windowStart)
        {
            return false;
        }

        if (_grid.IsCurrentCellInEditMode)
        {
            // While the grid row still stands for the edited line.
            _ = _grid.EndEdit();
        }

        var firstDisplayed = FirstDisplayedRow;
        IsMovingWindow = true;
        try
        {
            ChangeSelection(() =>
            {
                var current = CurrentRow;
                TakeSelectionOut();
                _windowStart = start;
                _host.MarkPrefetchStale();
                if (_grid.RowCount != GridRowCount)
                {
                    _grid.RowCount = 0;
                    _grid.RowCount = GridRowCount;
                }
                else if (_host.HasRowHeights)
                {
                    _grid.UpdateRowHeightInfo(0, true);
                }

                SelectNothing();
                SetCurrentRow(current);
            });

            if (IsInWindow(firstDisplayed))
            {
                _grid.FirstDisplayedScrollingRowIndex = firstDisplayed - _windowStart;
            }
        }
        finally
        {
            IsMovingWindow = false;
        }

        _grid.Invalidate();
        UpdateFileScrollBar();
        return !IsInWindow(firstDisplayed);
    }

    private void SetCurrentRow (int row)
    {
        var isInWindow = IsInWindow(row);
        _grid.SetCurrentRow(isInWindow ? row - _windowStart : -1, _currentColumn);
        _currentRowOutside = isInWindow ? -1 : row;
    }

    private void UpdateFileScrollBar ()
    {
        _grid.ShowFileScrollBar(IsWindowed ? _map.VisibleCount : 0, FirstDisplayedRow);
    }

    private void OnFileScroll (object? sender, ScrollEventArgs e)
    {
        ScrollToRow(Math.Min(e.NewValue, _map.VisibleCount - 1));
        _host.RowsScrolled();
    }

    #endregion

    #region Selection

    // Runs a change without events for its steps, then hands the selected rows inside the window to the grid.
    private void ChangeSelection (Action change)
    {
        var current = CurrentRow;
        _currentColumn = CurrentColumn;
        _isChangingSelection = true;
        try
        {
            _grid.ChangeSelection(() =>
            {
                change();
                foreach (var (first, last) in _selectedOutside.Take(_windowStart, _windowStart + _grid.RowCount - 1).Ranges)
                {
                    _grid.SelectRows(first - _windowStart, last - _windowStart);
                }

                foreach (var (row, column) in _cellsOutside.Where(cell => IsInWindow(cell.Row)))
                {
                    _grid[column, row - _windowStart].Selected = true;
                }

                _ = _cellsOutside.RemoveAll(cell => IsInWindow(cell.Row));

                return CurrentRow != current;
            });
        }
        finally
        {
            _isChangingSelection = false;
        }
    }

    // Without a current row the grid picks one by itself when it gets the focus or new rows. While the current row is outside
    // the window, that would replace the user's selection.
    private void KeepSelection (Action change)
    {
        if (_currentRowOutside < 0)
        {
            change();
            return;
        }

        ChangeSelection(() =>
        {
            var current = CurrentRow;
            TakeSelectionOut();
            change();
            SelectNothing();
            SetCurrentRow(current);
        });
    }

    // Remembers what is selected in the grid, by row, until ChangeSelection hands it back.
    private void TakeSelectionOut ()
    {
        if (IsRowSelection)
        {
            AddSelectedGridRows(_selectedOutside);
        }
        else
        {
            _cellsOutside.AddRange(_grid.SelectedCells.Cast<DataGridViewCell>().Select(cell => (ToRow(cell.RowIndex), cell.ColumnIndex)));
        }
    }

    private void ClearSelectionOutside ()
    {
        _selectedOutside.Clear();
        _cellsOutside.Clear();
    }

    private void SelectNothing ()
    {
        _grid.SetCurrentRow(-1, 0);
        _grid.ClearSelection();
    }

    private void AddSelectedGridRows (RowRanges ranges)
    {
        var (first, last) = (-1, -1);
        for (var gridRow = _grid.Rows.GetFirstRow(DataGridViewElementStates.Selected); gridRow >= 0;
            gridRow = _grid.Rows.GetNextRow(gridRow, DataGridViewElementStates.Selected))
        {
            if (first >= 0 && gridRow > last + 1)
            {
                ranges.Add(first + _windowStart, last + _windowStart);
                first = -1;
            }

            (first, last) = (first < 0 ? gridRow : first, gridRow);
        }

        if (first >= 0)
        {
            ranges.Add(first + _windowStart, last + _windowStart);
        }
    }

    // In cell mode the grid can not take back selected rows; there, a single row stands for its cell in the current column.
    private void AddToSelection (int first, int last)
    {
        if (IsRowSelection)
        {
            _selectedOutside.Add(first, last);
        }
        else if (first == last)
        {
            _cellsOutside.Add((first, _currentColumn));
        }
    }

    private void SelectRange (int first, int last, int currentRow, int currentColumn)
    {
        ChangeSelection(() =>
        {
            _grid.ClearSelection();
            ClearSelectionOutside();
            _currentColumn = currentColumn;
            AddToSelection(Math.Min(first, last), Math.Max(first, last));
            SetCurrentRow(currentRow);
        });
    }

    // Shift with a key or a click. The grid can only do this for rows it holds.
    private void ExtendSelectionTo (int row, int column)
    {
        var hasMoved = KeepWindowAround(row);
        SelectRange(_anchorRow >= 0 ? _anchorRow : CurrentRow >= 0 ? CurrentRow : row, row, row, column);

        var firstDisplayed = FirstDisplayedRow;
        var page = Math.Max(1, _grid.DisplayedRowCount(false));
        if (row < firstDisplayed || row >= firstDisplayed + page)
        {
            _grid.FirstDisplayedScrollingRowIndex = Math.Max(0, (row < firstDisplayed ? row : row - page + 1) - _windowStart);
        }

        if (hasMoved)
        {
            _host.RowsScrolled();
        }
    }

    private bool SelectRangeTo (int gridRow, int column)
    {
        if (!IsWindowed || (!IsRowSelection && _currentRowOutside < 0))
        {
            return false;
        }

        if (IsRowSelection)
        {
            ExtendSelectionTo(ToRow(gridRow), column);
        }
        else
        {
            _host.CellSelectionTooLarge();
        }

        return true;
    }

    private void OnAnchorChanged (object? sender, DataGridViewCellEventArgs e)
    {
        if (!_isChangingSelection)
        {
            _anchorRow = ToRow(e.RowIndex);
        }
    }

    private void OnColumnsChanged (object? sender, CollectionChangeEventArgs e)
    {
        _currentColumn = 0;
        _cellsOutside.Clear();
    }

    private void OnCurrentCellChanged (object? sender, EventArgs e)
    {
        if (_isChangingSelection || _grid.CurrentCellAddress.Y < 0)
        {
            return;
        }

        _currentRowOutside = -1;
    }

    // Only a Ctrl+click adds to the rows selected before; everything else replaces them.
    private void OnSelectionChanged (object? sender, EventArgs e)
    {
        if (_isChangingSelection)
        {
            return;
        }

        if ((Control.ModifierKeys & Keys.Control) == 0 || Control.MouseButtons == MouseButtons.None)
        {
            ClearSelectionOutside();
        }
    }

    // Runs before the grid handles the key, which can only move within its own rows and needs a current row there.
    private void OnKeyDown (object? sender, KeyEventArgs e)
    {
        if (!IsWindowed || e.Handled)
        {
            return;
        }

        if (e is { KeyCode: Keys.A, Modifiers: Keys.Control })
        {
            if (IsRowSelection)
            {
                SelectRange(0, _map.VisibleCount - 1, CurrentRow, CurrentColumn);
            }
            else
            {
                _host.CellSelectionTooLarge();
            }

            e.Handled = true;
            return;
        }

        if (e.KeyData is (Keys.Control | Keys.Insert) or (Keys.Control | Keys.Shift | Keys.C))
        {
            // The grid would copy only what it holds.
            _host.CopySelection();
            e.Handled = true;
            return;
        }

        var target = TargetRow(e);
        if (target >= 0 && e.Shift && IsRowSelection)
        {
            ExtendSelectionTo(target, CurrentColumn);
            e.Handled = true;
            return;
        }

        if (_currentRowOutside >= 0 && (target >= 0 || IsColumnKey(e)))
        {
            ScrollToRow(CurrentRow);
        }

        if (target >= 0 && e.Shift)
        {
            // Another window would end the cell selection that is being extended.
            if (!IsInWindow(target))
            {
                _host.CellSelectionTooLarge();
                e.Handled = true;
            }
        }
        else if (target >= 0)
        {
            ShowRow(e.Control ? target : CurrentRow);
        }
    }

    // Ctrl+Tab changes the file.
    private static bool IsColumnKey (KeyEventArgs e)
    {
        return e.KeyCode is Keys.Left or Keys.Right or Keys.Home or Keys.End || (e.KeyCode == Keys.Tab && !e.Control);
    }

    // Row that a key leads to, or -1 when it stays in the current one.
    private int TargetRow (KeyEventArgs e)
    {
        var lastRow = _map.VisibleCount - 1;
        var page = Math.Max(1, _grid.DisplayedRowCount(false));
        return e.KeyCode switch
        {
            Keys.Home or Keys.Up when e.Control => 0,
            Keys.End or Keys.Down when e.Control => lastRow,
            Keys.Up => Math.Max(0, CurrentRow - 1),
            Keys.Down => Math.Min(lastRow, CurrentRow + 1),
            Keys.PageUp => Math.Max(0, CurrentRow - page),
            Keys.PageDown => Math.Min(lastRow, CurrentRow + page),
            _ => -1
        };
    }

    #endregion
}