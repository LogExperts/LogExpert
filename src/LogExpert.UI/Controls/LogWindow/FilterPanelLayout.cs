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
    private readonly (Control Label, Control Knob)[] SpreadGroups =
        [(advancedFilter.BackSpreadLabel, advancedFilter.BackSpreadKnob),
         (advancedFilter.ForeSpreadLabel, advancedFilter.ForeSpreadKnob),
         (advancedFilter.FuzzyLabel, advancedFilter.FuzzyKnob)];

    private SplitContainer filterSplitContainer => filterRow.FilterSplitContainer;
    private SplitContainer advancedFilterSplitContainer => advancedFilter.SplitContainer;
    private Panel pnlProFilter => advancedFilter.ProFilterPanel;
    private Panel pnlFilterInput => filterRow.FilterInputPanel;
    private Panel advancedBackPanel => advancedFilter.BackPanel;
    private Panel pnlProFilterLabel => advancedFilter.ProFilterLabel;
    private ComboBox filterComboBox => filterRow.FilterComboBox;
    private ComboBox filterRangeComboBox => advancedFilter.RangeInput;
    private Button btnfilterSearch => filterRow.SearchButton;
    private Button btnAdvanced => filterRow.AdvancedButton;
    private Button btnFilterToTab => advancedFilter.FilterToTabButton;
    private Button btnColumn => advancedFilter.ColumnButton;
    private CheckBox filterCaseSensitiveCheckBox => filterRow.CaseSensitiveCheckBox;
    private CheckBox filterRegexCheckBox => filterRow.RegexCheckBox;
    private CheckBox filterTailCheckBox => filterRow.TailCheckBox;
    private CheckBox syncFilterCheckBox => filterRow.SyncCheckBox;
    private CheckBox rangeCheckBox => advancedFilter.RangeCheckBox;
    private CheckBox invertFilterCheckBox => advancedFilter.InvertCheckBox;
    private CheckBox columnRestrictCheckBox => advancedFilter.ColumnRestrictCheckBox;
    private Label lblTextFilter => filterRow.TextFilterLabel;
    private Label lblFilterCount => filterRow.FilterCountLabel;
    private Label lblBackSpread => advancedFilter.BackSpreadLabel;
    private Label lblForeSpread => advancedFilter.ForeSpreadLabel;
    private Label lblfuzzy => advancedFilter.FuzzyLabel;
    private Label columnNamesLabel => advancedFilter.ColumnNamesLabel;
    private Control knobControlFilterBackSpread => advancedFilter.BackSpreadKnob;
    private Control knobControlFilterForeSpread => advancedFilter.ForeSpreadKnob;
    private Control knobControlFuzzy => advancedFilter.FuzzyKnob;

    public int GetDesiredSplitterDistance (int desired, bool showAdvanced)
    {
        if (!showAdvanced)
        {
            return desired;
        }

        var advancedColumn = GetFilterControlLeft(pnlProFilter) + GetAdvancedOptionsLeft();
        return Math.Max(desired, advancedColumn - GetFilterControlLeft(filterSplitContainer)
            - filterSplitContainer.SplitterWidth - filterRegexCheckBox.Left);
    }

    public void SetAdvancedFilterSplitterDistance ()
    {
        var contentBottom = FilterPanelMetrics.ContentBottom(pnlProFilter.Controls.Cast<Control>());
        var desired = pnlProFilter.Top + contentBottom + FILTER_ADVANCED_PANEL_BOTTOM_MARGIN;
        if (FilterPanelMetrics.TryClampSplitterDistance(desired, advancedFilterSplitContainer.ClientSize.Height,
            advancedFilterSplitContainer.SplitterWidth, advancedFilterSplitContainer.Panel1MinSize,
            advancedFilterSplitContainer.Panel2MinSize, out var distance))
        {
            advancedFilterSplitContainer.SplitterDistance = distance;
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
            }

            UpdateRangeInputWidth();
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
        var contentBottom = FilterPanelMetrics.ContentBottom(filterSplitContainer.Panel1.Controls.Cast<Control>()
            .Concat(filterSplitContainer.Panel2.Controls.Cast<Control>()));
        pnlFilterInput.Height = contentBottom + FILTER_INPUT_PANEL_BOTTOM_MARGIN;
        advancedBackPanel.Bounds = FilterPanelMetrics.MoveTopPreservingBottom(advancedBackPanel.Bounds, pnlFilterInput.Bottom);
    }

    private void UpdateRangeInputWidth ()
    {
        // Scale the preferred width with DPI, retaining a usable minimum in narrow windows.
        filterRangeComboBox.Width = FilterPanelMetrics.FitInputWidth(PreferredRangeInputWidth, filterComboBox.Width,
            scale(MINIMUM_FILTER_INPUT_WIDTH));
        LayoutAdvancedFilterControls();
    }

    private void LayoutAdvancedFilterControls ()
    {
        // The logo is a fixed-size bitmap; centering it in a scaled panel shifts it away from the label.
        pnlProFilterLabel.Left = GetFilterControlLeft(lblTextFilter) - GetFilterControlLeft(pnlProFilter);
        filterRangeComboBox.Left = pnlProFilterLabel.Left + (pnlProFilterLabel.BackgroundImage?.Width ?? pnlProFilterLabel.Width) + FILTER_CONTROL_GAP;
        rangeCheckBox.Left = filterRangeComboBox.Left;
        var alignedColumn = GetFilterControlLeft(filterRegexCheckBox) - GetFilterControlLeft(pnlProFilter);
        var groups = MeasureSpreadGroups();
        filterRangeComboBox.Width = FilterPanelMetrics.FitInputWidth(filterRangeComboBox.Width,
            alignedColumn - filterRangeComboBox.Left - groups.TotalWidth, scale(MINIMUM_FILTER_INPUT_WIDTH));
        // Position groups from their rendered widths, not the designer's DPI-scaled coordinates.
        var nextLeft = Math.Max(filterRangeComboBox.Right, rangeCheckBox.Right) + FILTER_CONTROL_GAP;
        foreach (var ((label, knob), width) in SpreadGroups.Zip(groups.Widths))
        {
            label.Left = nextLeft + (width - label.Width) / 2;
            knob.Left = nextLeft + (width - knob.Width) / 2;
            nextLeft += width + FILTER_CONTROL_GAP;
        }

        nextLeft = Math.Max(nextLeft, alignedColumn);
        invertFilterCheckBox.Left = nextLeft;
        columnRestrictCheckBox.Left = nextLeft;
        nextLeft += Math.Max(invertFilterCheckBox.Width, columnRestrictCheckBox.Width) + FILTER_CONTROL_GAP;
        btnFilterToTab.Left = nextLeft;
        btnColumn.Left = nextLeft;
        columnNamesLabel.Left = Math.Max(btnFilterToTab.Right, btnColumn.Right) + FILTER_CONTROL_GAP;
    }

    private (int[] Widths, int TotalWidth) MeasureSpreadGroups ()
    {
        return FilterPanelMetrics.MeasureGroups(SpreadGroups.Select(group => (group.Label.Width, group.Knob.Width)).ToArray(), FILTER_CONTROL_GAP);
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
        return filterRangeComboBox.Left + Math.Max(PreferredRangeInputWidth, rangeCheckBox.Width)
            + MeasureSpreadGroups().TotalWidth;
    }

    public void LayoutFilterControls ()
    {
        // Keep gaps in screen pixels so high-DPI scaling enlarges controls, not empty space between them.
        // AutoSize can shrink buttons after DPI scaling; settle their sizes before using their edges.
        btnfilterSearch.Size = btnfilterSearch.GetPreferredSize(Size.Empty);
        btnAdvanced.Size = btnAdvanced.GetPreferredSize(Size.Empty);
        var nextLeft = btnfilterSearch.Right + FILTER_CONTROL_GAP;
        var filterComboBoxRight = filterComboBox.Right;
        filterComboBox.Left = lblTextFilter.Right + FILTER_CONTROL_GAP;
        filterComboBox.Width = FilterPanelMetrics.FitInputWidth(filterComboBoxRight - filterComboBox.Left,
            filterSplitContainer.Panel1.ClientSize.Width - filterComboBox.Left, scale(MINIMUM_FILTER_INPUT_WIDTH));

        foreach (var checkBox in new[] { filterCaseSensitiveCheckBox, filterRegexCheckBox, filterTailCheckBox, syncFilterCheckBox })
        {
            checkBox.Left = nextLeft;
            checkBox.Top = FilterPanelMetrics.CenterVertically(btnfilterSearch.Top, btnfilterSearch.Height, checkBox.Height);
            nextLeft = checkBox.Right + FILTER_CONTROL_GAP;
        }

        foreach (var control in new Control[] { lblTextFilter, filterComboBox, btnAdvanced })
        {
            control.Top = FilterPanelMetrics.CenterVertically(btnfilterSearch.Top, btnfilterSearch.Height, control.Height);
        }
        btnAdvanced.Left = nextLeft;

        // Keep Panel2 wide enough that the rightmost left-anchored control never overlaps the filter-count label.
        var desiredPanel2Minimum = FilterPanelMetrics.RequiredPanel2Width(btnAdvanced.Right, lblFilterCount.Width, FILTER_CONTROL_GAP);
        // Reserve the label plus a DPI-scaled 100 logical pixels for the input when Panel2 leaves room.
        FilterPanelMetrics.ApplyPanelMinimums(filterSplitContainer,
            filterComboBox.Left + scale(MINIMUM_FILTER_TEXT_BOX_WIDTH), desiredPanel2Minimum);
    }

}
