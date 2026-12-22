using Newtonsoft.Json;

namespace Log4jXmlColumnizer;

[Serializable]
public class Log4jXmlColumnizerConfig
{
    #region cTor

    public Log4jXmlColumnizerConfig (string[] columnNames)
    {
        FillDefaults(columnNames);
    }

    // The other constructor needs the column names, which the saved settings don't have under that name.
    [JsonConstructor]
    private Log4jXmlColumnizerConfig ()
    {
    }

    #endregion

    #region Properties

    /// <summary>
    /// Returns the column count. Because the user can deactivate columns in the config
    /// the actual column count may be smaller than the number of available columns.
    /// </summary>
    public int ActiveColumnCount
    {
        get
        {
            var count = 0;
            foreach (var entry in ColumnList)
            {
                if (entry.Visible)
                {
                    count++;
                }
            }

            return count;
        }
    }

    /// <summary>
    /// Returns the names of all active columns.
    /// </summary>
    public string[] ActiveColumnNames
    {
        get
        {
            var names = new string[ActiveColumnCount];
            var index = 0;
            foreach (var entry in ColumnList)
            {
                if (entry.Visible)
                {
                    names[index++] = entry.ColumnName;
                }
            }

            return names;
        }
    }

    public List<Log4jColumnEntry> ColumnList { get; set; } = [];

    public bool LocalTimestamps { get; set; } = true;

    #endregion

    #region Public methods

    public void FillDefaults (string[] columnNames)
    {
        ArgumentNullException.ThrowIfNull(columnNames, nameof(columnNames));

        ColumnList.Clear();
        for (var i = 0; i < columnNames.Length; ++i)
        {
            ColumnList.Add(new Log4jColumnEntry(columnNames[i], i, 0));
        }
    }

    #endregion
}