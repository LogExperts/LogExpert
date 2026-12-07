using LogExpert.UI.Controls.LogWindow;

using NUnit.Framework;

namespace LogExpert.Tests.Controls;

// <summary>
// Tests for filter panel sizing, splitter behavior, and DPI-aware layout
// (including the filter row's Panel2 minimum-width protection from issue #560).
// </summary>
[TestFixture]
public class FilterPanelLayoutTests
{
    [Test]
    [Apartment(System.Threading.ApartmentState.STA)]
    public void RelayoutWithoutAutoResize_PreservesDraggedSplitterPosition ()
    {
        using var owner = new Panel();
        var resizeCalls = 0;
        var layout = CreateLayout(owner, () => resizeCalls++, out var splitter, out _);
        layout.RelayoutFilterPanels();
        splitter.SplitterDistance = 700;
        var before = splitter.SplitterDistance;
        layout.RelayoutFilterPanels(resizeFilterBox: false);
        layout.RelayoutFilterPanels(resizeFilterBox: false);
        Assert.That(splitter.SplitterDistance, Is.EqualTo(before));
        Assert.That(resizeCalls, Is.EqualTo(1));
    }

    [Test]
    [Apartment(System.Threading.ApartmentState.STA)]
    public void Relayout_UpdatesAdvancedPositionBeforeAutoResizeMeasuresIt ()
    {
        using var owner = new Panel();
        ComboBox range = null!;
        var leftDuringMeasurement = -1;
        var layout = CreateLayout(owner, () => leftDuringMeasurement = range.Left, out _, out range);
        range.Left = 999;
        layout.RelayoutFilterPanels();
        Assert.That(leftDuringMeasurement, Is.Not.EqualTo(999));
        Assert.That(leftDuringMeasurement, Is.EqualTo(range.Left));
    }

    [TestCase(60)]
    [TestCase(75)]
    [TestCase(90)]
    [TestCase(105)]
    [TestCase(120)]
    public void FitInputWidth_UsesCallerSuppliedDpiScaledMinimum (int scaledMinimum)
    {
        Assert.That(FilterPanelMetrics.FitInputWidth(-10, 0, scaledMinimum), Is.EqualTo(scaledMinimum));
    }

    [Test]
    [Apartment(System.Threading.ApartmentState.STA)]
    public void Layout_UsesDpiScaledMinimumsForBothFilterInputs ()
    {
        using var owner = new Panel();
        var layout = CreateLayout(owner, () => { }, out var splitter, out var rangeInput, value => value * 2);

        layout.RelayoutFilterPanels(resizeFilterBox: false);

        var filterInput = splitter.Panel1.Controls.OfType<ComboBox>().Single();
        Assert.That(filterInput.Width, Is.EqualTo(120));
        Assert.That(rangeInput.Width, Is.EqualTo(120));
        Assert.That(splitter.Panel1MinSize, Is.EqualTo(filterInput.Left + 200));
    }

    [TestCase(1200)]
    [TestCase(406)]
    [Apartment(System.Threading.ApartmentState.STA)]
    public void RelayoutWithoutAutoResize_AtDoubleScalePositionsAdvancedImmediately (int splitterDistance)
    {
        using var owner = new Panel();
        var layout = CreateLayout(owner, () => Assert.Fail("The dragged splitter must not be auto-resized."),
            out var splitter, out var rangeInput, value => value * 2);
        owner.Scale(new SizeF(2, 2));
        layout.RelayoutFilterPanels(resizeFilterBox: false);
        splitter.SplitterDistance = splitterDistance;

        var advancedPanel = (Panel)rangeInput.Parent!;
        var advancedSplitter = (SplitContainer)advancedPanel.Parent!.Parent!;
        var regex = splitter.Panel2.Controls.OfType<CheckBox>().ElementAt(1);
        var invert = advancedPanel.Controls.OfType<CheckBox>().ElementAt(1);
        var columnRestrict = advancedPanel.Controls.OfType<CheckBox>().ElementAt(2);

        foreach (var collapsed in new[] { true, false })
        {
            advancedSplitter.Panel1Collapsed = collapsed;
            layout.RelayoutFilterPanels(resizeFilterBox: false);
        }

        Assert.That(splitter.SplitterDistance, Is.EqualTo(splitterDistance));
        var alignedColumn = splitter.Left + splitter.Panel2.Left + regex.Left - advancedPanel.Left;
        var spreadControls = advancedPanel.Controls.OfType<Label>().Take(3).Cast<Control>()
            .Concat(advancedPanel.Controls.Cast<Control>().Where(control => control.GetType() == typeof(Control))).ToArray();
        var contentRight = Math.Max(rangeInput.Right, spreadControls.Max(control => control.Right));
        Assert.That(invert.Left, Is.EqualTo(Math.Max(alignedColumn, contentRight + 6)));
        Assert.That(columnRestrict.Left, Is.EqualTo(invert.Left));
        Assert.That(rangeInput.Width, Is.GreaterThanOrEqualTo(120));
        if (splitterDistance == 1200)
        {
            Assert.That(invert.Left, Is.EqualTo(alignedColumn));
        }
        else
        {
            // At the narrowest setting, avoiding overlap takes priority over alignment with Regex.
            Assert.That(invert.Left, Is.GreaterThan(alignedColumn));
        }

        var positionAfterToggle = invert.Left;
        layout.RelayoutFilterPanels(resizeFilterBox: false);
        Assert.That(invert.Left, Is.EqualTo(positionAfterToggle), "Alignment must not wait for a later resize.");
    }

