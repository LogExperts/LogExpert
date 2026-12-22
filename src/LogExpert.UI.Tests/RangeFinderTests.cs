using System.Runtime.Versioning;

using ColumnizerLib;

using LogExpert.Core.Callback;
using LogExpert.Core.Classes.Filter;
using LogExpert.Core.Interfaces;
using LogExpert.UI.Controls.LogWindow;

using NUnit.Framework;

namespace LogExpert.UI.Tests;

[TestFixture]
[SupportedOSPlatform("windows")]
public class RangeFinderTests
{
    [TestCase(new[] { "x", "BEGIN", "a", "END", "x" }, 2, "BEGIN", "END", 1, 3)]
    [TestCase(new[] { "=====", "=====", "text", "=====", "x" }, 0, "=====", "=====", 0, 3, Description = "a repeated marker does not end the range")]
    public void FindRange_FindsTheRangeAroundALine (string[] lines, int startLine, string start, string end, int expectedStart, int expectedEnd)
    {
        var range = new RangeFinder(new FilterParams { SearchText = start, RangeSearchText = end }, new ColumnizerCallback(new Lines(lines))).FindRange(startLine);

        Assert.That((range.StartLine, range.EndLine), Is.EqualTo((expectedStart, expectedEnd)));
    }

    private sealed class Lines (string[] lines) : ILogLineSource
    {
        public int LineCount => lines.Length;

        public ILogLineMemory GetLineMemory (int lineNum) => lineNum >= 0 && lineNum < lines.Length ? new Line(lines[lineNum].ToCharArray(), lineNum) : null!;

        public string GetCurrentFileName (int lineNum) => string.Empty;
    }

    private sealed record Line (ReadOnlyMemory<char> FullLine, int LineNumber) : ILogLineMemory
    {
        public ReadOnlyMemory<char> Text => FullLine;
    }
}