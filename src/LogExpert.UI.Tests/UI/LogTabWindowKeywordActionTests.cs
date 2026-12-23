using System.Reflection;
using System.Runtime.Versioning;

using ColumnizerLib;

using LogExpert.Core.Config;
using LogExpert.Core.Interfaces;
using LogExpert.PluginRegistry;
using LogExpert.UI.Controls.LogTabWindow;

using Moq;

using NUnit.Framework;

namespace LogExpert.UI.Tests.UI;

[TestFixture]
[Apartment(ApartmentState.STA)]
[NonParallelizable]
[SupportedOSPlatform("windows")]
public class LogTabWindowKeywordActionTests
{
    // Highlight rules look for their action by name. Nobody has to open a dialog first.
    [Test]
    public void Constructor_LoadsTheKeywordActions ()
    {
        using var synchronization = new WinFormsSynchronizationScope();
        var registry = PluginRegistry.PluginRegistry.Create(Path.GetTempPath(), 250);
        var notLoadedYet = (List<LazyPluginLoader<IKeywordAction>>)typeof(PluginRegistry.PluginRegistry).GetField("_lazyKeywordActions", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(registry)!;
        notLoadedYet.Add(new LazyPluginLoader<IKeywordAction>(typeof(KeywordAction).Assembly.Location, null));
        var config = new Mock<IConfigManager>();
        _ = config.Setup(manager => manager.Settings).Returns(new Settings());

        using var window = new LogTabWindow([], 1, false, config.Object);

        Assert.That(registry.FindKeywordActionPluginByName(nameof(KeywordAction)), Is.Not.Null);
    }

    internal sealed class KeywordAction : IKeywordAction
    {
        public void Execute (string keyword, string param, ILogExpertCallbackMemory callback, ILogLineMemoryColumnizer columnizer)
        {
        }

        public string GetName () => nameof(KeywordAction);

        public string GetDescription () => string.Empty;
    }
}