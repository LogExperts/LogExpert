using System.Runtime.Versioning;

namespace LogExpert.UI.Controls.LogWindow;

internal sealed record FilterRowLayoutControls (
    SplitContainer FilterSplitContainer,
    Panel FilterInputPanel,
    ComboBox FilterComboBox,
    Button SearchButton,
    Button AdvancedButton,
    CheckBox CaseSensitiveCheckBox,
    CheckBox RegexCheckBox,
    CheckBox TailCheckBox,
    CheckBox SyncCheckBox,
    Label TextFilterLabel,
    Label FilterCountLabel);

internal sealed record AdvancedFilterLayoutControls (
    SplitContainer SplitContainer,
    Panel ProFilterPanel,
    Panel BackPanel,
    Panel ProFilterLabel,
    ComboBox RangeInput,
    Button FilterToTabButton,
    Button ColumnButton,
    CheckBox RangeCheckBox,
    CheckBox InvertCheckBox,
    CheckBox ColumnRestrictCheckBox,
    Label BackSpreadLabel,
    Label ForeSpreadLabel,
    Label FuzzyLabel,
    Label ColumnNamesLabel,
    Control BackSpreadKnob,
    Control ForeSpreadKnob,
    Control FuzzyKnob);

// Positions filter controls after WinForms scaling and splitter changes.
[SupportedOSPlatform("windows")]
internal sealed class FilterPanelLayout (
    Control owner,
    Func<int, int> scale,
    Action autoResizeFilterBox,
    FilterRowLayoutControls filterRow,
    AdvancedFilterLayoutControls advancedFilter)
{
    private const int FILTER_ADVANCED_PANEL_BOTTOM_MARGIN = 1;
    private const int FILTER_INPUT_PANEL_BOTTOM_MARGIN = 1;
    private const int FILTER_CONTROL_GAP = 6;
    private const int MINIMUM_FILTER_TEXT_BOX_WIDTH = 100;
    private const int FILTER_RANGE_INPUT_WIDTH = 207;
    private const int MINIMUM_FILTER_INPUT_WIDTH = 60;
    private bool _isFilterLayoutInProgress;
    private readonly (Control Label, Control Knob)[] _spreadGroups =
        [(advancedFilter.BackSpreadLabel, advancedFilter.BackSpreadKnob),
         (advancedFilter.ForeSpreadLabel, advancedFilter.ForeSpreadKnob),
         (advancedFilter.FuzzyLabel, advancedFilter.FuzzyKnob)];

    public int GetDesiredSplitterDistance (int desired, bool showAdvanced)
    {
        if (!showAdvanced)
        {
            return desired;
        }

        var advancedColumn = GetFilterControlLeft(advancedFilter.ProFilterPanel) + GetAdvancedOptionsLeft();
        return Math.Max(desired, advancedColumn - GetFilterControlLeft(filterRow.FilterSplitContainer)
            - filterRow.FilterSplitContainer.SplitterWidth - filterRow.RegexCheckBox.Left);
    }

    public void SetAdvancedFilterSplitterDistance ()
    {
        var contentBottom = FilterPanelMetrics.ContentBottom(advancedFilter.ProFilterPanel.Controls.Cast<Control>());
        var desired = advancedFilter.ProFilterPanel.Top + contentBottom + FILTER_ADVANCED_PANEL_BOTTOM_MARGIN;
        if (FilterPanelMetrics.TryClampSplitterDistance(desired, advancedFilter.SplitContainer.ClientSize.Height,
            advancedFilter.SplitContainer.SplitterWidth, advancedFilter.SplitContainer.Panel1MinSize,
            advancedFilter.SplitContainer.Panel2MinSize, out var distance))
        {
            advancedFilter.SplitContainer.SplitterDistance = distance;
        }
    }

    public void RelayoutFilterPanels (bool resizeFilterBox = true)
    {
        if (_isFilterLayoutInProgress)
        {
            return;
        }

        _isFilterLayoutInProgress = true;
        try
        {
            LayoutFilterControls();
            UpdateRangeInputWidth();
            if (resizeFilterBox)
            {
                autoResizeFilterBox();
                UpdateRangeInputWidth();
            }

            SetFilterInputPanelHeight();
            SetAdvancedFilterSplitterDistance();
        }
        finally
        {
            _isFilterLayoutInProgress = false;
        }
    }

    private void SetFilterInputPanelHeight ()
    {
        var contentBottom = FilterPanelMetrics.ContentBottom(filterRow.FilterSplitContainer.Panel1.Controls.Cast<Control>()
            .Concat(filterRow.FilterSplitContainer.Panel2.Controls.Cast<Control>()));
        filterRow.FilterInputPanel.Height = contentBottom + FILTER_INPUT_PANEL_BOTTOM_MARGIN;
        advancedFilter.BackPanel.Bounds = FilterPanelMetrics.MoveTopPreservingBottom(advancedFilter.BackPanel.Bounds, filterRow.FilterInputPanel.Bottom);
    }

    private void UpdateRangeInputWidth ()
    {
        // Scale the preferred width with DPI, retaining a usable minimum in narrow windows.
        advancedFilter.RangeInput.Width = FilterPanelMetrics.FitInputWidth(PreferredRangeInputWidth, filterRow.FilterComboBox.Width,
            scale(MINIMUM_FILTER_INPUT_WIDTH));
        LayoutAdvancedFilterControls();
    }

    private void LayoutAdvancedFilterControls ()
    {
        // The logo is a fixed-size bitmap; centering it in a scaled panel shifts it away from the label.
        advancedFilter.ProFilterLabel.Left = GetFilterControlLeft(filterRow.TextFilterLabel) - GetFilterControlLeft(advancedFilter.ProFilterPanel);
        advancedFilter.RangeInput.Left = advancedFilter.ProFilterLabel.Left + (advancedFilter.ProFilterLabel.BackgroundImage?.Width ?? advancedFilter.ProFilterLabel.Width) + FILTER_CONTROL_GAP;
        advancedFilter.RangeCheckBox.Left = advancedFilter.RangeInput.Left;
        var alignedColumn = GetFilterControlLeft(filterRow.RegexCheckBox) - GetFilterControlLeft(advancedFilter.ProFilterPanel);
        var groups = MeasureSpreadGroups();
        advancedFilter.RangeInput.Width = FilterPanelMetrics.FitInputWidth(advancedFilter.RangeInput.Width,
            alignedColumn - advancedFilter.RangeInput.Left - groups.TotalWidth, scale(MINIMUM_FILTER_INPUT_WIDTH));
        // Position groups from their rendered widths, not the designer's DPI-scaled coordinates.
        var nextLeft = Math.Max(advancedFilter.RangeInput.Right, advancedFilter.RangeCheckBox.Right) + FILTER_CONTROL_GAP;
        foreach (var ((label, knob), width) in _spreadGroups.Zip(groups.Widths))
        {
            label.Left = nextLeft + (width - label.Width) / 2;
            knob.Left = nextLeft + (width - knob.Width) / 2;
            nextLeft += width + FILTER_CONTROL_GAP;
        }

        nextLeft = Math.Max(nextLeft, alignedColumn);
        advancedFilter.InvertCheckBox.Left = nextLeft;
        advancedFilter.ColumnRestrictCheckBox.Left = nextLeft;
        nextLeft += Math.Max(advancedFilter.InvertCheckBox.Width, advancedFilter.ColumnRestrictCheckBox.Width) + FILTER_CONTROL_GAP;
        advancedFilter.FilterToTabButton.Left = nextLeft;
        advancedFilter.ColumnButton.Left = nextLeft;
        advancedFilter.ColumnNamesLabel.Left = Math.Max(advancedFilter.FilterToTabButton.Right, advancedFilter.ColumnButton.Right) + FILTER_CONTROL_GAP;
    }

    private (int[] Widths, int TotalWidth) MeasureSpreadGroups ()
    {
        return FilterPanelMetrics.MeasureGroups(_spreadGroups.Select(group => (group.Label.Width, group.Knob.Width)).ToArray(), FILTER_CONTROL_GAP);
    }

    private int PreferredRangeInputWidth => scale(FILTER_RANGE_INPUT_WIDTH);

    private int GetFilterControlLeft (Control control)
    {
        // Use managed parent coordinates: hidden split panels may not yet have valid screen coordinates.
        var left = 0;
        for (var current = control; current != null && current != owner; current = current.Parent)
        {
            left += current.Left;
        }

        return left;
    }

    private int GetAdvancedOptionsLeft ()
    {
        return advancedFilter.RangeInput.Left + Math.Max(PreferredRangeInputWidth, advancedFilter.RangeCheckBox.Width)
            + MeasureSpreadGroups().TotalWidth;
    }

    public void LayoutFilterControls ()
    {
        // Keep gaps in screen pixels so high-DPI scaling enlarges controls, not empty space between them.
        // AutoSize can shrink buttons after DPI scaling; settle their sizes before using their edges.
        filterRow.SearchButton.Size = filterRow.SearchButton.GetPreferredSize(Size.Empty);
        filterRow.AdvancedButton.Size = filterRow.AdvancedButton.GetPreferredSize(Size.Empty);
        var nextLeft = filterRow.SearchButton.Right + FILTER_CONTROL_GAP;
        var filterComboBoxRight = filterRow.FilterComboBox.Right;
        filterRow.FilterComboBox.Left = filterRow.TextFilterLabel.Right + FILTER_CONTROL_GAP;
        filterRow.FilterComboBox.Width = FilterPanelMetrics.FitInputWidth(filterComboBoxRight - filterRow.FilterComboBox.Left,
            filterRow.FilterSplitContainer.Panel1.ClientSize.Width - filterRow.FilterComboBox.Left, scale(MINIMUM_FILTER_INPUT_WIDTH));

        foreach (var checkBox in new[] { filterRow.CaseSensitiveCheckBox, filterRow.RegexCheckBox, filterRow.TailCheckBox, filterRow.SyncCheckBox })
        {
            checkBox.Left = nextLeft;
            checkBox.Top = FilterPanelMetrics.CenterVertically(filterRow.SearchButton.Top, filterRow.SearchButton.Height, checkBox.Height);
            nextLeft = checkBox.Right + FILTER_CONTROL_GAP;
        }

        foreach (var control in new Control[] { filterRow.TextFilterLabel, filterRow.FilterComboBox, filterRow.AdvancedButton })
        {
            control.Top = FilterPanelMetrics.CenterVertically(filterRow.SearchButton.Top, filterRow.SearchButton.Height, control.Height);
        }
        filterRow.AdvancedButton.Left = nextLeft;

        // Keep Panel2 wide enough that the rightmost left-anchored control never overlaps the filter-count label.
        var desiredPanel2Minimum = FilterPanelMetrics.RequiredPanel2Width(filterRow.AdvancedButton.Right, filterRow.FilterCountLabel.Width, FILTER_CONTROL_GAP);
        // Reserve the label plus a DPI-scaled 100 logical pixels for the input when Panel2 leaves room.
        FilterPanelMetrics.ApplyPanelMinimums(filterRow.FilterSplitContainer,
            filterRow.FilterComboBox.Left + scale(MINIMUM_FILTER_TEXT_BOX_WIDTH), desiredPanel2Minimum);
    }

}
