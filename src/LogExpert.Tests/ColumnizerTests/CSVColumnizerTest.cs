using System.Reflection;
using System.Runtime.ExceptionServices;

using ColumnizerLib;

using CsvColumnizer;

using LogExpert.Core.Classes.Log;
using LogExpert.Core.Entities;

using Moq;

using NUnit.Framework;

namespace LogExpert.Tests.ColumnizerTests;

[TestFixture]
public class CSVColumnizerTest
{
    [SetUp]
    public void Setup ()
    {
        // Reset singleton for testing (same pattern as PluginRegistryTests)
        ResetPluginRegistrySingleton();

        // Initialize plugin registry with proper test directory
        var testDataPath = Path.Join(Path.GetTempPath(), "LogExpertTests", Guid.NewGuid().ToString());
        _ = Directory.CreateDirectory(testDataPath);

        var pluginRegistry = PluginRegistry.PluginRegistry.Create(testDataPath, 250);

        // Verify the local file system plugin is registered
        var localPlugin = pluginRegistry.FindFileSystemForUri(@"C:\test.txt");
        Assert.That(localPlugin, Is.Not.Null, "Local file system plugin not registered!");
    }

    [TearDown]
    public void TearDown ()
    {
        ResetPluginRegistrySingleton();
    }

    /// <summary>
    /// Uses reflection to reset the singleton instance for testing.
    /// This ensures each test starts with a fresh PluginRegistry state.
    /// </summary>
    private static void ResetPluginRegistrySingleton ()
    {
        var instanceField = typeof(PluginRegistry.PluginRegistry).GetField("_instance", BindingFlags.Static | BindingFlags.NonPublic);
        instanceField?.SetValue(null, null);
    }

    /// <summary>
    /// Sets a private field on the CsvColumnizer via reflection.
    /// Used to reach edge-case states (e.g. _isValidCsv=true with _firstLine=null)
    /// that are not reachable through the public API alone.
    /// </summary>
    private static void SetPrivateField (CsvColumnizer.CsvColumnizer columnizer, string fieldName, object? value)
    {
        var field = typeof(CsvColumnizer.CsvColumnizer).GetField(fieldName, BindingFlags.Instance | BindingFlags.NonPublic);
        Assert.That(field, Is.Not.Null, $"Field '{fieldName}' not found on CsvColumnizer");
        field!.SetValue(columnizer, value);
    }

    private const string HEADERLESS_LINE = "2026-09-01 07:09:58.1980; INFO; 2001:7c0:3006:3014::8602:1a1d; ; ; ; zrnsh01 logged in";

    // Valid-CSV mode with "first line contains field names" unchecked
    private static CsvColumnizer.CsvColumnizer CreateColumnizerWithoutFieldNames ()
    {
        CsvColumnizerConfig config = new();
        config.InitDefaults();
        config.HasFieldNames = false;
        config.ConfigureReaderConfiguration();

        CsvColumnizer.CsvColumnizer columnizer = new();
        SetPrivateField(columnizer, "_config", config);
        SetPrivateField(columnizer, "_isValidCsv", true);
        return columnizer;
    }

    // Valid-CSV mode with ',' as configured delimiter, as if loaded from a saved csvcolumnizer.json
    private static CsvColumnizer.CsvColumnizer CreateColumnizerWithSavedCommaDelimiter (bool hasFieldNames)
    {
        CsvColumnizerConfig config = new();
        config.InitDefaults();
        config.DelimiterChar = ",";
        config.HasFieldNames = hasFieldNames;
        config.ConfigureReaderConfiguration();

        CsvColumnizer.CsvColumnizer columnizer = new();
        SetPrivateField(columnizer, "_config", config);
        SetPrivateField(columnizer, "_isValidCsv", true);
        return columnizer;
    }

    [Test]
    public void Selected_HasFieldNames_FirstLineNull_FallsBackToCallback ()
    {
        // Arrange: _isValidCsv=true but _firstLine=null (edge case reachable via legacy adapter)
        CsvColumnizer.CsvColumnizer columnizer = new();
        SetPrivateField(columnizer, "_isValidCsv", true);

        var callbackLine = new CsvLogLine("name;age;city", 0);
        var mockCallback = new Mock<ILogLineMemoryColumnizerCallback>();
        _ = mockCallback.Setup(c => c.GetLogLineMemory(0)).Returns(callbackLine);

        // Act
        columnizer.Selected(mockCallback.Object);

        // Assert: columns detected from callback line
        Assert.That(columnizer.GetColumnCount(), Is.EqualTo(3));
        Assert.That(columnizer.GetColumnNames(), Is.EqualTo(["name", "age", "city"]));
    }

    [Test]
    public void Selected_NoFieldNames_ColumnCountFromFirstLine ()
    {
        var columnizer = CreateColumnizerWithoutFieldNames();
        var mockCallback = new Mock<ILogLineMemoryColumnizerCallback>();
        _ = mockCallback.Setup(c => c.GetLogLineMemory(0)).Returns(new CsvLogLine(HEADERLESS_LINE, 0));

        columnizer.Selected(mockCallback.Object);

        Assert.That(columnizer.GetColumnCount(), Is.EqualTo(7));
    }

    [Test]
    public void Selected_NoFieldNames_GeneratesOneBasedColumnNames ()
    {
        var columnizer = CreateColumnizerWithoutFieldNames();
        var mockCallback = new Mock<ILogLineMemoryColumnizerCallback>();
        _ = mockCallback.Setup(c => c.GetLogLineMemory(0)).Returns(new CsvLogLine(HEADERLESS_LINE, 0));

        columnizer.Selected(mockCallback.Object);

        Assert.That(columnizer.GetColumnNames(), Is.EqualTo(["Column 1", "Column 2", "Column 3", "Column 4", "Column 5", "Column 6", "Column 7"]));
    }

    [Test]
    public void SplitLine_NoFieldNames_SplitsIntoFields ()
    {
        var columnizer = CreateColumnizerWithoutFieldNames();
        var line = new CsvLogLine(HEADERLESS_LINE, 0);
        var mockCallback = new Mock<ILogLineMemoryColumnizerCallback>();
        _ = mockCallback.Setup(c => c.GetLogLineMemory(0)).Returns(line);
        columnizer.Selected(mockCallback.Object);

        var result = columnizer.SplitLine(mockCallback.Object, line);

        Assert.That(result.ColumnValues.Select(c => c.FullValue.ToString()), Is.EqualTo(["2026-09-01 07:09:58.1980", " INFO", " 2001:7c0:3006:3014::8602:1a1d", " ", " ", " ", " zrnsh01 logged in"]));
    }

