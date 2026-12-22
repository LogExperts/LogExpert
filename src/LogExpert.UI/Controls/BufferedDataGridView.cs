using System.ComponentModel;
using System.Drawing.Drawing2D;
using System.Runtime.Versioning;

using LogExpert.Core.Entities;
using LogExpert.Core.Config;
using LogExpert.Core.EventArguments;
using LogExpert.UI.Entities;

using NLog;

namespace LogExpert.UI.Controls;

[SupportedOSPlatform("windows")]
internal partial class BufferedDataGridView : DataGridView
{
    #region Fields

    private static readonly Logger _logger = LogManager.GetCurrentClassLogger();

    private static Color BubbleColor =>
        Application.IsDarkModeEnabled
            ? Color.FromArgb(160, 80, 80, 0) // muted yellow on dark
            : Color.FromArgb(160, 250, 250, 0); // bright yellow on light

    private static Color TextColor =>
        Application.IsDarkModeEnabled
            ? Color.FromArgb(200, 180, 200, 255) // light blue on dark
            : Color.FromArgb(200, 0, 0, 90); // dark blue on light

    private readonly Font _font = new("Segoe UI", 9.75f);
    private Pen? _pen;
    private Brush? _brush;
    private Brush? _textBrush;
    private Color _currentBubbleColor;
    private Color _currentTextColor;

    private readonly StringFormat _format = new()
    {
        LineAlignment = StringAlignment.Center,
        Alignment = StringAlignment.Near
    };

    private readonly Lock _overlayLock = new();
    private readonly List<BookmarkOverlay> _overlayStaging = [];
    private BookmarkOverlay[] _overlaySnapshot = [];

    private BookmarkOverlay? _draggedOverlay;
    private Point _dragStartPoint;
    private bool _isDrag;
    private Size _oldOverlayOffset;

    private VScrollBar? _fileScrollBar;
    private bool _isFileScrolling;
    private bool _isChangingSelection;

    #endregion

    #region cTor

    public BufferedDataGridView ()
    {
        InitializeComponent();
        DoubleBuffered = true;
        VirtualMode = true;
    }

    #endregion

    #region Events

    public event EventHandler<OverlayEventArgs> OverlayDoubleClicked;

    // Raised before the mouse wheel scrolls.
    internal event EventHandler? WheelScrolling;

    // Raised when the user moves the scroll bar of the whole file; the new value is a row of the file.
    internal event ScrollEventHandler? FileScroll;

    // Raised when the cell changes from which Shift selects, also when it is the current one already.
    internal event DataGridViewCellEventHandler? AnchorChanged;

    #endregion

