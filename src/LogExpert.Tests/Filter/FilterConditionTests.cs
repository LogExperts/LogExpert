using System.Drawing;

using ColumnizerLib;

using LogExpert.Core.Callback;
using LogExpert.Core.Classes;
using LogExpert.Core.Classes.Filter;
using LogExpert.Core.Classes.Highlight;
using LogExpert.Core.Classes.Marker;
using LogExpert.Core.Interfaces;

using Moq;

using NUnit.Framework;

namespace LogExpert.Tests.Filter;

[TestFixture]
public class FilterConditionTests
{
    private static readonly ColumnizerCallback _callback = new(Mock.Of<ILogLineSource>());

    [TestCase(false)]
    [TestCase(true)]
    public void CaseSensitiveFilter_FindsALine_ThatDiffersOnlyInCaseFromTheOneBefore (bool isRegex)
    {
        var filterParams = new FilterParams { SearchText = "ERROR", IsCaseSensitive = true, IsRegex = isRegex };
        filterParams.CreateRegex();

        Assert.That(Hits(filterParams, "error in x", "ERROR in x", "error in x"), Is.EqualTo(new[] { 1 }));
    }

    [Test]
    public void CaseSensitiveRange_EndsAtTheMarker_ThatDiffersOnlyInCaseFromTheLineBefore ()
    {
        var filterParams = new FilterParams { SearchText = "BEGIN", RangeSearchText = "END", IsRangeSearch = true, IsCaseSensitive = true };

        Assert.That(Hits(filterParams, "BEGIN", "end", "END", "after"), Is.EqualTo(new[] { 0, 1, 2 }));
    }

    [Test]
    public void InvertedFilter_FindsAnEmptyFirstLine ()
    {
        Assert.That(Hits(new FilterParams { SearchText = "ERROR", IsInvert = true }, "", "ERROR", ""), Is.EqualTo(new[] { 0, 2 }));
    }

    [Test]
    public void ChangedSearchText_IsUsedForTheSameLine ()
    {
        var filterParams = new FilterParams { SearchText = "ERROR" };
        _ = Hits(filterParams, "ERROR");
        filterParams.SearchText = "WARN";

        Assert.That(Hits(filterParams, "ERROR"), Is.Empty);
    }

    [TestCase("", new[] { 0, 1, 3 })]
    [TestCase(null, new[] { 0, 1, 3 })]
    [TestCase("disk", new[] { 1, 3 })]
    [TestCase("nowhere", new int[0])]
    public void OnlyHighlightedLines_NeedARuleAndTheSearchText (string? searchText, int[] expected)
    {
        var filterParams = Highlighted(searchText, Rule("error"), Rule("^warn", isRegex: true));

        Assert.That(Hits(filterParams, "error in net", "warn: disk", "disk ok, no warning", "disk ERROR"), Is.EqualTo(expected));
    }

    [Test]
    public void OnlyHighlightedLines_InvertsOnlyTheSearchText ()
    {
        var filterParams = Highlighted("disk", Rule("error"));
        filterParams.IsInvert = true;

        Assert.That(Hits(filterParams, "error in net", "disk error", "ok"), Is.EqualTo(new[] { 0 }));
    }

    [Test]
    public void OnlyHighlightedLines_InARange_DoNotChangeTheRange ()
    {
        var filterParams = Highlighted("BEGIN", Rule("error"));
        filterParams.IsRangeSearch = true;
        filterParams.RangeSearchText = "END";

        Assert.That(Hits(filterParams, "error 1", "BEGIN", "error 2", "ok", "END", "error 3"), Is.EqualTo(new[] { 2 }));
    }

    [Test]
    public void OnlyHighlightedLines_WithoutRules_FindNothing ()
    {
        Assert.That(Hits(Highlighted(""), "error", ""), Is.Empty);
    }

    [Test]
    public void OnlyHighlightedLines_TestWordRulesAgainstTheColumns ()
    {
        var filterParams = Highlighted("", Rule("^error$", isRegex: true, isWordMatch: true));
        filterParams.HighlightColumns = () => (_, line) => [.. line.FullLine.ToString().Split(';').Select(LineOf)];

        Assert.That(Hits(filterParams, "10:00;error", "10:00;no error"), Is.EqualTo(new[] { 0 }));
    }

    [Test]
    public void RepeatedRangeMarkers_AreTreatedAsOne ()
    {
        var filterParams = new FilterParams { SearchText = "BEGIN", RangeSearchText = "END", IsRangeSearch = true };

        Assert.That(Hits(filterParams, "BEGIN", "BEGIN", "in range", "END", "END", "after"), Is.EqualTo(new[] { 0, 1, 2, 3, 4 }));
    }

