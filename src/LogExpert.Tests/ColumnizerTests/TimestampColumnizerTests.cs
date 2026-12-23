using System.Globalization;

using ColumnizerLib;

using LogExpert.Core.Classes.Columnizer;

using Moq;

using NUnit.Framework;

namespace LogExpert.Tests.ColumnizerTests;

[TestFixture]
public class TimestampColumnizerTests
{
    private static readonly ILogLineMemoryColumnizerCallback _callback = Mock.Of<ILogLineMemoryColumnizerCallback>();

    // Issue #759: the shifted timestamp must keep the 3-letter month names of the log.
    // The bracketed cases also check that the last digit of the timestamp is not cut off, which happened in every format.
    [TestCase("21 Mär 2022 11:34:34.505 Message", 123, "21 Mär 2022", "11:34:34.628", "2022-03-21T11:34:34.628")]
    [TestCase("21 Mär 2022 11:34:34,505 Message", 123, "21 Mär 2022", "11:34:34,628", "2022-03-21T11:34:34.628")]
    [TestCase("21 Mär 2022 11:34:34 Message", 2000, "21 Mär 2022", "11:34:36", "2022-03-21T11:34:36")]
    [TestCase("01 Sep 2022 11:34:34.505 Message", 123, "01 Sep 2022", "11:34:34.628", "2022-09-01T11:34:34.628")]
    [TestCase("31 Mai 2022 23:59:59.950 Message", 123, "01 Jun 2022", "00:00:00.073", "2022-06-01T00:00:00.073")]
    [TestCase("01 Jun 2022 00:00:00.073 Message", -123, "31 Mai 2022", "23:59:59.950", "2022-05-31T23:59:59.950")]
    [TestCase("[21 Mär 2022 11:34:34.505] Message", 123, "21 Mär 2022", "11:34:34.628", "2022-03-21T11:34:34.628")]
    [TestCase("[21 Mär 2022 11:34:34,505] Message", 123, "21 Mär 2022", "11:34:34,628", "2022-03-21T11:34:34.628")]
    [TestCase("[01 Sep 2022 11:34:34] Message", 2000, "01 Sep 2022", "11:34:36", "2022-09-01T11:34:36")]
    [TestCase("[31 Mai 2022 23:59:59.950] Message", 123, "01 Jun 2022", "00:00:00.073", "2022-06-01T00:00:00.073")]
    [TestCase("[2022-03-21 11:34:34.505] Message", 123, "2022-03-21", "11:34:34.628", "2022-03-21T11:34:34.628")]
    [TestCase("21 Mär 2022 11:34:34.505 Message", 0, "21 Mär 2022", "11:34:34.505", "2022-03-21T11:34:34.505")]
    [TestCase("[21 Mär 2022 11:34:34.505] Message", 0, "21 Mär 2022", "11:34:34.505", "2022-03-21T11:34:34.505")]
    [TestCase("2022-03-21 11:34:34.505 Message", 123, "2022-03-21", "11:34:34.628", "2022-03-21T11:34:34.628")]
    public void TimeOffset_ShiftsColumnsAndTimestamp (string text, int offset, string date, string time, string timestamp)
    {
        var line = new LogLine(text, 0);
        TimestampColumnizer columnizer = new();
        columnizer.SetTimeOffset(offset);

        var columns = columnizer.SplitLine(_callback, line);

        Assert.Multiple(() =>
        {
            Assert.That(columns.ColumnValues.Select(c => c.FullValue.ToString()), Is.EqualTo(new[] { date, time, " Message" }));
            Assert.That(columnizer.GetTimestamp(_callback, line), Is.EqualTo(DateTime.Parse(timestamp, CultureInfo.InvariantCulture)));
        });
    }

    [Test]
    public void TimeOffset_EveryGermanMonth_KeepsTheMonthNameOfTheLog (
        [Values("Jan", "Feb", "Mär", "Apr", "Mai", "Jun", "Jul", "Aug", "Sep", "Okt", "Nov", "Dez")] string month)
    {
        TimestampColumnizer columnizer = new();
        columnizer.SetTimeOffset(123);

        var columns = columnizer.SplitLine(_callback, new LogLine($"15 {month} 2022 11:34:34.505 Message", 0));

        Assert.That(columns.ColumnValues.Select(c => c.FullValue.ToString()), Is.EqualTo(new[] { $"15 {month} 2022", "11:34:34.628", " Message" }));
    }
}