    private static FilterPanelLayout CreateLayout (Panel owner, Action autoResize, out SplitContainer splitter, out ComboBox rangeInput, Func<int, int>? scale = null)
    {
        var filterSplitContainer = new SplitContainer();
        owner.Controls.Add(filterSplitContainer);
        var advancedFilterSplitContainer = new SplitContainer();
        owner.Controls.Add(advancedFilterSplitContainer);
        var pnlProFilter = new Panel();
        owner.Controls.Add(pnlProFilter);
        var pnlFilterInput = new Panel();
        owner.Controls.Add(pnlFilterInput);
        var advancedBackPanel = new Panel();
        owner.Controls.Add(advancedBackPanel);
        var pnlProFilterLabel = new Panel();
        owner.Controls.Add(pnlProFilterLabel);
        var filterComboBox = new ComboBox();
        owner.Controls.Add(filterComboBox);
        var filterRangeComboBox = new ComboBox();
        owner.Controls.Add(filterRangeComboBox);
        var btnfilterSearch = new Button();
        owner.Controls.Add(btnfilterSearch);
        var btnAdvanced = new Button();
        owner.Controls.Add(btnAdvanced);
        var btnFilterToTab = new Button();
        owner.Controls.Add(btnFilterToTab);
        var btnColumn = new Button();
        owner.Controls.Add(btnColumn);
        var filterCaseSensitiveCheckBox = new CheckBox();
        owner.Controls.Add(filterCaseSensitiveCheckBox);
        var filterRegexCheckBox = new CheckBox();
        owner.Controls.Add(filterRegexCheckBox);
        var filterTailCheckBox = new CheckBox();
        owner.Controls.Add(filterTailCheckBox);
        var syncFilterCheckBox = new CheckBox();
        owner.Controls.Add(syncFilterCheckBox);
        var rangeCheckBox = new CheckBox();
        owner.Controls.Add(rangeCheckBox);
        var invertFilterCheckBox = new CheckBox();
        owner.Controls.Add(invertFilterCheckBox);
        var columnRestrictCheckBox = new CheckBox();
        owner.Controls.Add(columnRestrictCheckBox);
        var lblTextFilter = new Label();
        owner.Controls.Add(lblTextFilter);
        var lblFilterCount = new Label();
        owner.Controls.Add(lblFilterCount);
        var lblBackSpread = new Label();
        owner.Controls.Add(lblBackSpread);
        var lblForeSpread = new Label();
        owner.Controls.Add(lblForeSpread);
        var lblfuzzy = new Label();
        owner.Controls.Add(lblfuzzy);
        var columnNamesLabel = new Label();
        owner.Controls.Add(columnNamesLabel);
        var knobControlFilterBackSpread = new Control();
        owner.Controls.Add(knobControlFilterBackSpread);
        var knobControlFilterForeSpread = new Control();
        owner.Controls.Add(knobControlFilterForeSpread);
        var knobControlFuzzy = new Control();
        owner.Controls.Add(knobControlFuzzy);
        filterSplitContainer.Size = new Size(1800, 40);
        filterSplitContainer.SplitterDistance = 500;
        advancedFilterSplitContainer.Size = new Size(1800, 400);
        btnfilterSearch.Size = new Size(70, 25);
        btnAdvanced.Size = new Size(100, 25);
        filterSplitContainer.Panel1.Controls.Add(filterComboBox);
        filterSplitContainer.Panel1.Controls.Add(lblTextFilter);
        foreach (var control in new Control[] { btnfilterSearch, btnAdvanced, filterCaseSensitiveCheckBox,
            filterRegexCheckBox, filterTailCheckBox, syncFilterCheckBox, lblFilterCount })
        {
            filterSplitContainer.Panel2.Controls.Add(control);
        }

        pnlFilterInput.Controls.Add(filterSplitContainer);
        advancedFilterSplitContainer.Panel1.Controls.Add(pnlProFilter);
        foreach (var control in new Control[] { pnlProFilterLabel, filterRangeComboBox, rangeCheckBox,
            lblBackSpread, lblForeSpread, lblfuzzy, knobControlFilterBackSpread,
            knobControlFilterForeSpread, knobControlFuzzy, invertFilterCheckBox, columnRestrictCheckBox,
            btnFilterToTab, btnColumn, columnNamesLabel })
        {
            pnlProFilter.Controls.Add(control);
        }

        splitter = filterSplitContainer;
        rangeInput = filterRangeComboBox;
        return new FilterPanelLayout(owner, scale ?? (value => value), autoResize,
            new FilterRowLayoutControls(filterSplitContainer, pnlFilterInput, filterComboBox,
                btnfilterSearch, btnAdvanced, filterCaseSensitiveCheckBox, filterRegexCheckBox,
                filterTailCheckBox, syncFilterCheckBox, lblTextFilter, lblFilterCount),
            new AdvancedFilterLayoutControls(advancedFilterSplitContainer, pnlProFilter, advancedBackPanel,
                pnlProFilterLabel, filterRangeComboBox, btnFilterToTab, btnColumn, rangeCheckBox,
                invertFilterCheckBox, columnRestrictCheckBox, lblBackSpread, lblForeSpread, lblfuzzy,
                columnNamesLabel, knobControlFilterBackSpread, knobControlFilterForeSpread, knobControlFuzzy));
    }

