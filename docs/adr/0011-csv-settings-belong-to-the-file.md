---
status: accepted
---

# CSV settings belong to the file

All CSV files shared one `csvcolumnizer.json`, so turning off "field names" for one file changed every other CSV file too. We decided that the settings of the CSV Columnizer belong to the file: they are saved in its Session File and come back with it. `csvcolumnizer.json` keeps the last chosen settings, which only files without saved ones use. The delimiter is never saved there, because every file has its own: the detected one, or one set by hand for that file only.

Regex and Log4j XML settings stay global. A pattern named "Regex1 (My app)" is meant for every file of that application.

A columnizer opts in with `IColumnizerFileSettingsMemory` (`ColumnizerLib`). LogExpert treats the settings as text that only the columnizer understands, and stores it in `PersistenceData.ColumnizerSettings`, next to the columnizer. When the user applies the settings of one file to others, the columnizer is told so and keeps what is meant for a single file, such as the delimiter.

## Considered Options

- **The `State` object that `ColumnizerJsonConverter` already writes** (properties marked with `[JsonColumnizerProperty]`): rejected. The converter returns a new instance either way, so a Session File without state looks like one with default settings, and the fallback to the last chosen settings would be lost. It would also write the settings into every saved filter, because `FilterParams` contains a columnizer.
- **Save only settings the user has changed for that file:** rejected. A file that was never configured would still change when another file is.

## Consequences

- The columnizer of a Session File is still applied by name. Its settings are set on the new instance afterwards.
- A log window remembers the settings of its file in one place (`LogWindow._fileSettingsColumnizer`), also while another columnizer is in use. Code that creates a columnizer for an open file has to copy them from there with `ColumnizerPicker.CopyFileSettings`. `CloneMemoryColumnizer` alone loads the last chosen settings.
- A new default does not reach files that already have a Session File. "Apply to all open files" in the columnizer dialog hands over the settings of the active file, but only if its settings window was opened.
- The Session File has the settings of the columnizer in use. A file that is closed with another columnizer loses its CSV settings.
- Without Session Files (the preference is off), the settings last until the file is closed.
