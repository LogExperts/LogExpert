using LogExpert.Core.Classes.Highlight;
using LogExpert.Core.Config;
using LogExpert.Core.Entities;
using LogExpert.Core.Interfaces;
using LogExpert.Dialogs;
using LogExpert.UI.Controls.LogTabWindow;

using Moq;

using NUnit.Framework;

namespace LogExpert.UI.Tests.Dialogs;

[TestFixture]
[Apartment(ApartmentState.STA)]
[NonParallelizable]
public class SettingsDialogHighlightMaskTests
{
    private string _directory = null!;
    private Settings _settings = null!;
    private Mock<IConfigManager> _config = null!;
    private LogTabWindow? _window;

    [SetUp]
    public void SetUp ()
    {
        _directory = Path.Join(Path.GetTempPath(), "LogExpertHighlightMaskTests", Guid.NewGuid().ToString("N"));
        _ = Directory.CreateDirectory(_directory);
        _settings = new Settings();
        _settings.Preferences.MultiFileOptions = new MultiFileOptions();
        _settings.Preferences.OpenLastFiles = false;
        _settings.Preferences.SaveSessions = false;
        _settings.Preferences.HighlightGroupList = [new HighlightGroup { GroupName = "A" }, new HighlightGroup { GroupName = "B" }];
        _config = new Mock<IConfigManager>();
        _ = _config.Setup(config => config.Settings).Returns(_settings);
        _ = _config.Setup(config => config.ActiveConfigDir).Returns(_directory);
        _ = _config.Setup(config => config.ActiveSessionDir).Returns(_directory);
        _ = PluginRegistry.PluginRegistry.Create(_directory, 50);
        _window = new LogTabWindow([], 1, false, _config.Object) { ShowInTaskbar = false, Opacity = 0 };
    }

    [TearDown]
    public void TearDown ()
    {
        _window?.Dispose();
        _window = null;
        Directory.Delete(_directory, true);
    }

    [Test]
    public void EachRow_ShowsTheGroupSavedForItsMask ()
    {
        var preferences = PreferencesWithMasks(("*.a", "A"), ("*.b", "B"), ("*.c", "B"));

        using var dialog = OpenDialog(preferences);

        Assert.That(GroupsInGrid(dialog), Is.EqualTo(new[] { "A", "B", "B" }));
    }

    [Test]
    public void OpeningAndConfirming_KeepsTheGroupOfEveryMask ()
    {
        var preferences = PreferencesWithMasks(("*.a", "A"), ("*.b", "B"), ("*.c", "B"));

        using var dialog = OpenDialog(preferences);
        dialog.Controls.Find("buttonOk", true).Cast<Button>().Single().PerformClick();

        Assert.That(preferences.HighlightMaskList.Select(m => (m.Mask, m.HighlightGroupName)),
            Is.EqualTo(new[] { ("*.a", "A"), ("*.b", "B"), ("*.c", "B") }));
    }

    [Test]
    public void MaskWhoseGroupNoLongerExists_ShowsTheFirstGroupWithoutADataError ()
    {
        var preferences = PreferencesWithMasks(("*.a", "Deleted"), ("*.b", "B"));
        var dataErrors = 0;

        using var dialog = new SettingsDialog(preferences, _window!, 0, _config.Object);
        Grid(dialog).DataError += (_, e) =>
        {
            dataErrors++;
            e.ThrowException = false;
        };
        dialog.Show();

        Assert.Multiple(() =>
        {
            Assert.That(GroupsInGrid(dialog), Is.EqualTo(new[] { "A", "B" }));
            Assert.That(dataErrors, Is.Zero);
        });
    }

    private static Preferences PreferencesWithMasks (params (string Mask, string Group)[] masks)
    {
        var preferences = new Preferences { MultiFileOptions = new MultiFileOptions() };
        preferences.HighlightMaskList.AddRange(masks.Select(m => new HighlightMaskEntry { Mask = m.Mask, HighlightGroupName = m.Group }));
        return preferences;
    }

    private SettingsDialog OpenDialog (Preferences preferences)
    {
        var dialog = new SettingsDialog(preferences, _window!, 0, _config.Object);
        dialog.Show();
        return dialog;
    }

    private static DataGridView Grid (SettingsDialog dialog) =>
        dialog.Controls.Find("dataGridViewHighlightMask", true).Cast<DataGridView>().Single();

    private static List<string?> GroupsInGrid (SettingsDialog dialog) =>
        [.. Grid(dialog).Rows.Cast<DataGridViewRow>().Where(r => !r.IsNewRow).Select(r => (string?)r.Cells[1].Value)];
}