    [TestCase(207, 300, 207)]
    [TestCase(310, 288, 288)]
    [TestCase(362, 310, 310)]
    [TestCase(414, 390, 390)]
    [TestCase(207, -10, 60)]
    [TestCase(207, 0, 60)]
    [TestCase(207, 30, 60)]
    public void FitInputWidth_ReservesSpaceBeforeAlignedColumn (int desired, int available, int expected)
    {
        Assert.That(FilterPanelMetrics.FitInputWidth(desired, available, 60), Is.EqualTo(expected));
    }

    [TestCase(5, 35, 13, 16)]
    [TestCase(10, 70, 26, 32)]
    [TestCase(10, 70, 42, 24)]
    [TestCase(10, 70, 70, 10)]
    public void CenterVertically_UsesSharedRowCenter (int top, int rowHeight, int height, int expected)
    {
        Assert.That(FilterPanelMetrics.CenterVertically(top, rowHeight, height), Is.EqualTo(expected));
    }

    [TestCase(41, 566)]
    [TestCase(51, 556)]
    [TestCase(700, 0)]
    public void MoveTopPreservingBottom_ResizesPanel (int top, int expectedHeight)
    {
        var bounds = new Rectangle(3, 46, 1855, 561);
        var result = FilterPanelMetrics.MoveTopPreservingBottom(bounds, top);
        Assert.That(result, Is.EqualTo(new Rectangle(3, top, 1855, expectedHeight)));
    }

    [TestCase(160, 100, 25, 25, 74)]
    [TestCase(160, 300, 25, 25, 160)]
    public void TryClampSplitterDistance_AdvancedPanelFitsShortWindow (int desired, int height, int min1, int min2, int expected)
    {
        Assert.That(FilterPanelMetrics.TryClampSplitterDistance(desired, height, 1, min1, min2, out var distance), Is.True);
        Assert.That(distance, Is.EqualTo(expected));
    }

    [Test]
    public void TryClampSplitterDistance_AdvancedPanelCannotFit_SkipsAssignment ()
    {
        Assert.That(FilterPanelMetrics.TryClampSplitterDistance(160, 40, 1, 25, 25, out _), Is.False);
    }

    [Test]
    public void FitPanelMinimums_ReservesButtonsBeforeInput ()
    {
        var minimums = FilterPanelMetrics.FitPanelMinimums(165, 726, 800, 4);
        Assert.That(minimums.Panel1, Is.EqualTo(70));
        Assert.That(minimums.Panel2, Is.EqualTo(726));
    }

    [TestCase(165, 726, 1855, 4, 165, 726)]
    [TestCase(265, 1452, 1200, 8, 0, 1192)]
    [TestCase(165, 726, 100, 4, 0, 96)]
    [TestCase(165, 726, 0, 4, 0, 0)]
    public void FitPanelMinimums_BothMinimumsFitAvailableWidth (int desired1, int desired2, int width, int splitter, int expected1, int expected2)
    {
        var result = FilterPanelMetrics.FitPanelMinimums(desired1, desired2, width, splitter);
        Assert.That(result, Is.EqualTo((expected1, expected2)));
        Assert.That(result.Panel1 + result.Panel2, Is.LessThanOrEqualTo(Math.Max(0, width - splitter)));
    }

