using Newtonsoft.Json;

using NUnit.Framework;

namespace LogExpert.Tests.ColumnizerTests;

[TestFixture]
public class Log4jXmlColumnizerConfigTests
{
    private string _directory = null!;

    [SetUp]
    public void SetUp ()
    {
        _directory = Path.Join(Path.GetTempPath(), $"LogExpertLog4jTests_{Guid.NewGuid():N}");
        _ = Directory.CreateDirectory(_directory);
    }

    [TearDown]
    public void TearDown ()
    {
        Directory.Delete(_directory, true);
    }

    [Test]
    public void LoadConfig_WithoutSavedSettings_ShowsAllColumns ()
    {
        var columnizer = new Log4jXmlColumnizer.Log4jXmlColumnizer();

        columnizer.LoadConfig(_directory);

        Assert.That(columnizer.GetColumnCount(), Is.EqualTo(Log4jXmlColumnizer.Log4jXmlColumnizer.COLUMN_COUNT));
    }

    [Test]
    public void LoadConfig_ReadsWhatTheSettingsWindowSaved ()
    {
        var config = new Log4jXmlColumnizer.Log4jXmlColumnizerConfig(["Timestamp", "Level", "Logger", "Thread", "Class", "Method", "File", "Line", "Message"]) { LocalTimestamps = false };
        config.ColumnList.ForEach(column => column.Visible = column.ColumnName is "Level" or "Message");
        File.WriteAllText(Path.Join(_directory, "log4jxmlcolumnizer.json"), JsonConvert.SerializeObject(config));
        var columnizer = new Log4jXmlColumnizer.Log4jXmlColumnizer();

        columnizer.LoadConfig(_directory);

        Assert.That(columnizer.GetColumnNames(), Is.EqualTo(["Level", "Message"]));
    }
}