    // The reader reuses the buffer of a line that was evicted.
    [Test]
    public void EmptyColumn_UsesThePreviousContent_AlsoWhenItsBufferWasReused ()
    {
        var buffer = "ERROR".ToCharArray();
        var columnizer = new Mock<ILogLineMemoryColumnizer>();
        _ = columnizer.Setup(c => c.SplitLine(It.IsAny<ILogLineMemoryColumnizerCallback>(), It.IsAny<ILogLineMemory>()))
            .Returns((ILogLineMemoryColumnizerCallback _, ILogLineMemory line) => new ColumnizedLogLine { LogLine = line, ColumnValues = [new Column { FullValue = line.FullLine }] });
        var filterParams = new FilterParams { SearchText = "ERROR", ColumnRestrict = true, EmptyColumnUsePrev = true, CurrentColumnizer = columnizer.Object };
        filterParams.ColumnList.Add(0);
        Assert.That(Util.TestFilterCondition(filterParams, new Line(buffer), _callback), Is.True);
        "other".CopyTo(buffer);

        Assert.That(Util.TestFilterCondition(filterParams, LineOf(""), _callback), Is.True);
    }

    [Test]
    public void ThreadsGetTheirOwnRegex_WithTheSameSettings ()
    {
        var filterParams = new FilterParams { SearchText = "a+", RangeSearchText = "b+", IsRegex = true, IsRangeSearch = true };
        filterParams.CreateRegex();

        var clone = filterParams.CloneForThread();

        Assert.Multiple(() =>
        {
            foreach (var (own, original) in new[] { (clone.Regex, filterParams.Regex), (clone.RangeRex, filterParams.RangeRex) })
            {
                Assert.That(own, Is.Not.SameAs(original));
                Assert.That(own.ToString(), Is.EqualTo(original.ToString()));
                Assert.That(own.Options, Is.EqualTo(original.Options));
                Assert.That(own.MatchTimeout, Is.EqualTo(original.MatchTimeout));
            }
        });
    }

    [Test]
    public void ThreadsGetTheirOwnHighlightRules ()
    {
        var filterParams = Highlighted("", Rule("error"));

        var clone = filterParams.CloneForThread();

        Assert.That(clone.HighlightCriteria, Is.Not.SameAs(filterParams.HighlightCriteria));
        Assert.That(Hits(clone, "error", "ok"), Is.EqualTo(new[] { 0 }));
    }

    // Gigabytes of short-lived strings otherwise, for a filter over a large file.
    [Test]
    public void Filter_DoesNotCopyTheText ([Values] bool isRangeSearch)
    {
        var filterParams = new FilterParams { SearchText = "ERROR", RangeSearchText = "END", IsRangeSearch = isRangeSearch };
        var lines = Enumerable.Range(0, 1_000).Select(i => LineOf($"{i} {new string('x', 1_000)}")).ToArray();
        _ = Util.TestFilterCondition(filterParams, lines[0], _callback);
        _ = Util.TestFilterCondition(filterParams, lines[^1], _callback);

        var before = GC.GetAllocatedBytesForCurrentThread();
        foreach (var line in lines)
        {
            _ = Util.TestFilterCondition(filterParams, line, _callback);
        }

        Assert.That(GC.GetAllocatedBytesForCurrentThread() - before, Is.LessThan(200_000), "2 MB of text were tested");
    }

    [Test]
    public void ClonedRangeFilters_DoNotShareTheLastLine ()
    {
        var first = new FilterParams { SearchText = "BEGIN", RangeSearchText = "END", IsRangeSearch = true };
        _ = Hits(first, "aaaaa");
        var second = first.Clone();
        _ = Hits(second, "BEGIN");

        Assert.That(Hits(first, "BEGIN"), Is.EqualTo(new[] { 0 }));
    }

    [Test]
    public void Clones_DoNotShareThePreviousColumnContent ()
    {
        var filterParams = new FilterParams();

        Assert.That(filterParams.Clone().LastNonEmptyCols, Is.Not.SameAs(filterParams.LastNonEmptyCols));
    }

    private static int[] Hits (FilterParams filterParams, params string[] lines)
    {
        return [.. Enumerable.Range(0, lines.Length).Where(i => Util.TestFilterCondition(filterParams, LineOf(lines[i]), _callback))];
    }

    // Like a line of the reader, a part of a buffer: turning it into a string copies it.
    private static Line LineOf (string text) => new(text.ToCharArray());

    private sealed record Line (ReadOnlyMemory<char> FullLine) : ILogLineMemory
    {
        public int LineNumber => 0;

        public ReadOnlyMemory<char> Text => FullLine;
    }

    private static FilterParams Highlighted (string? searchText, params HighlightEntry[] rules)
    {
        return new FilterParams { SearchText = searchText, OnlyHighlightedLines = true, HighlightCriteria = MarkerCriteria.ForHighlights(rules) };
    }

    private static HighlightEntry Rule (string text, bool isRegex = false, bool isWordMatch = false)
    {
        return new HighlightEntry { SearchText = text, IsRegex = isRegex, IsWordMatch = isWordMatch, BackgroundColor = Color.Red };
    }
}