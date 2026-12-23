using System.Reflection;
using System.Reflection.Emit;

using ColumnizerLib;

using LogExpert.Core.Entities;

using NUnit.Framework;

namespace LogExpert.PluginRegistry.Tests;

[TestFixture]
[System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "CA1034:Nested types should not be visible", Justification = "Base classes of the generated plugins")]
public class PluginsInOneDllTests
{
    private static readonly Type _columnizer = typeof(DefaultLogfileColumnizer);
    private static readonly Type _menuEntry = typeof(MenuEntry);
    private static readonly Type _keywordAction = typeof(KeywordAction);
    private static readonly Type _fileSystem = typeof(FileSystemPlugin);

    private string _directory = null!;
    private string _previousDirectory = null!;

    [SetUp]
    public void SetUp ()
    {
        _directory = Path.Join(Path.GetTempPath(), "LogExpertTests", Guid.NewGuid().ToString());
        _ = Directory.CreateDirectory(_directory);

        // The test host has no plugins folder. LogExpert then looks for plugins in the current directory.
        _previousDirectory = Environment.CurrentDirectory;
        Environment.CurrentDirectory = _directory;
        ResetRegistry();
    }

    [TearDown]
    public void TearDown ()
    {
        ResetRegistry();
        Environment.CurrentDirectory = _previousDirectory;
        try
        {
            Directory.Delete(_directory, recursive: true);
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
        {
            // A loaded DLL stays locked until the test host ends.
        }
    }

    private static IEnumerable<TestCaseData> Dlls ()
    {
        yield return Dll("OneMenuEntry", _menuEntry);
        yield return Dll("TwoMenuEntries", _menuEntry, _menuEntry);
        yield return Dll("TwoKeywordActions", _keywordAction, _keywordAction);
        yield return Dll("TwoFileSystems", _fileSystem, _fileSystem);
        yield return Dll("MenuEntryAndKeywordAction", _menuEntry, _keywordAction);
        yield return Dll("TwoColumnizers", _columnizer, _columnizer);
        yield return Dll("ColumnizerAndMenuEntry", _columnizer, _menuEntry);
        yield return Dll("TwoOfEach", _columnizer, _columnizer, _menuEntry, _menuEntry, _keywordAction, _keywordAction, _fileSystem, _fileSystem);

        static TestCaseData Dll (string name, params Type[] plugins) => new TestCaseData(name, plugins).SetArgDisplayNames(name);
    }

    [TestCaseSource(nameof(Dlls))]
    public void Create_LoadsEveryPluginOfTheDll (string name, Type[] plugins)
    {
        CreateDll(name, plugins);

        var registry = PluginRegistry.Create(_directory, 250);

        Assert.Multiple(() =>
        {
            AssertLoaded(registry.RegisteredColumnizers, _columnizer);
            AssertLoaded(registry.RegisteredContextMenuPlugins, _menuEntry);
            AssertLoaded(registry.RegisteredKeywordActions, _keywordAction);
            AssertLoaded(registry.RegisteredFileSystemPlugins, _fileSystem);
        });

        void AssertLoaded (IEnumerable<object> loaded, Type kind)
        {
            var expected = Enumerable.Range(0, plugins.Length).Where(i => plugins[i] == kind).Select(i => $"Plugin{i}");
            Assert.That(loaded.Select(plugin => plugin.GetType()).Where(type => type.Assembly.GetName().Name == name).Select(type => type.Name).ToList(), Is.EqualTo(expected.ToList()), kind.Name);
        }
    }

    [TestCase(typeof(KeywordActionThatFailsToInitialize))]
    [TestCase(typeof(KeywordActionWithoutAName))]
    public void RegisteredKeywordActions_OneFails_LoadsTheOthers (Type failing)
    {
        CreateDll($"{failing?.Name}AndAnother", failing!, _keywordAction);
        var registry = PluginRegistry.Create(_directory, 250);

        Assert.That(registry.RegisteredKeywordActions.Select(action => action.GetType().Name), Does.Contain("Plugin1"));
        Assert.That(registry.FindKeywordActionPluginByName("Plugin1"), Is.Not.Null);
    }

    // Plugin0 has a constructor whose parameter type is in a DLL that is not there.
    [Test]
    public void RegisteredKeywordActions_OneNeedsAMissingDll_LoadsTheOthers ()
    {
        var missing = new PersistedAssemblyBuilder(new AssemblyName("Missing"), typeof(object).Assembly).DefineDynamicModule("Missing").DefineType("MissingType", TypeAttributes.Public);
        CreateDll("NeedsAMissingDll", (type, i) =>
        {
            if (i == 0)
            {
                var constructor = type.DefineConstructor(MethodAttributes.Public, CallingConventions.Standard, [missing]).GetILGenerator();
                constructor.Emit(OpCodes.Ret);
            }
        }, _keywordAction, _keywordAction);

        var registry = PluginRegistry.Create(_directory, 250);

        Assert.That(registry.RegisteredKeywordActions.Select(action => action.GetType().Name), Does.Contain("Plugin1"));
    }

    private void CreateDll (string name, params Type[] plugins) => CreateDll(name, (_, _) => { }, plugins);

    private void CreateDll (string name, Action<TypeBuilder, int> extend, params Type[] plugins)
    {
        var assembly = new PersistedAssemblyBuilder(new AssemblyName(name), typeof(object).Assembly);
        var module = assembly.DefineDynamicModule(name);
        for (var i = 0; i < plugins.Length; i++)
        {
            var type = module.DefineType($"Plugin{i}", TypeAttributes.Public | TypeAttributes.Class, plugins[i]);
            _ = type.DefineDefaultConstructor(MethodAttributes.Public);
            extend(type, i);
            _ = type.CreateType();
        }

        var path = Path.Join(_directory, $"{name}.dll");
        assembly.Save(path);
        Assert.That(PluginValidator.AddTrustedPlugin(path, out var error), Is.True, error); // Release builds only load trusted plugins
    }

    private static void ResetRegistry ()
    {
        typeof(PluginRegistry).GetField("_instance", BindingFlags.Static | BindingFlags.NonPublic)!.SetValue(null, null);
    }

    public class MenuEntry : IContextMenuEntry
    {
        public string GetMenuText (int linesCount, ILogLineMemoryColumnizer columnizer, ILogLineMemory logline) => GetType().Name;

        public void MenuSelected (int linesCount, ILogLineMemoryColumnizer columnizer, ILogLineMemory logline)
        {
        }
    }

    public class KeywordAction : IKeywordAction
    {
        public void Execute (string keyword, string param, ILogExpertCallbackMemory callback, ILogLineMemoryColumnizer columnizer)
        {
        }

        public virtual string GetName () => GetType().Name;

        public string GetDescription () => string.Empty;
    }

    public class KeywordActionWithoutAName : KeywordAction
    {
        public override string GetName () => throw new InvalidOperationException();
    }

    public class KeywordActionThatFailsToInitialize : KeywordAction, IPluginLifecycle
    {
        public void Initialize (IPluginContext context) => throw new InvalidOperationException();

        public void Shutdown ()
        {
        }

        public void Reload ()
        {
        }
    }

    public class FileSystemPlugin : IFileSystemPlugin
    {
        public string Text => GetType().Name;

        public string Description => string.Empty;

        public bool CanHandleUri (string uriString) => false;

        public ILogFileInfo GetLogfileInfo (string uriString) => throw new NotSupportedException();
    }
}