    [Test]
    public void MeasureGroups_IncludesWiderControlsAndGaps ()
    {
        var result = FilterPanelMetrics.MeasureGroups([(72, 17), (65, 80), (56, 17)], 6);
        Assert.That(result.Widths, Is.EqualTo(new[] { 72, 80, 56 }));
        Assert.That(result.TotalWidth, Is.EqualTo(232));
    }

    [Test]
    [Apartment(System.Threading.ApartmentState.STA)]
    public void PanelMinimums_CanBeAppliedDuringDpiChangeWithoutThrowing ()
    {
        using var split = new System.Windows.Forms.SplitContainer { Width = 800 };
        split.Panel1MinSize = 200;
        split.Panel2MinSize = 500;
        Assert.DoesNotThrow(() => FilterPanelMetrics.ApplyPanelMinimums(split, 265, 1452));
        Assert.That(split.Panel1MinSize, Is.Zero);
        Assert.That(split.Panel2MinSize, Is.EqualTo(split.ClientSize.Width - split.SplitterWidth));
    }

    [Test]
    public void TryClampSplitterDistance_DesiredWithinBounds_ReturnedUnchanged ()
    {
        var ok = FilterPanelMetrics.TryClampSplitterDistance(
            desiredDistance: 600,
            containerWidth: 1855,
            splitterWidth: 4,
            panel1MinSize: 200,
            panel2MinSize: 660,
            out var distance);

        Assert.That(ok, Is.True);
        Assert.That(distance, Is.EqualTo(600));
    }

    [Test]
    public void TryClampSplitterDistance_DesiredTooLarge_ClampedSoPanel2KeepsMinWidth ()
    {
        // 1855 - 4 (splitter) - 660 (panel2 min) = 1191 is the furthest the splitter may go.
        var ok = FilterPanelMetrics.TryClampSplitterDistance(
            desiredDistance: 1800,
            containerWidth: 1855,
            splitterWidth: 4,
            panel1MinSize: 200,
            panel2MinSize: 660,
            out var distance);

        Assert.That(ok, Is.True);
        Assert.That(distance, Is.EqualTo(1191));
    }

    [Test]
    public void TryClampSplitterDistance_DesiredTooSmall_ClampedUpToPanel1MinWidth ()
    {
        var ok = FilterPanelMetrics.TryClampSplitterDistance(
            desiredDistance: 50,
            containerWidth: 1855,
            splitterWidth: 4,
            panel1MinSize: 200,
            panel2MinSize: 660,
            out var distance);

        Assert.That(ok, Is.True);
        Assert.That(distance, Is.EqualTo(200));
    }

    [Test]
    public void TryClampSplitterDistance_ContainerTooSmallForBothMinimums_ReturnsFalse ()
    {
        // 700 - 4 - 660 = 36, which is below panel1MinSize: no distance honours both minimums,
        // so the caller must skip assignment. Returning a value here is what previously made the
        // SplitContainer.SplitterDistance setter throw on a narrow window.
        var ok = FilterPanelMetrics.TryClampSplitterDistance(
            desiredDistance: 500,
            containerWidth: 700,
            splitterWidth: 4,
            panel1MinSize: 200,
            panel2MinSize: 660,
            out _);

        Assert.That(ok, Is.False);
    }

    [Test]
    public void TryClampSplitterDistance_NarrowWindowRegression_ReturnsFalseInsteadOfThrowingValue ()
    {
        // Regression for the #560 follow-up crash: with the real filter-row minimums (Panel2 = 726),
        // shrinking the LogExpert window forces the Dock=Fill container below ~730px. The old
        // ClampSplitterDistance returned Panel1MinSize (200), and assigning it threw
        // InvalidOperationException ("SplitterDistance must be between Panel1MinSize and Width - Panel2MinSize").
        var ok = FilterPanelMetrics.TryClampSplitterDistance(
            desiredDistance: 5000,
            containerWidth: 684,
            splitterWidth: 4,
            panel1MinSize: 200,
            panel2MinSize: 726,
            out _);

        Assert.That(ok, Is.False);
    }

    [Test]
    public void RequiredPanel2Width_LeavesRoomForRightAnchoredControlAfterRightmostControl ()
    {
        // "Show advanced..." ends at x=649; the right-anchored filter-count label is 71 wide.
        // Panel2 must be at least wide enough that the label starts after the button (+ gap),
        // otherwise the two overlap as the text filter is grown (issue #560 follow-up).
        var result = FilterPanelMetrics.RequiredPanel2Width(
            rightmostControlRightEdge: 649,
            rightAnchoredControlWidth: 71,
            gap: 6);

        Assert.That(result, Is.EqualTo(726));
    }
}