    [TestCase(true)]
    [TestCase(false)]
    public void Selected_FirstLineIsBadData_FallsBackToTextColumn (bool hasFieldNames)
    {
        var columnizer = CreateColumnizerWithSavedCommaDelimiter(hasFieldNames);
        var mockCallback = new Mock<ILogLineMemoryColumnizerCallback>();
        _ = mockCallback.Setup(c => c.GetLogLineMemory(0)).Returns(new CsvLogLine("\"2021-12-12\"x;\"TRACE\"y", 0));

        columnizer.Selected(mockCallback.Object);

        Assert.That(columnizer.GetColumnNames(), Is.EqualTo(["Text"]));
    }

    [Test]
    public void Selected_NoFieldNames_SavedDelimiterDiffersFromFile_DetectsFileDelimiter ()
    {
        // Instance that never pre-processed this file, e.g. a clone that loaded ',' from csvcolumnizer.json
        var columnizer = CreateColumnizerWithSavedCommaDelimiter(false);
        var line = new CsvLogLine("\"2021-12-12\";\"TRACE\";\"semicolon file \"", 0);
        var mockCallback = new Mock<ILogLineMemoryColumnizerCallback>();
        _ = mockCallback.Setup(c => c.GetLogLineMemory(0)).Returns(line);

        columnizer.Selected(mockCallback.Object);
        var result = columnizer.SplitLine(mockCallback.Object, line);

        Assert.That(columnizer.GetColumnNames(), Is.EqualTo(["Column 1", "Column 2", "Column 3"]));
        Assert.That(result.ColumnValues.Select(c => c.FullValue.ToString()), Is.EqualTo(["2021-12-12", "TRACE", "semicolon file "]));
    }

    [TestCase("a;b;c,d", ",", "a;b;c|d")]
    [TestCase("a:b;c", ":", "a|b;c")]
    // The chosen delimiter doesn't occur, so the one of the file is used.
    [TestCase("a;b;c", ",", "a|b|c")]
    [Apartment(ApartmentState.STA)]
    public void Configure_ChosenDelimiter_IsKeptWhileTheFileContainsIt (string firstLine, string chosen, string expectedColumns)
    {
        var directory = Directory.CreateDirectory(Path.Join(Path.GetTempPath(), $"LogExpertCsvTests_{Guid.NewGuid():N}")).FullName;
        try
        {
            CsvColumnizer.CsvColumnizer configured = new();
            Configure(configured, directory, "x;y;z", dialog => dialog.Controls.Find("delimiterTextBox", true).Single().Text = chosen);

            CsvColumnizer.CsvColumnizer reopened = new();
            reopened.LoadConfig(directory);
            reopened.SetFileSettings(configured.GetFileSettings(), areFromAnotherFile: false);
            Assert.That(ReadColumns(reopened, firstLine), Is.EqualTo(expectedColumns.Split('|')));

            configured.SetFileSettings(new CsvColumnizer.CsvColumnizer().GetFileSettings(), areFromAnotherFile: true);
            Assert.That(ReadColumns(configured, firstLine), Is.EqualTo(expectedColumns.Split('|')), "settings of another file");
        }
        finally
        {
            Directory.Delete(directory, true);
        }
    }

    [Test]
    [Apartment(ApartmentState.STA)]
    public void Configure_SavesAllButTheDelimiter_ForOtherFiles ()
    {
        var directory = Directory.CreateDirectory(Path.Join(Path.GetTempPath(), $"LogExpertCsvTests_{Guid.NewGuid():N}")).FullName;
        try
        {
            Configure(new CsvColumnizer.CsvColumnizer(), directory, "a;b;c,d", dialog =>
            {
                dialog.Controls.Find("delimiterTextBox", true).Single().Text = ",";
                ((CheckBox)dialog.Controls.Find("checkBoxFieldNames", true).Single()).Checked = false;
            });

            CsvColumnizer.CsvColumnizer other = new();
            other.LoadConfig(directory);

            Assert.That(ReadColumns(other, "a;b;c,d"), Is.EqualTo(["Column 1", "Column 2", "Column 3"]));

            // Without a first line there is no delimiter to detect.
            CsvColumnizer.CsvColumnizer empty = new();
            empty.LoadConfig(directory);
            _ = ReadColumns(empty, "");
            Assert.That(empty.SplitLine(null, new CsvLogLine("a;b;c,d", 1)).ColumnValues, Has.Length.EqualTo(3));
        }
        finally
        {
            Directory.Delete(directory, true);
        }
    }

    // "x;y" is one field with the quote character, and a line that starts with '#' is hidden with the comment character.
    [TestCase("textBoxCommentChar", "x;y|z", false)]
    [TestCase("textBoxQuoteChar", "\"x|y\"|z", true)]
    [TestCase("textboxEscapeChar", "x;y|z", true)]
    [Apartment(ApartmentState.STA)]
    public void Configure_AnEmptiedBox_MeansNoSuchCharacter (string boxName, string expectedFields, bool isCommentHidden)
    {
        var directory = Directory.CreateDirectory(Path.Join(Path.GetTempPath(), $"LogExpertCsvTests_{Guid.NewGuid():N}")).FullName;
        try
        {
            CsvColumnizer.CsvColumnizer configured = new();
            Configure(configured, directory, "a;b", dialog => dialog.Controls.Find(boxName, true).Single().Text = string.Empty);
            Configure(configured, directory, "a;b", _ => { }); // the window can show and save it again
            CsvColumnizer.CsvColumnizer other = new();
            other.LoadConfig(directory);

            foreach (var columnizer in new[] { configured, other })
            {
                _ = ReadColumns(columnizer, "a;b");
                var fields = columnizer.SplitLine(null, new CsvLogLine("\"x;y\";z", 1)).ColumnValues.Select(field => field.FullValue.ToString());
                Assert.That(fields, Is.EqualTo(expectedFields.Split('|')));
                Assert.That(columnizer.PreProcessLine("#1;2".AsMemory(), 1, 1).IsEmpty, Is.EqualTo(isCommentHidden));
            }
        }
        finally
        {
            Directory.Delete(directory, true);
        }
    }

