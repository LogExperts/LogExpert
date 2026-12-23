namespace ColumnizerLib;

/// <summary>
/// Optional capability for a columnizer whose settings belong to the file it shows, not to all files.
/// </summary>
/// <remarks>
/// <para>
/// LogExpert saves the settings in the session file (.lxp) of the log file and sets them when the file is opened again.
/// A file without saved settings uses what <see cref="IColumnizerConfiguratorMemory.LoadConfig"/> loads.
/// </para>
/// <para>
/// <see cref="IColumnizerConfiguratorMemory.Configure"/> must change the settings of its instance, because LogExpert reads
/// them from there. What it saves in the configuration directory is only for files without settings of their own.
/// </para>
/// </remarks>
public interface IColumnizerFileSettingsMemory
{
    /// <summary>
    /// Returns all settings of this instance as text. Only the columnizer has to understand it.
    /// </summary>
    /// <remarks>Can be called from any thread.</remarks>
    string GetFileSettings ();

    /// <summary>
    /// Replaces the settings of this instance with those <see cref="GetFileSettings"/> has returned.
    /// </summary>
    /// <remarks>
    /// Called for new instances, and for one in use after the user has changed the settings. The text can be damaged or come
    /// from another version of the columnizer. The method must not throw then, but keep the current settings.
    /// </remarks>
    /// <param name="settings">The settings to use.</param>
    /// <param name="areFromAnotherFile">
    /// True if the user applies the settings of another file to this one. Settings that only make sense for a single file
    /// must keep their value then.
    /// </param>
    void SetFileSettings (string settings, bool areFromAnotherFile);
}