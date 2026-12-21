using LogExpert.UI.Controls.LogWindow;

using NUnit.Framework;

namespace LogExpert.Tests.Controls;

// Tests for filter panel sizing, splitter behavior, and DPI-aware layout
// (including the filter row's Panel2 minimum-width protection from issue #560).
[TestFixture]
public class FilterPanelLayoutTests
{
    [Test]
    [Apartment(System.Threading.ApartmentState.STA)]
    public void StatusImages_AppearingAfterLayoutResizeButtonsAndNeighbours ()
    {
        using var owner = new Panel();
        var layout = CreateLayout(owner, () => Assert.Fail("Image changes must not auto-resize the splitter."), out var splitter, out _);
        var buttons = splitter.Panel2.Controls.OfType<Button>().ToArray();
        using var image = new Bitmap(32, 24);
        foreach (var button in buttons)
        {
            button.Text = "Search or advanced";
            layout.RelayoutFilterPanels(resizeFilterBox: false);
            var textWidth = button.Width;
            layout.SetButtonImage(button, image);
            Assert.That(button.Image, Is.SameAs(image));
            Assert.That(button.Width, Is.GreaterThan(textWidth));
            Assert.That(button.Size, Is.EqualTo(button.GetPreferredSize(Size.Empty)));
            Assert.That(button.TextImageRelation, Is.EqualTo(TextImageRelation.TextBeforeImage));
            layout.SetButtonImage(button, null);
            Assert.That(button.Image, Is.Null);
            Assert.That(button.Width, Is.GreaterThanOrEqualTo(textWidth));
        }
    }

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
        Assert.That(rangeInput.Width, Is.EqualTo(414));
        Assert.That(splitter.Panel1MinSize, Is.EqualTo(filterInput.Left + 200));
        using var count = new Label { Text = "0", BorderStyle = BorderStyle.Fixed3D };
        var shortWidth = FilterPanelLayout.MeasureFilterCountWidth(count);
        count.Text = "";
        Assert.That(FilterPanelLayout.MeasureFilterCountWidth(count), Is.EqualTo(shortWidth));
        count.Text = "88";
        Assert.That(FilterPanelLayout.MeasureFilterCountWidth(count), Is.EqualTo(shortWidth));
        count.Text = "8888";
        Assert.That(FilterPanelLayout.MeasureFilterCountWidth(count), Is.EqualTo(shortWidth));
        count.Text = "123456789";
        Assert.That(FilterPanelLayout.MeasureFilterCountWidth(count), Is.GreaterThan(shortWidth));
        using var largerFont = new Font(count.Font.FontFamily, count.Font.Size * 2);
        count.Font = largerFont;
        Assert.That(FilterPanelLayout.MeasureFilterCountWidth(count), Is.GreaterThan(shortWidth));
    }

    [TestCase(1200)]
    [TestCase(406)]
    [Apartment(System.Threading.ApartmentState.STA)]
    public void RelayoutWithoutAutoResize_AtDoubleScale_PreservesDraggedSplitterPosition (int splitterDistance)
    {
        using var owner = new Panel();
        var layout = CreateLayout(owner, () => Assert.Fail("The dragged splitter must not be auto-resized."),
            out var splitter, out _, value => value * 2);
        owner.Scale(new SizeF(2, 2));
        layout.RelayoutFilterPanels(resizeFilterBox: false);
        splitter.SplitterDistance = splitterDistance;
        layout.RelayoutFilterPanels(resizeFilterBox: false);
        Assert.That(splitter.SplitterDistance, Is.EqualTo(splitterDistance));
    }

    [Test]
    [Apartment(System.Threading.ApartmentState.STA)]
    public void RelayoutWithAdvancedResize_RefitsSplitterToContent ()
    {
        using var owner = new Panel { ClientSize = new Size(1800, 800), Visible = true };
        var layout = CreateLayout(owner, () => { }, out _, out _);
        var advancedSplitter = owner.Controls.OfType<SplitContainer>()
            .Single(container => container.Panel1.Controls.OfType<Panel>().Any(panel => panel.Name == "proFilterPanel"));
        var proFilterPanel = advancedSplitter.Panel1.Controls.OfType<Panel>().Single();
        proFilterPanel.Controls.Add(new Label { Top = 120, Height = 20, Visible = true });
        advancedSplitter.Panel1MinSize = 25;
        advancedSplitter.Panel2MinSize = 25;
        advancedSplitter.SplitterDistance = 250;

        layout.RelayoutFilterPanels(resizeFilterBox: false, resizeAdvancedPanel: true);

        Assert.That(advancedSplitter.SplitterDistance, Is.EqualTo(141));
    }

    [Test]
    [Apartment(System.Threading.ApartmentState.STA)]
    public void RelayoutWithoutAdvancedResize_PreservesDraggedAdvancedSplitterPosition ()
    {
        using var owner = new Panel { Visible = true };
        var layout = CreateLayout(owner, () => { }, out _, out _);
        var advancedSplitter = owner.Controls.OfType<SplitContainer>()
            .Single(container => container.Panel1.Controls.OfType<Panel>().Any(panel => panel.Name == "proFilterPanel"));
        advancedSplitter.SplitterDistance = 70;

        layout.RelayoutFilterPanels(resizeFilterBox: false);

        Assert.That(advancedSplitter.SplitterDistance, Is.EqualTo(70));
    }

    [Test]
    [Apartment(System.Threading.ApartmentState.STA)]
    public void FixedAdvancedPanel_PreservesDraggedSplitterDistanceWhenContainerResizes ()
    {
        using var owner = new Panel { ClientSize = new Size(500, 400) };
        using var splitter = new SplitContainer
        {
            Dock = DockStyle.Fill,
            Orientation = Orientation.Horizontal,
            FixedPanel = FixedPanel.Panel1,
            SplitterDistance = 120
        };
        owner.Controls.Add(splitter);
        owner.CreateControl();
        var before = splitter.SplitterDistance;

        owner.ClientSize = new Size(500, 700);
        owner.PerformLayout();

        Assert.That(splitter.SplitterDistance, Is.EqualTo(before));
    }

    [Test]
    [Apartment(System.Threading.ApartmentState.STA)]
    public void RelayoutAfterWindowNarrowsThenWidens_PreservesAdvancedPanelRightAnchor ()
    {
        using var owner = new Panel { ClientSize = new Size(1000, 800) };
        var layout = CreateLayout(owner, () => { }, out _, out _);
        var backPanel = owner.Controls.OfType<Panel>().Single(panel => panel.Name == "advancedBackPanel");
        backPanel.Anchor = AnchorStyles.Top | AnchorStyles.Bottom | AnchorStyles.Left | AnchorStyles.Right;
        backPanel.Bounds = new Rectangle(3, 100, owner.ClientSize.Width - 6, 700);

        layout.RelayoutFilterPanels(resizeFilterBox: false);
        var wideWidth = backPanel.Width;

        owner.ClientSize = new Size(600, 800);
        owner.PerformLayout();
        layout.RelayoutFilterPanels(resizeFilterBox: false);
        Assert.That(backPanel.Width, Is.LessThan(wideWidth));

        owner.ClientSize = new Size(1000, 800);
        owner.PerformLayout();
        layout.RelayoutFilterPanels(resizeFilterBox: false);

        Assert.That(backPanel.Width, Is.EqualTo(wideWidth));
        Assert.That(backPanel.Right, Is.EqualTo(owner.ClientSize.Width - 3));
    }

    [Test]
    [Apartment(System.Threading.ApartmentState.STA)]
    public void RelayoutAtDoubleScale_ScalesAdvancedPanelRightInset ()
    {
        using var owner = new Panel { ClientSize = new Size(1000, 800) };
        var layout = CreateLayout(owner, () => { }, out _, out _, value => value * 2);
        owner.Scale(new SizeF(2, 2));

        layout.RelayoutFilterPanels(resizeFilterBox: false);

        var backPanel = owner.Controls.OfType<Panel>().Single(panel => panel.Name == "advancedBackPanel");
        Assert.That(backPanel.Right, Is.EqualTo(owner.ClientSize.Width - 6));
    }

    [Test]
    [Apartment(System.Threading.ApartmentState.STA)]
    public void RelayoutWhileParentIsHidden_PreservesFilterInputHeight ()
    {
        using var owner = new Panel { Visible = true };
        var layout = CreateLayout(owner, () => { }, out _, out _);
        var filterInputPanel = owner.Controls.OfType<Panel>().Single(panel => panel.Name == "filterInputPanel");
        filterInputPanel.Height = 41;

        owner.Visible = false;
        layout.RelayoutFilterPanels(resizeFilterBox: false);
        Assert.That(filterInputPanel.Height, Is.EqualTo(41));

        owner.Visible = true;
        layout.RelayoutFilterPanels(resizeFilterBox: false);
        Assert.That(filterInputPanel.Height, Is.GreaterThan(1));
    }

    [Test]
    [Apartment(System.Threading.ApartmentState.STA)]
    public void SetAdvancedFilterSplitterDistance_ParentHidden_PreservesCurrentDistance ()
    {
        using var owner = new Panel { Visible = true };
        var layout = CreateLayout(owner, () => { }, out _, out _);
        var advancedSplitter = owner.Controls.OfType<SplitContainer>()
            .Single(container => container.Panel1.Controls.OfType<Panel>().Any(panel => panel.Name == "proFilterPanel"));
        var before = advancedSplitter.SplitterDistance;

        owner.Visible = false;
        layout.SetAdvancedFilterSplitterDistance();

        Assert.That(advancedSplitter.SplitterDistance, Is.EqualTo(before));
    }

    private static FilterPanelLayout CreateLayout (Panel owner, Action autoResize, out SplitContainer splitter, out ComboBox rangeInput, Func<int, int>? scale = null)
    {
        var filterSplitContainer = new SplitContainer();
        owner.Controls.Add(filterSplitContainer);
        var advancedFilterSplitContainer = new SplitContainer();
        owner.Controls.Add(advancedFilterSplitContainer);
        var pnlProFilter = new Panel { Name = "proFilterPanel" };
        owner.Controls.Add(pnlProFilter);
        var pnlFilterInput = new Panel { Name = "filterInputPanel" };
        owner.Controls.Add(pnlFilterInput);
        var advancedBackPanel = new Panel { Name = "advancedBackPanel" };
        owner.Controls.Add(advancedBackPanel);
        advancedBackPanel.Left = 3;
        advancedBackPanel.Width = Math.Max(0, owner.ClientSize.Width - 6);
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
                columnNamesLabel, knobControlFilterBackSpread, knobControlFilterForeSpread, knobControlFuzzy,
                Math.Max(0, owner.ClientSize.Width - advancedBackPanel.Right)));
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
    public void FitPanelMinimums_PreservesTextInputFloor ()
    {
        var minimums = FilterPanelMetrics.FitPanelMinimums(165, 726, 800, 4);
        Assert.That(minimums.Panel1, Is.EqualTo(165));
        Assert.That(minimums.Panel2, Is.EqualTo(631));
    }

    [TestCase(165, 726, 1855, 4, 165, 726)]
    [TestCase(265, 1452, 1200, 8, 265, 927)]
    [TestCase(165, 726, 100, 4, 96, 0)]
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
        Assert.That(split.Panel1MinSize, Is.EqualTo(265));
        Assert.That(split.Panel2MinSize, Is.EqualTo(split.ClientSize.Width - split.SplitterWidth - 265));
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