    #region Properties

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Visible)]
    public ContextMenuStrip EditModeMenuStrip { get; set; }

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Visible)]
    public bool PaintWithOverlays { get; set; }

    // Selects from the anchor to a Shift+clicked cell (row, column); returns false when the grid can do it itself.
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    internal Func<int, int, bool>? SelectRangeTo { get; set; }

    // Runs a step during which the grid may pick a current row by itself.
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    internal Action<Action> KeepSelection { get; set; } = change => change();

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public SelectionHighlightSettings SelectionHighlight { get; set; } = new();

    #endregion

    #region Public methods

    public void AddOverlay (BookmarkOverlay overlay)
    {
        lock (_overlayLock)
        {
            _overlayStaging.Add(overlay);
        }
    }

    internal VScrollBar? FileScrollBar => _fileScrollBar;

    // As of the current paint.
    internal bool IsDarkMode { get; private set; }

    internal bool IsFocused { get; private set; }

    // Identifies the current paint, for values that are cached during one.
    internal int PaintCount { get; private set; }

    // The grid holds only some rows of a large file: covers its vertical scroll bar with one for all of them. 0 rows removes it.
    internal void ShowFileScrollBar (int rowCount, int firstDisplayedRow)
    {
        if (rowCount == 0)
        {
            _fileScrollBar?.Hide();
            return;
        }

        if (_fileScrollBar == null)
        {
            _fileScrollBar = new VScrollBar { TabStop = false };
            _fileScrollBar.Scroll += OnFileScrollBarScroll;
            Controls.Add(_fileScrollBar);
            VerticalScrollBar.VisibleChanged += (_, _) => PlaceFileScrollBar();
            VerticalScrollBar.SizeChanged += (_, _) => PlaceFileScrollBar();
            VerticalScrollBar.LocationChanged += (_, _) => PlaceFileScrollBar();
        }

        if (!_isFileScrolling)
        {
            _fileScrollBar.Maximum = rowCount - 1;
            _fileScrollBar.LargeChange = Math.Max(1, DisplayedRowCount(false));
            _fileScrollBar.Value = Math.Clamp(firstDisplayedRow, 0, rowCount - 1);
        }

        _fileScrollBar.Show();
        PlaceFileScrollBar();
    }

    // Makes a row current without selecting it or scrolling to it; -1 leaves the grid without a current row.
    internal void SetCurrentRow (int row, int column)
    {
        if (row >= 0 && (column >= Columns.Count || !Columns[column].Visible))
        {
            column = Columns.GetFirstColumn(DataGridViewElementStates.Visible)?.Index ?? -1;
        }

        if (row < 0 || column < 0)
        {
            (row, column) = (-1, -1);
        }

        _ = SetCurrentCellAddressCore(column, row, setAnchorCellAddress: true, validateCurrentCell: false, throughMouseClick: false);
    }

    // Unlike Rows[i].Selected this creates no row objects.
    internal void SelectRows (int first, int last)
    {
        for (var row = first; row <= last; row++)
        {
            SetSelectedRowCore(row, true);
        }
    }

    // Raises SelectionChanged once for all steps of a change, and CurrentCellChanged if the change returns true.
    internal void ChangeSelection (Func<bool> change)
    {
        bool isCurrentRowChanged;
        _isChangingSelection = true;
        try
        {
            isCurrentRowChanged = change();
        }
        finally
        {
            _isChangingSelection = false;
        }

        OnSelectionChanged(EventArgs.Empty);
        if (isCurrentRowChanged)
        {
            OnCurrentCellChanged(EventArgs.Empty);
        }
    }

    /// <summary>
    /// Atomically captures all staged overlays and clears the staging list. Call this once per paint cycle before
    /// drawing.
    /// </summary>
    private BookmarkOverlay[] SwapOverlaySnapshot ()
    {
        lock (_overlayLock)
        {
            _overlaySnapshot = [.. _overlayStaging];
            _overlayStaging.Clear();

            return _overlaySnapshot;
        }
    }

    /// <summary>
    /// Ensures GDI+ drawing resources match the current color mode.
    /// Called at the start of each paint cycle.
    /// </summary>
    private void EnsureDrawingResources ()
    {
        var bubbleColor = BubbleColor;
        var textColor = TextColor;

        if (bubbleColor == _currentBubbleColor
            && textColor == _currentTextColor
            && _pen is not null)
        {
            return;
        }

        _pen?.Dispose();
        _brush?.Dispose();
        _textBrush?.Dispose();

        _currentBubbleColor = bubbleColor;
        _currentTextColor = textColor;

        _pen = new Pen(_currentBubbleColor, 3.0f);
        _brush = new SolidBrush(_currentBubbleColor);
        _textBrush = new SolidBrush(_currentTextColor);
    }

    #endregion

    #region Overrides

    protected override void OnSelectionChanged (EventArgs e)
    {
        if (_isChangingSelection)
        {
            return;
        }

        base.OnSelectionChanged(e);
        if (SelectionHighlight?.Outline == true)
        {
            // A changed cell can also remove an edge on a still-selected neighbor.
            Invalidate();
        }
    }

    protected override void OnCurrentCellChanged (EventArgs e)
    {
        if (!_isChangingSelection)
        {
            base.OnCurrentCellChanged(e);
        }
    }

    protected override bool SetCurrentCellAddressCore (int columnIndex, int rowIndex, bool setAnchorCellAddress, bool validateCurrentCell, bool throughMouseClick)
    {
        var isSet = base.SetCurrentCellAddressCore(columnIndex, rowIndex, setAnchorCellAddress, validateCurrentCell, throughMouseClick);
        if (isSet && setAnchorCellAddress && rowIndex >= 0)
        {
            AnchorChanged?.Invoke(this, new DataGridViewCellEventArgs(columnIndex, rowIndex));
        }

        return isSet;
    }

    protected override void OnEnter (EventArgs e)
    {
        KeepSelection(() => base.OnEnter(e));
    }

    protected override void OnHandleCreated (EventArgs e)
    {
        KeepSelection(() => base.OnHandleCreated(e));
    }

    // The cells are painted afterwards, so the whole area can be filled at once.
    protected override void PaintBackground (Graphics graphics, Rectangle clipBounds, Rectangle gridBounds)
    {
        var bounds = Rectangle.Intersect(clipBounds, gridBounds);
        if (!bounds.IsEmpty)
        {
            using var painter = new CellPainter(graphics, bounds);
            painter.Fill(bounds, BackgroundColor);
        }
    }

    protected override void OnMouseWheel (MouseEventArgs e)
    {
        WheelScrolling?.Invoke(this, EventArgs.Empty);
        base.OnMouseWheel(e);
    }

    protected override void OnGotFocus (EventArgs e)
    {
        base.OnGotFocus(e);
        Invalidate();
    }

    protected override void OnScroll (ScrollEventArgs e)
    {
        base.OnScroll(e);
        if (SelectionHighlight?.Outline == true)
        {
            Invalidate();
        }
    }

    protected override void OnLostFocus (EventArgs e)
    {
        base.OnLostFocus(e);
        Invalidate();
    }

    protected override void Dispose (bool disposing)
    {
        if (disposing)
        {
            components?.Dispose();
            _brush?.Dispose();
            _pen?.Dispose();
            _textBrush?.Dispose();
            _font?.Dispose();
            _format?.Dispose();
        }

        base.Dispose(disposing);
    }

    protected override void OnPaint (PaintEventArgs e)
    {
        // These ask Windows each time: too slow for every cell.
        IsDarkMode = Application.IsDarkModeEnabled;
        IsFocused = Focused;
        PaintCount++;

        try
        {
            if (PaintWithOverlays)
            {
                PaintOverlays(e);
            }
            else
            {
                base.OnPaint(e);
            }

            SelectionPainter.PaintOutline(this, e, SelectionHighlight);
        }
        catch (Exception ex)
        {
            _logger.Error($"Overlay painting failed, falling back to base paint. {ex}");

            try
            {
                base.OnPaint(e);
            }
            catch (InvalidOperationException innerEx)
            {
                _logger.Error($"Base paint also failed. {innerEx}");
            }
        }
    }

    private void PaintOverlays (PaintEventArgs e)
    {
        EnsureDrawingResources();

        // Let the base DataGridView paint into its own double buffer first.
        base.OnPaint(e);

        // Atomically capture and clear staged overlays. No lock held after this.
        var overlays = SwapOverlaySnapshot();

        if (overlays.Length == 0)
        {
            return;
        }

        // Save the original clip and set up overlay clipping area.
        var originalClip = e.Graphics.Clip;

        e.Graphics.SetClip(DisplayRectangle, CombineMode.Replace);

        // Exclude column headers from overlay drawing area.
        Rectangle rectTableHeader = new(
            DisplayRectangle.X,
            DisplayRectangle.Y,
            DisplayRectangle.Width,
            ColumnHeadersHeight);

        e.Graphics.SetClip(rectTableHeader, CombineMode.Exclude);

        foreach (var overlay in overlays)
        {
            var textSize = e.Graphics.MeasureString(overlay.Bookmark.Text, _font, 300);

            Rectangle rectBubble = new(
                overlay.Position,
                new Size((int)textSize.Width,
                (int)textSize.Height));

            rectBubble.Offset(60, -(rectBubble.Height + 40));
            rectBubble.Inflate(3, 3);
            rectBubble.Location += overlay.Bookmark.OverlayOffset;
            overlay.BubbleRect = rectBubble;

            // Temporarily extend clip to include the bubble area.
            e.Graphics.SetClip(rectBubble, CombineMode.Union);
            e.Graphics.SetClip(rectTableHeader, CombineMode.Exclude);

            RectangleF textRect = new(
                rectBubble.X,
                rectBubble.Y,
                rectBubble.Width,
                rectBubble.Height);

            e.Graphics.FillRectangle(_brush, rectBubble);
            e.Graphics.DrawLine(
                _pen,
                overlay.Position,
                new Point(rectBubble.X, rectBubble.Y + rectBubble.Height));
            e.Graphics.DrawString(overlay.Bookmark.Text, _font, _textBrush, textRect, _format);

            if (_logger.IsDebugEnabled)
            {
                _logger.Debug($"### PaintOverlays: {e.Graphics.ClipBounds.Left}, {e.Graphics.ClipBounds.Top}, {e.Graphics.ClipBounds.Width}, {e.Graphics.ClipBounds.Height}");
            }
        }

        // Restore original clip region.
        e.Graphics.Clip = originalClip;
    }

    protected override void OnEditingControlShowing (DataGridViewEditingControlShowingEventArgs e)
    {
        base.OnEditingControlShowing(e);
        e.Control.KeyDown -= OnControlKeyDown;
        e.Control.KeyDown += OnControlKeyDown;
        var editControl = (DataGridViewTextBoxEditingControl)e.Control;
        e.Control.PreviewKeyDown -= OnControlPreviewKeyDown;
        e.Control.PreviewKeyDown += OnControlPreviewKeyDown;

        editControl.ContextMenuStrip = EditModeMenuStrip;
    }

    protected override void OnMouseDown (MouseEventArgs e)
    {
        var overlay = GetOverlayForPosition(e.Location);
        if (overlay != null)
        {
            if (e.Button == MouseButtons.Right)
            {
                if (_isDrag)
                {
                    _isDrag = false;
                    overlay.Bookmark.OverlayOffset = _oldOverlayOffset;
                    Refresh();
                }
            }
            else
            {
                _dragStartPoint = e.Location;
                _isDrag = true;
                _draggedOverlay = overlay;
                _oldOverlayOffset = overlay.Bookmark.OverlayOffset;
            }
        }
        else
        {
            _isDrag = false;
            var hit = HitTest(e.X, e.Y);
            if (e.Button == MouseButtons.Left && (ModifierKeys & ~Keys.Control) == Keys.Shift && hit.Type == DataGridViewHitTestType.Cell
                && SelectRangeTo?.Invoke(hit.RowIndex, hit.ColumnIndex) == true)
            {
                _ = Focus();
            }
            else if (hit.RowIndex >= 0)
            {
                base.OnMouseDown(e);
            }
            else
            {
                KeepSelection(() => base.OnMouseDown(e));
            }
        }
    }

    protected override void OnMouseUp (MouseEventArgs e)
    {
        if (_isDrag)
        {
            _isDrag = false;
            Refresh();
        }
        else
        {
            base.OnMouseUp(e);
        }
    }

    protected override void OnMouseMove (MouseEventArgs e)
    {
        if (_isDrag && _draggedOverlay is not null)
        {
            Cursor = Cursors.Hand;
            Size offset = new(e.X - _dragStartPoint.X, e.Y - _dragStartPoint.Y);
            _draggedOverlay.Bookmark.OverlayOffset = _oldOverlayOffset + offset;
            Refresh();
        }
        else
        {
            var overlay = GetOverlayForPosition(e.Location);
            Cursor = overlay != null ? Cursors.Hand : Cursors.Default;
            base.OnMouseMove(e);
        }
    }

    protected override void OnMouseDoubleClick (MouseEventArgs e)
    {
        var overlay = GetOverlayForPosition(e.Location);
        if (overlay != null)
        {
            if (e.Button == MouseButtons.Left)
            {
                OnOverlayDoubleClicked(new OverlayEventArgs(overlay));
            }
        }
        else
        {
            base.OnMouseDoubleClick(e);
        }
    }

    protected override void OnMouseLeave (EventArgs e)
    {
        if (!_isDrag)
        {
            Cursor = Cursors.Default;
        }

        base.OnMouseLeave(e);
    }

    #endregion

    #region Private Methods

    private void PlaceFileScrollBar ()
    {
        if (_fileScrollBar is { } scrollBar && VerticalScrollBar.Visible)
        {
            scrollBar.Bounds = VerticalScrollBar.Bounds;
            scrollBar.BringToFront();
        }
    }

    private void OnFileScrollBarScroll (object? sender, ScrollEventArgs e)
    {
        _isFileScrolling = e.Type != ScrollEventType.EndScroll;
        FileScroll?.Invoke(this, e);
    }

    private BookmarkOverlay GetOverlayForPosition (Point pos)
    {
        var overlays = _overlaySnapshot;

        foreach (var overlay in overlays)
        {
            if (overlay.BubbleRect.Contains(pos))
            {
                return overlay;
            }
        }

        return null;
    }

    #endregion

    #region Events handler

    private void OnControlPreviewKeyDown (object sender, PreviewKeyDownEventArgs e)
    {
        if ((e.KeyCode == Keys.C || e.KeyCode == Keys.Insert) && e.Control)
        {
            if (EditingControl != null)
            {
                e.IsInputKey = true;
            }
        }
    }

    private void OnControlKeyDown (object sender, KeyEventArgs e)
    {
        if (e.KeyCode is Keys.Up or Keys.Down)
        {
            if (EditingControl != null)
            {
                if (EditingControl is LogCellEditingControl editControl)
                {
                    _ = editControl.EditingControlDataGridView.EndEdit();
                    var line = editControl.EditingControlDataGridView.CurrentCellAddress.Y;
                    if (e.KeyCode == Keys.Up)
                    {
                        if (line > 0)
                        {
                            line--;
                        }
                    }

                    if (e.KeyCode == Keys.Down)
                    {
                        if (line < editControl.EditingControlDataGridView.RowCount - 1)
                        {
                            line++;
                        }
                    }

                    var col = editControl.EditingControlDataGridView.CurrentCellAddress.X;
                    var scrollIndex = editControl.EditingControlDataGridView.HorizontalScrollingOffset;
                    var selStart = editControl.SelectionStart;
                    editControl.EditingControlDataGridView.CurrentCell = editControl.EditingControlDataGridView.Rows[line].Cells[col];
                    _ = editControl.EditingControlDataGridView.BeginEdit(false);
                    editControl.SelectionStart = selStart;
                    editControl.ScrollToCaret();
                    editControl.EditingControlDataGridView.HorizontalScrollingOffset = scrollIndex;
                    e.Handled = true;
                }
                //else
                //{
                //    _logger.Warn($"Edit control was null, to be checked");
                //}
            }
        }
    }

    protected virtual void OnOverlayDoubleClicked (OverlayEventArgs e)
    {
        OverlayDoubleClicked?.Invoke(this, e);
    }

    #endregion
}