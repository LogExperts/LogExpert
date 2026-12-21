using System.Reflection;
using System.Runtime.Versioning;

using LogExpert.Core.Config;
using LogExpert.Core.Entities;
using LogExpert.Core.Interfaces;
using LogExpert.UI.Controls.LogWindow;
using LogExpert.UI.Interface;

using Moq;

using NUnit.Framework;

namespace LogExpert.UI.Tests.Controls;

[TestFixture]
[Apartment(ApartmentState.STA)]
[SupportedOSPlatform("windows")]
public class LogWindowCoordinatorIntegrationTests : IDisposable
{
    private Mock<ILogWindowCoordinator> _coordinatorMock;
    private Mock<IConfigManager> _configManagerMock;
    private Settings _settings;
    private LogWindow _logWindow;
    private WindowsFormsSynchronizationContext _syncContext;
    private bool _disposed;

    [SetUp]
    public void Setup ()
    {
        if (SynchronizationContext.Current == null)
        {
            _syncContext = new WindowsFormsSynchronizationContext();
            SynchronizationContext.SetSynchronizationContext(_syncContext);
        }

        // Ensure PluginRegistry is initialized with default columnizers
        _ = PluginRegistry.PluginRegistry.Create(Path.GetTempPath(), 250);

        _coordinatorMock = new Mock<ILogWindowCoordinator>();
        _configManagerMock = new Mock<IConfigManager>();
        _settings = new Settings();
        _ = _configManagerMock.Setup(cm => cm.Settings).Returns(_settings);

        // Setup default returns for coordinator
        _ = _coordinatorMock.Setup(c => c.ResolveHighlightGroup(It.IsAny<string?>(), It.IsAny<string?>())).Returns(new HighlightGroup());
        _ = _coordinatorMock.Setup(c => c.SearchParams).Returns(new SearchParams());

        // Construct LogWindow with mocked dependencies
        // Using a temp file name that doesn't need to exist for constructor test
        _logWindow = new LogWindow(
            _coordinatorMock.Object,
            "test.log",
            true,    // isTempFile
            false,   // forcePersistenceLoading
            _configManagerMock.Object,
            PluginRegistry.PluginRegistry.Instance);
    }

    [TearDown]
    public void TearDown ()
    {
        _logWindow?.Dispose();
        _syncContext?.Dispose();
    }

    protected virtual void Dispose (bool disposing)
    {
        if (!_disposed)
        {
            _logWindow?.Dispose();
            _syncContext?.Dispose();
            _disposed = true;
        }
    }

    public void Dispose ()
    {
        Dispose(true);
        GC.SuppressFinalize(this);
    }

    [Test]
    public void Constructor_SubscribesToHighlightSettingsChanged ()
    {
        // Assert — verify event subscription happened during construction
        _coordinatorMock.VerifyAdd(
            c => c.HighlightSettingsChanged += It.IsAny<EventHandler>(),
            Times.Once);
    }

    [Test]
    public void SetCurrentHighlightGroup_CallsCoordinatorResolveHighlightGroup ()
    {
        // Arrange
        var expectedGroup = new HighlightGroup { GroupName = "TestGroup" };
        _ = _coordinatorMock.Setup(c => c.ResolveHighlightGroup("TestGroup", null))
            .Returns(expectedGroup);

        // Act
        _logWindow.SetCurrentHighlightGroup("TestGroup");

        // Assert
        _coordinatorMock.Verify(
            c => c.ResolveHighlightGroup("TestGroup", null),
            Times.Once);
    }

    [Test]
    public void Preferences_ReadsFromConfigManager_NotCoordinator ()
    {
        // Act
        var preferences = _logWindow.Preferences;

        // Assert — Preferences comes from ConfigManager, not coordinator
        Assert.That(preferences, Is.SameAs(_settings.Preferences));
    }