    // Empty after a crash while it was saved, or with the delimiter that older versions have saved.
    [TestCase("")]
    [TestCase("null")]
    [TestCase("{\"CommentChar\":\"#\",\"DelimiterChar\":\",\",\"EscapeChar\":\"\\\"\",\"HasFieldNames\":true,\"MinColumns\":0,\"QuoteChar\":\"\\\"\"}")]
    public void LoadConfig_WithoutUsableDelimiter_UsesTheDefaultOne (string config)
    {
        var directory = Directory.CreateDirectory(Path.Join(Path.GetTempPath(), $"LogExpertCsvTests_{Guid.NewGuid():N}")).FullName;
        try
        {
            File.WriteAllText(Path.Join(directory, "csvcolumnizer.json"), config);
            CsvColumnizer.CsvColumnizer columnizer = new();

            columnizer.LoadConfig(directory);

            Assert.That(columnizer.GetFileSettings(), Does.Contain("\"DelimiterChar\":\";\"").And.Contain("\"HasFieldNames\":true"));
        }
        finally
        {
            Directory.Delete(directory, true);
        }
    }

    // Such as a filter tab that has no hits yet.
    [Test]
    public void Snapshot_WithoutLines_KnowsTheColumnsOfTheOriginalFile ()
    {
        var columnizer = CreateColumnizerWithoutFieldNames();
        _ = columnizer.PreProcessLine("a;b;c".AsMemory(), 0, 0);
        var snapshot = columnizer.CreateSnapshot();

        ((IInitColumnizerMemory)snapshot).Selected(Mock.Of<ILogLineMemoryColumnizerCallback>());

        Assert.That(snapshot.GetColumnNames(), Is.EqualTo(["Column 1", "Column 2", "Column 3"]));
    }

