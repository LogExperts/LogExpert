using System.Runtime.Versioning;

using LogExpert.Core.Config;
using LogExpert.Core.Entities;
using LogExpert.Core.EventArguments;
using LogExpert.Core.Interfaces;
using LogExpert.UI.Controls.LogWindow;
using LogExpert.UI.Interface;

using Moq;

using NUnit.Framework;

namespace LogExpert.UI.Tests.Controls;

[TestFixture]
[Apartment(ApartmentState.STA)]
[SupportedOSPlatform("windows")]
public class LogWindowLoadProgressTests
{
    private WinFormsSynchronizationScope _synchronization;

    [SetUp]
    public void SetUp () => _synchronization = new WinFormsSynchronizationScope();

    [TearDown]
    public void TearDown () => _synchronization.Dispose();

    // The progress bar counts in int, a file size does not fit from 2 GB on.
    [TestCase(1_000, 4_000)]
    [TestCase(1_500_000_000, 2_000_000_000)]
    [TestCase(1_250_000_000, 2_500_000_000)]
    [TestCase(2_400_000_000, 2_500_000_000)]
    [TestCase(30_000_000_000, 40_000_000_000)]
    public void UpdateProgress_ShowsTheLoadedShareOfAnyFileSize (long readPosition, long fileSize)
    {
        using var window = CreateWindow();
        ProgressEventArgs? shown = null;
        window.ProgressBarUpdate += (_, args) => shown = args;

        window.UpdateProgress(new LoadFileEventArgs("test.log", readPosition, false, fileSize, false));

        Assert.That(shown, Is.Not.Null);
        Assert.Multiple(() =>
        {
            Assert.That(shown!.MaxValue, Is.Positive);
            Assert.That(shown.Value, Is.InRange(shown.MinValue, shown.MaxValue));
            Assert.That((double)shown.Value / shown.MaxValue, Is.EqualTo((double)readPosition / fileSize).Within(0.001));
        });
    }

    private static LogWindow CreateWindow ()
    {
        var coordinator = new Mock<ILogWindowCoordinator>();
        _ = coordinator.Setup(c => c.ResolveHighlightGroup(It.IsAny<string?>(), It.IsAny<string?>())).Returns(new HighlightGroup());
        _ = coordinator.Setup(c => c.SearchParams).Returns(new SearchParams());
        var configManager = new Mock<IConfigManager>();
        _ = configManager.Setup(manager => manager.Settings).Returns(new Settings());
        var registry = new Mock<IPluginRegistry>();
        _ = registry.Setup(r => r.RegisteredColumnizers).Returns([new DefaultLogfileColumnizer()]);

        return new LogWindow(coordinator.Object, "test.log", true, false, configManager.Object, registry.Object);
    }
}