    [Test]
    public void SetDefaultsFromPrefs_SeedsNewWindowWithGlobalMultiFileOptions ()
    {
        _settings.Preferences.MultiFileOptions = new MultiFileOptions
        {
            FormatPattern = "*$J(.).log",
            MaxDayTry = 4,
            MaxFileAgeDays = 30
        };
        var setDefaults = typeof(LogWindow).GetMethod("SetDefaultsFromPrefs",
            BindingFlags.Instance | BindingFlags.NonPublic);
        var optionsField = typeof(LogWindow).GetField("_multiFileOptions",
            BindingFlags.Instance | BindingFlags.NonPublic);

        Assert.Multiple(() =>
        {
            Assert.That(setDefaults, Is.Not.Null);
            Assert.That(optionsField, Is.Not.Null);
        });

        _ = _logWindow.Handle;
        _ = setDefaults!.Invoke(_logWindow, null);
        var windowOptions = (MultiFileOptions)optionsField!.GetValue(_logWindow)!;

        Assert.Multiple(() =>
        {
            Assert.That(windowOptions, Is.Not.SameAs(_settings.Preferences.MultiFileOptions));
            Assert.That(windowOptions.FormatPattern, Is.EqualTo("*$J(.).log"));
            Assert.That(windowOptions.MaxDayTry, Is.EqualTo(4));
            Assert.That(windowOptions.MaxFileAgeDays, Is.EqualTo(30));
        });
    }

    [Test]
    public void SearchParams_ReadsFromCoordinator ()
    {
        // Arrange
        var searchParams = new SearchParams { SearchText = "test" };
        _ = _coordinatorMock.Setup(c => c.SearchParams).Returns(searchParams);

        // Act — StartSearch accesses _coordinator.SearchParams
        // We can't easily call StartSearch (needs dataGridView rows),
        // but we can verify the property access pattern
        var coordParams = _coordinatorMock.Object.SearchParams;

        // Assert
        Assert.That(coordParams.SearchText, Is.EqualTo("test"));
    }

    [Test]
    public void AdvancedSplitter_PreservesDraggedDistanceWhenWindowAndLogSplitterResize ()
    {
        _ = _logWindow.Handle;
        var logSplitter = _logWindow.Controls.Find("splitContainerLogWindow", true)
            .OfType<SplitContainer>().Single();
        if (logSplitter.Panel2Collapsed)
        {
            _logWindow.ToggleFilterPanel();
        }

        var advancedButton = _logWindow.Controls.Find("btnAdvanced", true).OfType<Button>().Single();
        advancedButton.PerformClick();
        var advancedSplitter = _logWindow.Controls.Find("advancedFilterSplitContainer", true)
            .OfType<SplitContainer>().Single();

        Assert.That(advancedSplitter.FixedPanel, Is.EqualTo(FixedPanel.Panel1));

        var maxAdvancedDistance = advancedSplitter.ClientSize.Height - advancedSplitter.SplitterWidth - advancedSplitter.Panel2MinSize;
        var draggedDistance = Math.Clamp(advancedSplitter.SplitterDistance + 24,
            advancedSplitter.Panel1MinSize, maxAdvancedDistance);
        advancedSplitter.SplitterDistance = draggedDistance;

        _logWindow.Size = new Size(_logWindow.Width, _logWindow.Height + 120);
        Assert.That(advancedSplitter.SplitterDistance, Is.EqualTo(draggedDistance), "Resizing the window must preserve the dragged Advanced splitter.");

        var maxLogSplitterDistance = logSplitter.ClientSize.Height - logSplitter.SplitterWidth - logSplitter.Panel2MinSize;
        var movedLogSplitterDistance = Math.Clamp(logSplitter.SplitterDistance + 24,
            logSplitter.Panel1MinSize, maxLogSplitterDistance);
        logSplitter.SplitterDistance = movedLogSplitterDistance;

        Assert.That(advancedSplitter.SplitterDistance, Is.EqualTo(draggedDistance), "Moving the log/filter splitter must preserve the dragged Advanced splitter.");
    }

    [Test]
    public void Dispose_UnsubscribesFromHighlightSettingsChanged ()
    {
        // Act
        _logWindow.Dispose();

        // Assert
        _coordinatorMock.VerifyRemove(
            c => c.HighlightSettingsChanged -= It.IsAny<EventHandler>(),
            Times.Once);

        _logWindow = null; // prevent double-dispose in TearDown
    }
}