    [Test]
    public void FileSettings_ContainEverySetting ()
    {
        CsvColumnizer.CsvColumnizer columnizer = new();
        CsvColumnizerConfig config = new()
        {
            CommentChar = '%',
            DelimiterChar = "|",
            EscapeChar = '\\',
            HasFieldNames = false,
            MinColumns = 3,
            QuoteChar = '\'',
            VersionBuild = 7
        };
        config.ConfigureReaderConfiguration();
        SetPrivateField(columnizer, "_config", config);

        CsvColumnizer.CsvColumnizer restored = new();
        restored.SetFileSettings(columnizer.GetFileSettings(), areFromAnotherFile: false);

        var restoredConfig = (CsvColumnizerConfig)typeof(CsvColumnizer.CsvColumnizer).GetField("_config", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(restored)!;
        foreach (var property in typeof(CsvColumnizerConfig).GetProperties().Where(property => property.Name != nameof(CsvColumnizerConfig.ReaderConfiguration)))
        {
            Assert.That(property.GetValue(restoredConfig), Is.EqualTo(property.GetValue(config)), property.Name);
        }

        Assert.That(restoredConfig.ReaderConfiguration.Quote, Is.EqualTo('\''));
        Assert.That(restoredConfig.ReaderConfiguration.HasHeaderRecord, Is.False);
    }

    [TestCase("")]
    [TestCase("{}")]
    [TestCase("null")]
    [TestCase("{\"Config\":{\"MinColumns\":\"many\"}}")]
    [TestCase("not JSON")]
    public void SetFileSettings_DamagedText_KeepsTheCurrentSettings (string settings)
    {
        var columnizer = CreateColumnizerWithoutFieldNames();
        var current = columnizer.GetFileSettings();

        columnizer.SetFileSettings(settings, areFromAnotherFile: false);

        Assert.That(columnizer.GetFileSettings(), Is.EqualTo(current));
    }

    private static string[] ReadColumns (CsvColumnizer.CsvColumnizer columnizer, string firstLine)
    {
        _ = columnizer.PreProcessLine(firstLine.AsMemory(), 0, 0);
        columnizer.Selected(Mock.Of<ILogLineMemoryColumnizerCallback>(callback => callback.GetLogLineMemory(0) == new CsvLogLine(firstLine, 0)));
        return columnizer.GetColumnNames();
    }

    [TestCase(3, "a|b|c")]
    [TestCase(4, "Text")]
    public void MinColumns_OnlyAFileWithFewerColumns_IsShownAsText (int minColumns, string expectedColumns)
    {
        CsvColumnizer.CsvColumnizer columnizer = new();
        var config = (CsvColumnizerConfig)typeof(CsvColumnizer.CsvColumnizer).GetField("_config", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(columnizer)!;
        config.MinColumns = minColumns;

        _ = columnizer.PreProcessLine("a;b;c".AsMemory(), 0, 0);
        columnizer.Selected(Mock.Of<ILogLineMemoryColumnizerCallback>());

        Assert.That(columnizer.GetColumnNames(), Is.EqualTo(expectedColumns.Split('|')));
    }

    [TestCase("checkBoxFieldNames")]
    [TestCase("textBoxCommentChar")]
    [TestCase("numericUpDownMinColumns")]
    [TestCase("delimiterTextBox")]
    [Apartment(ApartmentState.STA)]
    public void Configure_ASettingThatCanHideLines_RequiresAReload (string controlName)
    {
        var directory = Directory.CreateDirectory(Path.Join(Path.GetTempPath(), $"LogExpertCsvTests_{Guid.NewGuid():N}")).FullName;
        try
        {
            CsvColumnizer.CsvColumnizer columnizer = new();
            Assert.That(columnizer.PreProcessLine("a;b;c".AsMemory(), 0, 0).IsEmpty, Is.True);
            Configure(columnizer, directory, "a;b;c", _ => { });
            Assert.That(columnizer.IsReloadRequired, Is.False);

            Configure(columnizer, directory, "a;b;c", dialog =>
            {
                var control = dialog.Controls.Find(controlName, true).Single();
                switch (control)
                {
                    case CheckBox checkBox:
                        checkBox.Checked = false;
                        break;
                    case NumericUpDown number:
                        number.Value = 2;
                        break;
                    default:
                        control.Text = "%";
                        break;
                }
            });
            Assert.That(columnizer.IsReloadRequired, Is.True);

            // LogExpert reads the lines from disk again when they are not in memory any more.
            _ = columnizer.PreProcessLine("a;b;c".AsMemory(), 0, 0);
            Assert.That(columnizer.IsReloadRequired, Is.True);
        }
        finally
        {
            Directory.Delete(directory, true);
        }
    }

    private static void Configure (CsvColumnizer.CsvColumnizer columnizer, string directory, string firstLine, Action<Form> edit)
    {
        ExceptionDispatchInfo? error = null;
        using var timer = new System.Windows.Forms.Timer { Interval = 50 };
        timer.Tick += (_, _) =>
        {
            if (Application.OpenForms["CsvColumnizerConfigDlg"] is { } dialog)
            {
                timer.Stop();
                try
                {
                    edit(dialog);
                    ((Button)dialog.Controls.Find("okButton", true).Single()).PerformClick();
                }
                catch (Exception e)
                {
                    error = ExceptionDispatchInfo.Capture(e);
                    dialog.Close(); // an open window would block the test run
                }
            }
        };
        timer.Start();
        columnizer.Configure(Mock.Of<ILogLineMemoryColumnizerCallback>(callback => callback.GetLogLineMemory(0) == new CsvLogLine(firstLine, 0)), directory);
        error?.Throw();
    }

    [Test]
    public void Selected_HasFieldNames_SavedDelimiterDiffersFromFile_DetectsFileDelimiter ()
    {
        var columnizer = CreateColumnizerWithSavedCommaDelimiter(true);
        SetPrivateField(columnizer, "_firstLine", new CsvLogLine("\"Date\";\"Level\";\"Message\"", 0));
        var mockCallback = new Mock<ILogLineMemoryColumnizerCallback>();

        columnizer.Selected(mockCallback.Object);

        Assert.That(columnizer.GetColumnNames(), Is.EqualTo(["Date", "Level", "Message"]));
    }

    [Test]
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Globalization", "CA1303:Do not pass literals as localized parameters", Justification = "Unit Tests")]
    public void PreProcessLine_NoFieldNames_KeepsFirstLineVisible ()
    {
        var columnizer = CreateColumnizerWithoutFieldNames();

        var result = columnizer.PreProcessLine(HEADERLESS_LINE.AsMemory(), 0, 0);

        Assert.That(result.ToString(), Is.EqualTo(HEADERLESS_LINE));
    }

    [Test]
    public void Selected_HasFieldNames_NoLineAvailable_FallsBackToTextColumn ()
    {
        // Arrange: _isValidCsv=true, _firstLine=null, callback returns null
        CsvColumnizer.CsvColumnizer columnizer = new();
        SetPrivateField(columnizer, "_isValidCsv", true);

        var mockCallback = new Mock<ILogLineMemoryColumnizerCallback>();
        _ = mockCallback.Setup(c => c.GetLogLineMemory(0)).Returns((ILogLineMemory?)null);

        // Act
        columnizer.Selected(mockCallback.Object);

        // Assert: graceful fallback to single "Text" column
        Assert.That(columnizer.GetColumnCount(), Is.EqualTo(1));
        Assert.That(columnizer.GetColumnNames(), Is.EqualTo(["Text"]));
    }

    [Test]
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Globalization", "CA1303:Do not pass literals as localized parameters", Justification = "Unit Tests")]
    public void SplitLine_EmptyFullLine_ReturnsSingleColumn ()
    {
        // Arrange: columnizer in valid-CSV mode with columns established
        CsvColumnizer.CsvColumnizer columnizer = new();
        _ = columnizer.PreProcessLine("a;b;c".AsMemory(), 0, 0);

        var mockCallback = new Mock<ILogLineMemoryColumnizerCallback>();
        columnizer.Selected(mockCallback.Object);

        // Act: split a line with empty FullLine
        var emptyLine = new CsvLogLine(ReadOnlyMemory<char>.Empty, 1);
        var result = columnizer.SplitLine(null, emptyLine);

        // Assert: single column with empty content, no crash
        Assert.That(result.ColumnValues, Has.Length.EqualTo(1));
    }

    [Test]
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Globalization", "CA1303:Do not pass literals as localized parameters", Justification = "Unit Tests")]
    public void SplitLine_ValidCsvLine_ReturnsCorrectColumns ()
    {
        // Arrange: columnizer in valid-CSV mode
        CsvColumnizer.CsvColumnizer columnizer = new();
        _ = columnizer.PreProcessLine("name;age;city".AsMemory(), 0, 0);

        var mockCallback = new Mock<ILogLineMemoryColumnizerCallback>();
        columnizer.Selected(mockCallback.Object);

        // Act: split a normal data line
        var dataLine = new CsvLogLine("Alice;30;London", 1);
        var result = columnizer.SplitLine(null, dataLine);

        // Assert: three columns with correct values
        Assert.That(result.ColumnValues, Has.Length.EqualTo(3));
        Assert.That(result.ColumnValues[0].FullValue.ToString(), Is.EqualTo("Alice"));
        Assert.That(result.ColumnValues[1].FullValue.ToString(), Is.EqualTo("30"));
        Assert.That(result.ColumnValues[2].FullValue.ToString(), Is.EqualTo("London"));
    }

    [Test]
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Globalization", "CA1303:Do not pass literals as localized parameters", Justification = "Unit Tests")]
    public void SplitLine_BadCsvData_ReturnsSingleColumnInsteadOfCrash ()
    {
        // Arrange: columnizer with semicolon delimiter (default) but line uses commas with quoted fields
        // This triggers CsvHelper.BadDataException because quotes appear mid-field in semicolon mode
        CsvColumnizer.CsvColumnizer columnizer = new();
        _ = columnizer.PreProcessLine("header1;header2;header3".AsMemory(), 0, 0);

        var mockCallback = new Mock<ILogLineMemoryColumnizerCallback>();
        columnizer.Selected(mockCallback.Object);

        // Act: line with comma-separated data containing quoted fields — bad data for semicolon delimiter
        var badLine = new CsvLogLine("6,6774DC1dB00BD11,\"Farmer, Edwards and Andrade\",http://wolfe-boyd.com/,Norfolk Island,Virtual leadingedge benchmark,2003,Mental Health Care,3503", 1);
        var result = columnizer.SplitLine(null, badLine);

        // Assert: returns single-column fallback, no crash
        Assert.That(result.ColumnValues, Has.Length.EqualTo(1));
        Assert.That(result.ColumnValues[0].FullValue.ToString(), Does.Contain("6774DC1dB00BD11"));
    }

    [TestCase(@".\TestData\organizations-10000.csv", new[] { "Index", "Organization Id", "Name", "Website", "Country", "Description", "Founded", "Industry", "Number of employees" })]
    [TestCase(@".\TestData\organizations-1000.csv", new[] { "Index", "Organization Id", "Name", "Website", "Country", "Description", "Founded", "Industry", "Number of employees" })]
    [TestCase(@".\TestData\people-10000.csv", new[] { "Index", "User Id", "First Name", "Last Name", "Sex", "Email", "Phone", "Date of birth", "Job Title" })]
    public void Instantiat_CSVFile_BuildCorrectColumnizer (string filename, string[] expectedHeaders)
    {
        CsvColumnizer.CsvColumnizer csvColumnizer = new();
        var path = Path.Join(AppDomain.CurrentDomain.BaseDirectory, filename);
        LogfileReader reader = new(path, new EncodingOptions(), true, 40, 50, new MultiFileOptions(), PluginRegistry.PluginRegistry.Instance, 500);
        reader.ReadFiles();
        var line = reader.GetLogLineMemory(0);
        IColumnizedLogLineMemory logline = new ColumnizedLogLine();
        if (line != null)
        {
            logline = csvColumnizer.SplitLine(null, line);
        }

        var expectedResult = string.Join(",", expectedHeaders);
        Assert.That(logline.LogLine.FullLine.ToString(), Is.EqualTo(expectedResult));
    }

    #region Line reading tests for files with no trailing newline

    [Test]
    public void LogfileReader_SemicolonCsv_ReadsAllLines ()
    {
        // semicolon.csv: CRLF between lines, no trailing newline on last line
        var path = Path.Join(AppDomain.CurrentDomain.BaseDirectory, @".\TestData\semicolon.csv");
        LogfileReader reader = new(path, new EncodingOptions(), true, 40, 50, new MultiFileOptions(), PluginRegistry.PluginRegistry.Instance, 500);
        reader.ReadFiles();

        Assert.That(reader.LineCount, Is.EqualTo(2), $"semicolon.csv should have 2 lines, got {reader.LineCount}");
    }

    [Test]
    public void LogfileReader_TabCsv_ReadsAllLines ()
    {
        // tab.csv: header + 1 data line, CRLF between lines
        var path = Path.Join(AppDomain.CurrentDomain.BaseDirectory, @".\TestData\tab.csv");
        LogfileReader reader = new(path, new EncodingOptions(), true, 40, 50, new MultiFileOptions(), PluginRegistry.PluginRegistry.Instance, 500);
        reader.ReadFiles();

        Assert.That(reader.LineCount, Is.EqualTo(2), $"tab.csv should have 2 lines, got {reader.LineCount}");
    }

    [Test]
    public void LogfileReader_CsvTest01_ReadsAllLines ()
    {
        // CsvTest_01.csv: CR line endings, no trailing newline on last line
        var path = Path.Join(AppDomain.CurrentDomain.BaseDirectory, @".\TestData\CsvTest_01.csv");
        LogfileReader reader = new(path, new EncodingOptions(), true, 40, 50, new MultiFileOptions(), PluginRegistry.PluginRegistry.Instance, 500);
        reader.ReadFiles();

        Assert.That(reader.LineCount, Is.EqualTo(31), $"CsvTest_01.csv should have 31 lines (header + 30 data), got {reader.LineCount}");
    }

    [Test]
    public void LogfileReader_SemicolonCsv_WithPreProcess_DataLinesVisible ()
    {
        // With CsvColumnizer as PreProcessColumnizer, header should be dropped, data line should remain
        CsvColumnizer.CsvColumnizer csvColumnizer = new();
        var path = Path.Join(AppDomain.CurrentDomain.BaseDirectory, @".\TestData\semicolon.csv");
        LogfileReader reader = new(path, new EncodingOptions(), true, 40, 50, new MultiFileOptions(), PluginRegistry.PluginRegistry.Instance, 500);
        reader.PreProcessColumnizer = csvColumnizer;
        reader.ReadFiles();

        Assert.That(reader.LineCount, Is.GreaterThan(0), $"Should have data lines after header is dropped, got {reader.LineCount}");

        var line = reader.GetLogLineMemory(0);
        Assert.That(line, Is.Not.Null);
        Assert.That(line.FullLine.IsEmpty, Is.False);
        Assert.That(line.FullLine.ToString(), Does.Contain("2021-12-12"));
    }

    [Test]
    public void LogfileReader_TabCsv_WithPreProcess_DataLinesVisible ()
    {
        CsvColumnizer.CsvColumnizer csvColumnizer = new();
        var path = Path.Join(AppDomain.CurrentDomain.BaseDirectory, @".\TestData\tab.csv");
        LogfileReader reader = new(path, new EncodingOptions(), true, 40, 50, new MultiFileOptions(), PluginRegistry.PluginRegistry.Instance, 500);
        reader.PreProcessColumnizer = csvColumnizer;
        reader.ReadFiles();

        Assert.That(reader.LineCount, Is.GreaterThan(0), $"Should have data lines after header is dropped, got {reader.LineCount}");

        var line = reader.GetLogLineMemory(0);
        Assert.That(line, Is.Not.Null);
        Assert.That(line.FullLine.IsEmpty, Is.False);
        Assert.That(line.FullLine.ToString(), Does.Contain("2023-05-01"));
    }

    [Test]
    public void LogfileReader_SemicolonCsv_SimulateGuiReload_DataLinesVisible ()
    {
        // Simulate the GUI reload flow:
        // GUI creates a NEW reader with PreProcess set from the start (like Reload does)
        var path = Path.Join(AppDomain.CurrentDomain.BaseDirectory, @".\TestData\semicolon.csv");

        CsvColumnizer.CsvColumnizer csvColumnizer = new();

        // The GUI Reload creates a brand new LogfileReader with PreProcess already set
        LogfileReader reader = new(path, new EncodingOptions(), true, 40, 50, new MultiFileOptions(), PluginRegistry.PluginRegistry.Instance, 500);
        reader.PreProcessColumnizer = csvColumnizer;
        reader.ReadFiles();

        Assert.That(reader.LineCount, Is.EqualTo(1), $"After read with PreProcess, header dropped, 1 data line. Got {reader.LineCount}");

        var line = reader.GetLogLineMemory(0);
        Assert.That(line, Is.Not.Null, "First visible line should not be null");
        Assert.That(line.FullLine.IsEmpty, Is.False, "First visible line should not be empty");
        Assert.That(line.FullLine.ToString(), Does.Contain("2021-12-12"), "Should be the data line");

        // Simulate GUI calling Selected() (normally done in SetColumnizerInternal)
        var callbackMock = new Mock<ILogLineMemoryColumnizerCallback>();
        _ = callbackMock.Setup(c => c.GetLogLineMemory(0)).Returns(reader.GetLogLineMemory(0));
        csvColumnizer.Selected(callbackMock.Object);

        // Verify CsvColumnizer state after Selected()
        Assert.That(csvColumnizer.GetColumnCount(), Is.EqualTo(3), "Should have 3 columns (Date, Level, Message)");
        var names = csvColumnizer.GetColumnNames();
        Assert.That(names[0], Is.EqualTo("Date"));
        Assert.That(names[1], Is.EqualTo("Level"));
        Assert.That(names[2], Is.EqualTo("Message"));
    }

    [Test]
    public void LogfileReader_SemicolonCsv_StartMonitoring_LoadsCorrectly ()
    {
        // Test the actual StartMonitoring flow (async, like the GUI)
        var path = Path.Join(AppDomain.CurrentDomain.BaseDirectory, @".\TestData\semicolon.csv");

        CsvColumnizer.CsvColumnizer csvColumnizer = new();

        using ManualResetEventSlim loadingDone = new(false);

        LogfileReader reader = new(path, new EncodingOptions(), true, 40, 50, new MultiFileOptions(), PluginRegistry.PluginRegistry.Instance, 500);
        reader.PreProcessColumnizer = csvColumnizer;
        reader.LoadingFinished += (_, _) => loadingDone.Set();
        reader.StartMonitoring();

        Assert.That(loadingDone.Wait(TimeSpan.FromSeconds(5)), Is.True, "Loading should finish within 5 seconds");

        Assert.That(reader.LineCount, Is.EqualTo(1), $"Header dropped, 1 data line expected. Got {reader.LineCount}");

        var line = reader.GetLogLineMemory(0);
        Assert.That(line, Is.Not.Null);
        Assert.That(line.FullLine.ToString(), Does.Contain("2021-12-12"));

        // Simulate GUI calling Selected()
        var callbackMock = new Mock<ILogLineMemoryColumnizerCallback>();
        _ = callbackMock.Setup(c => c.GetLogLineMemory(0)).Returns(reader.GetLogLineMemory(0));
        csvColumnizer.Selected(callbackMock.Object);

        // CsvColumnizer should have valid state
        Assert.That(csvColumnizer.GetColumnCount(), Is.EqualTo(3));

        reader.StopMonitoring();
    }

    [Test]
    public void LogfileReader_CsvTest01_StartMonitoring_LoadsCorrectly ()
    {
        // CsvTest_01.csv: CR line endings, comma delimiter, 31 lines
        var path = Path.Join(AppDomain.CurrentDomain.BaseDirectory, @".\TestData\CsvTest_01.csv");

        CsvColumnizer.CsvColumnizer csvColumnizer = new();

        using ManualResetEventSlim loadingDone = new(false);

        LogfileReader reader = new(path, new EncodingOptions(), true, 40, 50, new MultiFileOptions(), PluginRegistry.PluginRegistry.Instance, 500);
        reader.PreProcessColumnizer = csvColumnizer;
        reader.LoadingFinished += (_, _) => loadingDone.Set();
        reader.StartMonitoring();

        Assert.That(loadingDone.Wait(TimeSpan.FromSeconds(5)), Is.True, "Loading should finish within 5 seconds");

        // CsvTest_01.csv uses comma delimiter but default config uses semicolon.
        // PreProcessLine still drops line 0 (regardless of delimiter match).
        Assert.That(reader.LineCount, Is.EqualTo(30), $"Header dropped, 30 data lines expected. Got {reader.LineCount}");

        // Verify _firstLine survived allocator block recycling (the CsvLogLine fix)
        var callbackMock = new Mock<ILogLineMemoryColumnizerCallback>();
        _ = callbackMock.Setup(c => c.GetLogLineMemory(0)).Returns(reader.GetLogLineMemory(0));
        csvColumnizer.Selected(callbackMock.Object);

        // With auto-detection, comma delimiter should be detected, giving 18 columns
        Assert.That(csvColumnizer.GetColumnCount(), Is.EqualTo(18), $"Should have 18 columns (auto-detected comma delimiter). Got {csvColumnizer.GetColumnCount()}");
        var names = csvColumnizer.GetColumnNames();
        Assert.That(names[0], Is.EqualTo("policyID"), "First column should be policyID");

        reader.StopMonitoring();
    }

    [Test]
    public void LogfileReader_TabCsv_StartMonitoring_LoadsCorrectly ()
    {
        var path = Path.Join(AppDomain.CurrentDomain.BaseDirectory, @".\TestData\tab.csv");

        CsvColumnizer.CsvColumnizer csvColumnizer = new();

        using ManualResetEventSlim loadingDone = new(false);

        LogfileReader reader = new(path, new EncodingOptions(), true, 40, 50, new MultiFileOptions(), PluginRegistry.PluginRegistry.Instance, 500);
        reader.PreProcessColumnizer = csvColumnizer;
        reader.LoadingFinished += (_, _) => loadingDone.Set();
        reader.StartMonitoring();

        Assert.That(loadingDone.Wait(TimeSpan.FromSeconds(5)), Is.True);

        // tab.csv: header + 1 data line, header dropped
        Assert.That(reader.LineCount, Is.EqualTo(1), $"Header dropped, 1 data line expected. Got {reader.LineCount}");

        reader.StopMonitoring();
    }

    [Test]
    public void LogfileReader_CommaCsv_StartMonitoring_LoadsCorrectly ()
    {
        var path = Path.Join(AppDomain.CurrentDomain.BaseDirectory, @".\TestData\comma.csv");

        CsvColumnizer.CsvColumnizer csvColumnizer = new();

        using ManualResetEventSlim loadingDone = new(false);

        LogfileReader reader = new(path, new EncodingOptions(), true, 40, 50, new MultiFileOptions(), PluginRegistry.PluginRegistry.Instance, 500);
        reader.PreProcessColumnizer = csvColumnizer;
        reader.LoadingFinished += (_, _) => loadingDone.Set();
        reader.StartMonitoring();

        Assert.That(loadingDone.Wait(TimeSpan.FromSeconds(5)), Is.True, "Loading should finish within 5 seconds");

        // comma.csv: header + 1 data line, comma delimiter auto-detected
        Assert.That(reader.LineCount, Is.EqualTo(1), $"Header dropped, 1 data line expected. Got {reader.LineCount}");

        var line = reader.GetLogLineMemory(0);
        Assert.That(line, Is.Not.Null);
        Assert.That(line.FullLine.ToString(), Does.Contain("comma file"));

        // Simulate GUI calling Selected()
        var callbackMock = new Mock<ILogLineMemoryColumnizerCallback>();
        _ = callbackMock.Setup(c => c.GetLogLineMemory(0)).Returns(reader.GetLogLineMemory(0));
        csvColumnizer.Selected(callbackMock.Object);

        Assert.That(csvColumnizer.GetColumnCount(), Is.EqualTo(3), "Should detect 3 columns with comma delimiter");
        var names = csvColumnizer.GetColumnNames();
        Assert.That(names[0], Is.EqualTo("Date"));
        Assert.That(names[1], Is.EqualTo("Level"));
        Assert.That(names[2], Is.EqualTo("Message"));

        // Simulate GUI calling SplitLine on the data line (what the DataGridView does)
        var splitResult = csvColumnizer.SplitLine(callbackMock.Object, line);
        Assert.That(splitResult, Is.Not.Null, "SplitLine should not return null");
        Assert.That(splitResult.ColumnValues.Length, Is.EqualTo(3), $"SplitLine should return 3 columns, got {splitResult.ColumnValues.Length}");
        Assert.That(splitResult.ColumnValues[0].FullValue.ToString(), Is.EqualTo("2021-01-01"), $"Column 0 should be '2021-01-01', got '{splitResult.ColumnValues[0].FullValue}'");
        Assert.That(splitResult.ColumnValues[1].FullValue.ToString(), Is.EqualTo("Error"), $"Column 1 should be 'Error', got '{splitResult.ColumnValues[1].FullValue}'");
        Assert.That(splitResult.ColumnValues[2].FullValue.ToString(), Is.EqualTo("comma file"), $"Column 2 should be 'comma file', got '{splitResult.ColumnValues[2].FullValue}'");

        reader.StopMonitoring();
    }

    [Test]
    public void LogfileReader_SemicolonCsv_SplitLine_ReturnsCorrectValues ()
    {
        var path = Path.Join(AppDomain.CurrentDomain.BaseDirectory, @".\TestData\semicolon.csv");

        CsvColumnizer.CsvColumnizer csvColumnizer = new();

        using ManualResetEventSlim loadingDone = new(false);

        LogfileReader reader = new(path, new EncodingOptions(), true, 40, 50, new MultiFileOptions(), PluginRegistry.PluginRegistry.Instance, 500);
        reader.PreProcessColumnizer = csvColumnizer;
        reader.LoadingFinished += (_, _) => loadingDone.Set();
        reader.StartMonitoring();

        Assert.That(loadingDone.Wait(TimeSpan.FromSeconds(5)), Is.True);
        Assert.That(reader.LineCount, Is.EqualTo(1));

        var line = reader.GetLogLineMemory(0);
        Assert.That(line, Is.Not.Null);
        Assert.That(line.FullLine.ToString(), Does.Contain("2021-12-12"));

        var callbackMock = new Mock<ILogLineMemoryColumnizerCallback>();
        _ = callbackMock.Setup(c => c.GetLogLineMemory(0)).Returns(line);
        csvColumnizer.Selected(callbackMock.Object);

        Assert.That(csvColumnizer.GetColumnCount(), Is.EqualTo(3));

        // Call SplitLine - this is what the GUI grid does to render cells
        var splitResult = csvColumnizer.SplitLine(callbackMock.Object, line);
        Assert.That(splitResult, Is.Not.Null);
        Assert.That(splitResult.ColumnValues.Length, Is.EqualTo(3), $"Expected 3 columns, got {splitResult.ColumnValues.Length}");
        Assert.That(splitResult.ColumnValues[0].FullValue.ToString(), Is.EqualTo("2021-12-12"));
        Assert.That(splitResult.ColumnValues[1].FullValue.ToString(), Is.EqualTo("TRACE"));
        Assert.That(splitResult.ColumnValues[2].FullValue.ToString(), Is.EqualTo("semicolon file "));

        reader.StopMonitoring();
    }

    /// <summary>
    /// Simulates the exact GUI Reload flow:
    /// 1. First load happens WITHOUT PreProcessColumnizer (normal read)
    /// 2. Then the CsvColumnizer is assigned and Reload triggers a re-read with PreProcess active
    /// This is the "header + 1 data line" scenario the user reports as broken.
    /// </summary>
    [Test]
    public void LogfileReader_CommaCsv_ReloadWithPreProcess_DataLineNotEmpty ()
    {
        var path = Path.Join(AppDomain.CurrentDomain.BaseDirectory, @".\TestData\comma.csv");

        // Step 1: Initial load WITHOUT PreProcessColumnizer (like GUI first load)
        CsvColumnizer.CsvColumnizer csvColumnizer = new();

        using ManualResetEventSlim loadingDone = new(false);

        LogfileReader reader = new(path, new EncodingOptions(), true, 40, 50, new MultiFileOptions(), PluginRegistry.PluginRegistry.Instance, 500);
        // NO PreProcessColumnizer set initially
        reader.LoadingFinished += (_, _) => loadingDone.Set();
        reader.StartMonitoring();

        Assert.That(loadingDone.Wait(TimeSpan.FromSeconds(5)), Is.True);
        // Without PreProcess, both lines are visible (header + data)
        Assert.That(reader.LineCount, Is.EqualTo(2), $"Without PreProcess, should see 2 lines. Got {reader.LineCount}");

        // Step 2: Simulate GUI Reload - GUI creates a NEW LogfileReader with PreProcess already set
        // (Reload() → LoadFile() creates a fresh LogfileReader, assigns PreProcess, then StartMonitoring)
        reader.StopMonitoring();

        using ManualResetEventSlim reloadDone = new(false);
        LogfileReader reader2 = new(path, new EncodingOptions(), true, 40, 50, new MultiFileOptions(), PluginRegistry.PluginRegistry.Instance, 500);
        reader2.PreProcessColumnizer = csvColumnizer;
        reader2.LoadingFinished += (_, _) => reloadDone.Set();
        reader2.StartMonitoring();

        Assert.That(reloadDone.Wait(TimeSpan.FromSeconds(5)), Is.True, "Reload should finish within 5 seconds");

        // Diagnostics
        var bufferCount = reader2.BufferIndex.BufferCount;
        Assert.That(bufferCount, Is.GreaterThan(0), "BufferIndex should have at least 1 buffer after ReadFiles");

        // After reload with PreProcess, header is dropped
        Assert.That(reader2.LineCount, Is.EqualTo(1), $"After reload with PreProcess, header dropped, 1 data line. Got {reader2.LineCount}. BufferCount={bufferCount}");

        var line = reader2.GetLogLineMemory(0);
        Assert.That(line, Is.Not.Null, "Data line should not be null after reload");
        Assert.That(line.FullLine.IsEmpty, Is.False, "Data line content should NOT be empty after reload");
        Assert.That(line.FullLine.ToString(), Does.Contain("comma file"), $"Data line should contain 'comma file', got: '{line.FullLine}'");

        // Step 3: Simulate GUI calling Selected + SplitLine
        var callbackMock = new Mock<ILogLineMemoryColumnizerCallback>();
        _ = callbackMock.Setup(c => c.GetLogLineMemory(0)).Returns(reader2.GetLogLineMemory(0));
        csvColumnizer.Selected(callbackMock.Object);

        Assert.That(csvColumnizer.GetColumnCount(), Is.EqualTo(3));

        var splitResult = csvColumnizer.SplitLine(callbackMock.Object, line);
        Assert.That(splitResult.ColumnValues.Length, Is.EqualTo(3));
        Assert.That(splitResult.ColumnValues[0].FullValue.ToString(), Is.EqualTo("2021-01-01"));
        Assert.That(splitResult.ColumnValues[1].FullValue.ToString(), Is.EqualTo("Error"));
        Assert.That(splitResult.ColumnValues[2].FullValue.ToString(), Is.EqualTo("comma file"));

        reader2.StopMonitoring();
    }

    /// <summary>
    /// Tests the exact GUI scenario: a single file opened with multiFile false, with a PreProcess
    /// columnizer that drops the header line.
    /// </summary>
    [Test]
    public void LogfileReader_CommaCsv_SingleFile_WithPreProcess_DataLineNotEmpty ()
    {
        var path = Path.Join(AppDomain.CurrentDomain.BaseDirectory, @".\TestData\comma.csv");

        CsvColumnizer.CsvColumnizer csvColumnizer = new();

        using ManualResetEventSlim loadingDone = new(false);

        // multiFile=FALSE, like the real GUI
        LogfileReader reader = new(path, new EncodingOptions(), false, 40, 50, new MultiFileOptions(), PluginRegistry.PluginRegistry.Instance, 500);
        reader.PreProcessColumnizer = csvColumnizer;
        reader.LoadingFinished += (_, _) => loadingDone.Set();
        reader.StartMonitoring();

        Assert.That(loadingDone.Wait(TimeSpan.FromSeconds(5)), Is.True);

        // Header dropped, 1 data line
        Assert.That(reader.LineCount, Is.EqualTo(1), $"Expected 1 data line after header drop. Got {reader.LineCount}");

        var line = reader.GetLogLineMemory(0);
        Assert.That(line, Is.Not.Null, "Line 0 should not be null");
        Assert.That(line.FullLine.IsEmpty, Is.False, "Line 0 should not be empty");
        // This is the critical assertion: line 0 should be the DATA line, not the header
        Assert.That(line.FullLine.ToString(), Does.Contain("comma file"),
            $"Line 0 should be data line containing 'comma file', got: '{line.FullLine}'");
        Assert.That(line.FullLine.ToString(), Does.Not.Contain("Date"),
            $"Line 0 should NOT be the header. Got: '{line.FullLine}'");

        reader.StopMonitoring();
    }

    /// <summary>
    /// Tests a CSV file without trailing newline (header + 1 data line).
    /// Creates a temp file to control exact byte content.
    /// </summary>
    [Test]
    public void LogfileReader_CsvNoTrailingNewline_HeaderDropped_DataLineVisible ()
    {
        // Create temp file: header + 1 data line, NO trailing newline
        var tempFile = Path.GetTempFileName();
        try
        {
            File.WriteAllText(tempFile, "Name,Age,City\r\nAlice,30,Berlin");

            CsvColumnizer.CsvColumnizer csvColumnizer = new();

            LogfileReader reader = new(tempFile, new EncodingOptions(), true, 40, 50, new MultiFileOptions(), PluginRegistry.PluginRegistry.Instance, 500);
            reader.PreProcessColumnizer = csvColumnizer;
            reader.ReadFiles();

            Assert.That(reader.LineCount, Is.EqualTo(1), $"Header dropped, 1 data line expected. Got {reader.LineCount}");

            var line = reader.GetLogLineMemory(0);
            Assert.That(line, Is.Not.Null, "Data line should not be null");
            Assert.That(line.FullLine.IsEmpty, Is.False, "Data line should not be empty");
            Assert.That(line.FullLine.ToString(), Is.EqualTo("Alice,30,Berlin"), $"Got: '{line.FullLine}'");
        }
        finally
        {
            File.Delete(tempFile);
        }
    }

    /// <summary>
    /// Tests a CSV file WITH trailing newline (header + 1 data line + trailing CRLF).
    /// This is the exact scenario described: 3 ReadLineMemory calls where 1st drops header.
    /// </summary>
    [Test]
    public void LogfileReader_CsvWithTrailingNewline_HeaderDropped_DataLineVisible ()
    {
        // Create temp file: header + 1 data line + trailing CRLF
        var tempFile = Path.GetTempFileName();
        try
        {
            File.WriteAllText(tempFile, "Name,Age,City\r\nAlice,30,Berlin\r\n");

            CsvColumnizer.CsvColumnizer csvColumnizer = new();

            LogfileReader reader = new(tempFile, new EncodingOptions(), true, 40, 50, new MultiFileOptions(), PluginRegistry.PluginRegistry.Instance, 500);
            reader.PreProcessColumnizer = csvColumnizer;
            reader.ReadFiles();

            Assert.That(reader.LineCount, Is.EqualTo(1), $"Header dropped, 1 data line expected. Got {reader.LineCount}");

            var line = reader.GetLogLineMemory(0);
            Assert.That(line, Is.Not.Null, "Data line should not be null");
            Assert.That(line.FullLine.IsEmpty, Is.False, "Data line should not be empty");
            Assert.That(line.FullLine.ToString(), Is.EqualTo("Alice,30,Berlin"), $"Got: '{line.FullLine}'");
        }
        finally
        {
            File.Delete(tempFile);
        }
    }

    #endregion
}