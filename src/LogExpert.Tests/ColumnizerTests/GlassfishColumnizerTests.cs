using System.Globalization;

using ColumnizerLib;

using NUnit.Framework;

namespace LogExpert.Tests.ColumnizerTests;

[TestFixture]
public class GlassfishColumnizerTests
{
    private const string FIELDS = "INFO|glassfish|javax.enterprise|_ThreadID=14;_ThreadName=main;|message";

    // GlassFish 5 writes milliseconds and an offset without a colon, GlassFish 7 microseconds and an ISO 8601 offset.
    [TestCase("2008-08-24T08:58:38.325+0200", "2008-08-24T06:58:38.325")]
    [TestCase("2011-12-03T15:35:40.123456+01:00", "2011-12-03T14:35:40.123456")]
    [TestCase("2025-03-14T10:36:37.159846Z", "2025-03-14T10:36:37.159846")]
    [TestCase("2025-03-14T10:40:00.000Z", "2025-03-14T10:40:00")]
    public void SplitLine_Timestamp_IsShownInLocalTime (string timestamp, string utc)
    {
        var columnizer = new GlassfishColumnizer.GlassfishColumnizer();
        var line = new LogLine($"[#|{timestamp}|{FIELDS}|#]".AsMemory(), 0);
        var expected = DateTime.Parse(utc, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal);

        var columns = columnizer.SplitLine(null, line).ColumnValues;

        Assert.Multiple(() =>
        {
            Assert.That(columnizer.GetTimestamp(null, line), Is.EqualTo(expected));
            Assert.That(columns[0].FullValue.ToString(), Is.EqualTo(expected.ToString("yyyy-MM-dd HH:mm:ss.fff", CultureInfo.InvariantCulture)));
            Assert.That(columns[1].FullValue.ToString(), Is.EqualTo(FIELDS));
        });
    }

    [TestCase("")]
    [TestCase("  at a.b.C(C.java:1)")]
    [TestCase("a line of a message with a separator | in it")]
    [TestCase("2025-13-99T10:40:00.000Z|INFO")]
    public void SplitLine_NoTimestamp_ShowsTheWholeLineAsMessage (string text)
    {
        var columnizer = new GlassfishColumnizer.GlassfishColumnizer();
        var line = new LogLine(text.AsMemory(), 0);

        var columns = columnizer.SplitLine(null, line).ColumnValues;

        Assert.Multiple(() =>
        {
            Assert.That(columnizer.GetTimestamp(null, line), Is.EqualTo(DateTime.MinValue));
            Assert.That(columns[0].FullValue.ToString(), Is.Empty);
            Assert.That(columns[1].FullValue.ToString(), Is.EqualTo(text));
        });
    }
}