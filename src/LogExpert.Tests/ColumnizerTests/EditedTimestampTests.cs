using ColumnizerLib;

using LogExpert.Core.Classes.Columnizer;

using NUnit.Framework;

namespace LogExpert.Tests.ColumnizerTests;

// The user edits the timestamp of a line to shift all timestamps.
[TestFixture]
public class EditedTimestampTests
{
    private const int DAY = 24 * 60 * 60 * 1000;

    [TestCase(typeof(ClfColumnizer), 2, "10/Jan/2026:10:00:00 +0000", "03/Feb/2026:10:00:00 +0000")]
    [TestCase(typeof(GlassfishColumnizer.GlassfishColumnizer), 0, "2026-01-10 10:00:00.000", "2026-02-03 10:00:00.000")]
    [TestCase(typeof(Log4jXmlColumnizer.Log4jXmlColumnizer), 0, "10.01.2026 10:00:00.000", "03.02.2026 10:00:00.000")]
    public void PushValue_24Days_IsTheNewOffset (Type type, int column, string earlier, string later)
    {
        var columnizer = (ILogLineMemoryColumnizer)Activator.CreateInstance(type)!;

        columnizer.PushValue(null, column, later, earlier);
        Assert.That(columnizer.GetTimeOffset(), Is.EqualTo(24 * DAY));

        columnizer.PushValue(null, column, earlier, later);
        Assert.That(columnizer.GetTimeOffset(), Is.EqualTo(-24 * DAY));
    }

    // The offset is an int of milliseconds, which ends at about 24.8 days.
    [TestCase(typeof(ClfColumnizer), 2, "10/Jan/2026:10:00:00 +0000", "09/Feb/2026:10:00:00 +0000")]
    [TestCase(typeof(GlassfishColumnizer.GlassfishColumnizer), 0, "2026-01-10 10:00:00.000", "2026-02-09 10:00:00.000")]
    [TestCase(typeof(Log4jXmlColumnizer.Log4jXmlColumnizer), 0, "10.01.2026 10:00:00.000", "09.02.2026 10:00:00.000")]
    public void PushValue_30Days_KeepsTheOldOffset (Type type, int column, string earlier, string later)
    {
        var columnizer = (ILogLineMemoryColumnizer)Activator.CreateInstance(type)!;
        columnizer.SetTimeOffset(DAY);

        columnizer.PushValue(null, column, later, earlier);
        Assert.That(columnizer.GetTimeOffset(), Is.EqualTo(DAY));

        columnizer.PushValue(null, column, earlier, later);
        Assert.That(columnizer.GetTimeOffset(), Is.EqualTo(DAY));
    }
}