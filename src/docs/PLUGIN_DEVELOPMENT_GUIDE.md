# LogExpert Plugin Development Guide

This guide is for LogExpert 1.51 and ColumnizerLib 2.0.0 or later. If you have a plugin for an older version, start with [Updating an older plugin](#updating-an-older-plugin).

1. [Plugin types](#plugin-types)
2. [Creating a columnizer](#creating-a-columnizer)
3. [Installing and trusting the plugin](#installing-and-trusting-the-plugin)
4. [Testing](#testing)
5. [Manifest](#manifest)
6. [Optional features of a columnizer](#optional-features-of-a-columnizer)
7. [Context menu entries and keyword actions](#context-menu-entries-and-keyword-actions)
8. [Updating an older plugin](#updating-an-older-plugin)
9. [Troubleshooting](#troubleshooting)

## Plugin types

A plugin is a .NET class library with a class that implements one of these interfaces:

| Interface | What it does |
|---|---|
| `ILogLineMemoryColumnizer` | Splits lines into columns |
| `IContextMenuEntry` | Adds an entry to the context menu of a log file |
| `IKeywordAction` | Runs when a highlight rule matches a new line |
| `IFileSystemPlugin` | Opens files that are not on a local or network drive |

The class needs a public constructor without parameters. A file system plugin can have one that takes an `IFileSystemCallback` instead.

**Use one DLL for each plugin.** Only columnizers can share one. LogExpert does not load other plugins from a DLL that contains a columnizer, and only the first of several context menu entries in a DLL.

## Creating a columnizer

You need the .NET 10 SDK. The example reads lines such as

```text
2026-01-15 10:30:00.123 | INFO | Application started
```

### 1. Create the project

```bash
dotnet new classlib -n MyCustomColumnizer -f net10.0
cd MyCustomColumnizer
```

Replace the content of `MyCustomColumnizer.csproj`:

```xml
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <TargetFramework>net10.0</TargetFramework>
    <ImplicitUsings>enable</ImplicitUsings>
  </PropertyGroup>

  <ItemGroup>
    <PackageReference Include="ColumnizerLib" Version="2.0.0" />
  </ItemGroup>
</Project>
```

### 2. Write the columnizer

Replace `Class1.cs` with `MyColumnizer.cs`:

```csharp
using System.Globalization;

using ColumnizerLib;

namespace MyCustomColumnizer;

public class MyColumnizer : ILogLineMemoryColumnizer
{
    private const string TimeFormat = "yyyy-MM-dd HH:mm:ss.fff";

    private int _timeOffset;

    public string GetName() => "My Custom Columnizer";

    public string GetCustomName() => GetName();

    public string GetDescription() => "Splits lines into timestamp, level and message";

    public int GetColumnCount() => 3;

    public string[] GetColumnNames() => ["Timestamp", "Level", "Message"];

    public IColumnizedLogLineMemory SplitLine(ILogLineMemoryColumnizerCallback callback, ILogLineMemory logLine)
    {
        var result = new ColumnizedLogLine { LogLine = logLine };
        var columns = Column.CreateColumns(GetColumnCount(), result);
        result.ColumnValues = columns;

        var text = logLine.FullLine;
        Span<Range> parts = stackalloc Range[3];
        if (text.Span.Split(parts, '|', StringSplitOptions.TrimEntries) < 3)
        {
            // Not in this format, for example a line of a stack trace.
            columns[2].FullValue = text;
            return result;
        }

        for (var i = 0; i < columns.Length; i++)
        {
            columns[i].FullValue = text[parts[i]];
        }

        // Show the time with the time shift of the user.
        var timestamp = GetTimestamp(callback, logLine);
        if (_timeOffset != 0 && timestamp != DateTime.MinValue)
        {
            columns[0].FullValue = timestamp.ToString(TimeFormat, CultureInfo.InvariantCulture).AsMemory();
        }

        return result;
    }

    public bool IsTimeshiftImplemented() => true;

    public void SetTimeOffset(int msecOffset) => _timeOffset = msecOffset;

    public int GetTimeOffset() => _timeOffset;

    public DateTime GetTimestamp(ILogLineMemoryColumnizerCallback callback, ILogLineMemory logLine)
    {
        var text = logLine.FullLine.Span;
        return text.Length >= TimeFormat.Length &&
               DateTime.TryParseExact(text[..TimeFormat.Length], TimeFormat, CultureInfo.InvariantCulture, DateTimeStyles.None, out var timestamp)
            ? timestamp.AddMilliseconds(_timeOffset)
            : DateTime.MinValue;
    }

    // Called when the user edits a cell. This columnizer ignores it.
    public void PushValue(ILogLineMemoryColumnizerCallback callback, int column, string value, string oldValue)
    {
    }

    public void PushValue(ILogLineMemoryColumnizerCallback callback, int column, string value, ReadOnlyMemory<char> oldValue)
    {
    }
}
```

- **Always return all columns**, also for lines that do not match. `Column.CreateColumns` fills them with empty text.
- **Timestamps:** return `DateTime.MinValue` for a line without a timestamp. Without timestamps, return `false` in `IsTimeshiftImplemented()`. Time sync and the time in the toolbar are then not available.
- **Speed:** `SplitLine` is called very often. Slice the `ReadOnlyMemory<char>` of the line instead of creating strings, and avoid slow regular expressions.
- **Errors:** do not throw for a line that you cannot read. Put it into one column, as above.

With a regular expression, take the positions of the groups:

```csharp
var match = _pattern.Match(logLine.FullLine.ToString());
if (match.Success)
{
    var level = match.Groups["level"];
    columns[1].FullValue = logLine.FullLine.Slice(level.Index, level.Length);
}
```

### 3. Build it

```bash
dotnet build -c Release
```

The plugin is `bin\Release\net10.0\MyCustomColumnizer.dll`.

**Other NuGet packages:** their DLLs have to be next to your plugin. Add `<CopyLocalLockFileAssemblies>true</CopyLocalLockFileAssemblies>` to the `PropertyGroup`, so that the build copies them to the output folder. It copies `ColumnizerLib.dll` as well. Leave that one out: LogExpert uses its own.

## Installing and trusting the plugin

1. Close LogExpert.
2. Copy `MyCustomColumnizer.dll`, and the manifest if you have one, to the `plugins` folder next to `LogExpert.exe`.
3. Start LogExpert and open **Options > Plugin Trust Management...**
4. Click **Add Plugin...**, select the DLL in the `plugins` folder, confirm, and click **Save**.
5. Let LogExpert restart.
6. Open a log file and choose your columnizer in **Options > Columnizer...**

**After every new build,** LogExpert refuses the plugin until you trust it again, because it recognizes a trusted DLL by its hash. Select it in the same dialog, click **Remove**, then add it again.

If you build LogExpert from source, use a Debug build while you develop your plugin: it loads plugins without checking whether they are trusted.

## Testing

A columnizer does not need LogExpert for a unit test. This one uses NUnit; the test project needs references to your plugin and to the package `ColumnizerLib`.

```csharp
using ColumnizerLib;

using MyCustomColumnizer;

using NUnit.Framework;

[TestFixture]
public class MyColumnizerTests
{
    [Test]
    public void SplitLine_LineInTheFormat_IsSplit()
    {
        var line = new LogLine("2026-01-15 10:30:00.123 | INFO | Application started", 0);

        var result = new MyColumnizer().SplitLine(null, line);

        Assert.That(result.ColumnValues.Select(column => column.FullValue.ToString()),
            Is.EqualTo(new[] { "2026-01-15 10:30:00.123", "INFO", "Application started" }));
    }

    [Test]
    public void SplitLine_OtherLine_IsTheMessage()
    {
        var result = new MyColumnizer().SplitLine(null, new LogLine("   at MyApp.Main()", 0));

        Assert.That(result.ColumnValues.Select(column => column.FullValue.ToString()),
            Is.EqualTo(new[] { "", "", "   at MyApp.Main()" }));
    }

    [Test]
    public void GetTimestamp_WithTimeOffset_IsShifted()
    {
        var columnizer = new MyColumnizer();
        columnizer.SetTimeOffset(1000);

        var timestamp = columnizer.GetTimestamp(null, new LogLine("2026-01-15 10:30:00.123 | INFO | x", 0));

        Assert.That(timestamp, Is.EqualTo(new DateTime(2026, 1, 15, 10, 30, 1, 123)));
    }
}
```

Test empty lines, very long lines and lines in other formats as well.

## Manifest

A manifest is optional. It describes the plugin and can say which LogExpert version it needs. The file has the name of the DLL, for example `MyCustomColumnizer.manifest.json`, and is in the same folder.

```json
{
  "name": "MyCustomColumnizer",
  "version": "1.0.0",
  "author": "Your Name",
  "description": "Splits lines into timestamp, level and message",
  "apiVersion": "1.0",
  "main": "MyCustomColumnizer.dll",
  "url": "https://github.com/yourname/mycustomcolumnizer",
  "license": "MIT",
  "requires": {
    "logExpert": ">=1.51.0",
    "dotnet": ">=10.0"
  },
  "permissions": [
    "filesystem:read"
  ]
}
```

| Field | Required | Description |
|---|---|---|
| `name`, `author`, `description` | Yes | Any text |
| `version` | Yes | Version of the plugin, for example `1.0.0` |
| `apiVersion` | Yes | `1.0`, as in the plugins of LogExpert. The value is not checked. |
| `main` | Yes | File name of the DLL |
| `requires.logExpert` | No | LogExpert does not load the plugin if its version does not match. Possible are `>=1.51.0`, `>`, `<=`, `<`, `~1.51.0` (only patches), `^1.51.0` (below 2.0) and NuGet ranges such as `[1.51.0, 2.0.0)`. |
| `requires.dotnet` | No | Same format. Only the format is checked. |
| `permissions` | No | `filesystem:read`, `filesystem:write`, `network:connect`, `config:read`, `config:write`, `registry:read` |
| `dependencies` | No | Names and versions of packages, for information. `..` and `~` are not allowed. |
| `url`, `license` | No | For information |

LogExpert does not load a plugin whose manifest is damaged or has a wrong or missing value.

**Permissions are only information.** LogExpert does not enforce them: a trusted plugin can do everything that the user can do. List what your plugin really uses, so that users can decide whether they trust it.

## Optional features of a columnizer

Implement these interfaces in the same class if you need them:

| Interface | What it does |
|---|---|
| `IColumnizerConfiguratorMemory` | Settings dialog (`Configure`) and loading the settings (`LoadConfig`) |
| `IColumnizerPriorityMemory` | Says how well the columnizer fits a file, for the automatic choice |
| `IInitColumnizerMemory` | Is told when the columnizer is chosen for a file or replaced |
| `IPreProcessColumnizerMemory` | Changes or hides lines while they are loaded |
| `IColumnizerFileSettingsMemory` | Settings of a single file |
| `IColumnizerSnapshotMemory` | A copy with the current state, for the Marker Bar and filter tabs |
| `ILogLineMemoryXmlColumnizer` | Events that have a start tag and an end tag, such as Log4j XML |

### Settings that change the loaded lines (`IPreProcessColumnizerMemory.IsReloadRequired`)

A columnizer that hides or changes lines in `PreProcessLine` can override
`IsReloadRequired`. Return `true` when the settings have changed since the
instance got its first line and the lines have to be read again. LogExpert asks
after the settings of the instance were changed, for example with `LoadConfig()`, and
then loads the file again with a new instance. `PreProcessLine` can be called again for a line
that is not in memory any more, so do not reset the value there.

The member has a default implementation that returns `false`. Existing plugins do
not need to be changed or recompiled.

### Settings of a single file (`IColumnizerFileSettingsMemory`)

By default the settings of a columnizer are the same for all files: `Configure()`
saves them in the configuration directory, and `LoadConfig()` loads them for every
file. Implement `ColumnizerLib.IColumnizerFileSettingsMemory` as well if they
depend on the file, like those of the CSV Columnizer.

- `string GetFileSettings()` returns all settings of the instance as text, for
  example JSON. LogExpert saves it in the session file (`.lxp`) of the log file.
- `void SetFileSettings(string settings, bool areFromAnotherFile)` replaces the
  settings with that text. It must not throw if the text is damaged, but keep the
  current settings. `areFromAnotherFile` is `true` when the user applies the
  settings of one file to all open files. Keep the settings then that only make
  sense for a single file.

`Configure()` then changes the active file only, and it must change the settings of
the instance itself: LogExpert reads them with `GetFileSettings()` and does not call
`LoadConfig()` afterwards. What `Configure()` saves in the configuration directory is
used for files without settings of their own. Do not save a setting there that only
makes sense for a single file.

See [the interface](../ColumnizerLib/IColumnizerFileSettingsMemory.cs) and
[the CSV Columnizer](../CsvColumnizer/CsvColumnizer.cs).

### Optional marker snapshots (`IColumnizerSnapshotMemory`)

A columnizer implementing `ILogLineMemoryColumnizer` can also implement
`ColumnizerLib.IColumnizerSnapshotMemory` to preserve its current parsing state
for the Marker Bar's background scan. This optional capability adds no required
members to `ILogLineMemoryColumnizer`, and existing plugins do not need
recompilation for this feature.

`ILogLineMemoryColumnizer CreateSnapshot()` must return an independent,
initialized columnizer with its current configuration and detected layout.
Do not share mutable parsing state with the original instance. The Marker Bar
calls `CreateSnapshot()` on the UI thread, so keep it quick and perform no file
I/O. It parses using the snapshot on a worker thread and does not call
`Selected()` on that snapshot.

A filter tab also starts with a snapshot, if the columnizer implements
`IPreProcessColumnizerMemory`. The lines of the tab were pre-processed in the
original file, and `PreProcessLine()` is not called for them again. The snapshot must
therefore keep what the original instance has read there, such as the column names in
the first line. LogExpert calls `Selected()` on this snapshot.

Without this capability, the Marker Bar constructs a fresh instance using the
plugin's public parameterless constructor, calls optional `LoadConfig()`,
`SetFileSettings()` and `Selected()` on the worker, and applies the current time offset when supported.
Runtime state that cannot be reconstructed this way requires the optional
snapshot capability.

See [the snapshot contract](../ColumnizerLib/IColumnizerSnapshotMemory.cs),
[the marker columnizer capture](../LogExpert.UI/Controls/LogWindow/MarkerBarController.cs),
and [the fallback factory](../LogExpert.Core/Classes/Columnizer/ColumnizerPicker.cs).

## Context menu entries and keyword actions

Create a project of its own for each of them, as described in [Creating a columnizer](#creating-a-columnizer).

```csharp
using ColumnizerLib;

namespace CountCharactersPlugin;

public class CountCharacters : IContextMenuEntry
{
    // null: no entry. A text that starts with "_" is shown as a disabled entry.
    public string GetMenuText(int linesCount, ILogLineMemoryColumnizer columnizer, ILogLineMemory logline)
    {
        return linesCount == 1 ? $"Line has {logline.FullLine.Length} characters" : null;
    }

    public void MenuSelected(int linesCount, ILogLineMemoryColumnizer columnizer, ILogLineMemory logline)
    {
        // Runs on the UI thread, so keep it short.
    }
}
```

```csharp
using ColumnizerLib;

namespace WriteToFilePlugin;

public class WriteToFile : IKeywordAction
{
    public string GetName() => "Write to file";

    public string GetDescription() => "Appends the line to the file in the parameter";

    // Runs on a background thread.
    public void Execute(string keyword, string param, ILogExpertCallbackMemory callback, ILogLineMemoryColumnizer columnizer)
    {
        var line = callback.GetLogLineMemory(callback.LineNum);
        File.AppendAllText(param, line.FullLine.ToString() + Environment.NewLine);
    }
}
```

The user chooses keyword actions in **Options > Highlighting and triggers...**

## Updating an older plugin

LogExpert no longer loads plugins that only implement the old interfaces, such as `ILogLineColumnizer`. Change these types and build the plugin again with ColumnizerLib 2.0.0:

| Old | New |
|---|---|
| `ILogLineColumnizer` | `ILogLineMemoryColumnizer` |
| `ILogLineColumnizerCallback` | `ILogLineMemoryColumnizerCallback` |
| `ILogLine` | `ILogLineMemory` |
| `IColumnizedLogLine` | `IColumnizedLogLineMemory` |
| `IColumn` | `IColumnMemory` |
| `IColumnizerConfigurator` | `IColumnizerConfiguratorMemory` |
| `IColumnizerPriority` | `IColumnizerPriorityMemory` |
| `IInitColumnizer` | `IInitColumnizerMemory` |
| `IPreProcessColumnizer` | `IPreProcessColumnizerMemory` |
| `ILogLineXmlColumnizer` | `ILogLineMemoryXmlColumnizer` |
| `ILogExpertCallback` | `ILogExpertCallbackMemory` |

- `FullLine`, `FullValue` and `DisplayValue` are `ReadOnlyMemory<char>` instead of `string`. `text.ToString()` and `"text".AsMemory()` convert them.
- `ILogLineMemoryColumnizer` also has `GetCustomName()`, and `PushValue` in a second version.
- `IContextMenuEntry` gets the number of lines and the first line, instead of the callback or an `ILogLine`.
- `LogLine` is a struct.
- The target framework has to be `net10.0`.

## Troubleshooting

LogExpert writes the reason why it did not load a plugin into its log file. `NLog.config` next to `LogExpert.exe` says where that file is; by default it is `C:\Logs\LogExpert\logs\logexpert.log`.

| The log file says | Reason |
|---|---|
| `Plugin not trusted` | Add it in **Options > Plugin Trust Management...** |
| `Plugin hash mismatch` | The DLL is a new build. Remove it in the same dialog and add it again. |
| `No plugins found in` | No class implements one of the current interfaces, see [Updating an older plugin](#updating-an-older-plugin). This is normal for DLLs that a plugin only uses. |
| `Invalid manifest for` | A field is missing or has a wrong value. |
| `is not compatible with current LogExpert version` | `requires.logExpert` does not match. |
| `Plugin type has no parameterless constructor` | Add a public constructor without parameters. |
| Nothing about the DLL | It is not in the `plugins` folder next to the `LogExpert.exe` that is running. |

**Examples:** the [JSON Columnizer](../JsonColumnizer/JsonColumnizer.cs) and the [CSV Columnizer](../CsvColumnizer/CsvColumnizer.cs) of LogExpert.

**Questions:** [GitHub issues](https://github.com/LogExperts/LogExpert/issues)
