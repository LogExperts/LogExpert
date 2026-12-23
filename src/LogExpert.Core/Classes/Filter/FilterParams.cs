using System.Collections.ObjectModel;
using System.Drawing;
using System.Text.RegularExpressions;

using ColumnizerLib;

using LogExpert.Core.Classes.JsonConverters;
using LogExpert.Core.Classes.Marker;
using LogExpert.Core.Helpers;

using Newtonsoft.Json;

namespace LogExpert.Core.Classes.Filter;

[Serializable]
public class FilterParams : ICloneable
{
    #region Fields
    //public List<string> historyList = new List<string>();
    //public List<string> rangeHistoryList = new List<string>();

    // Text of the last tested line. A copy, because the buffer of the line is reused; -1 before the first line.
    [NonSerialized]
    private char[] _lastLine = [];

    [NonSerialized]
    private int _lastLineLength = -1;

    #endregion

    #region Properties

    public string SearchText { get; set; }

    public string RangeSearchText { get; set; }

    //public bool SpreadEnabled => SpreadBefore > 0 || SpreadBehind > 0;

    public bool IsCaseSensitive { get; set; }

    public bool IsFilterTail { get; set; }

    public int FuzzyValue { get; set; }

    public bool EmptyColumnUsePrev { get; set; }

    public bool EmptyColumnHit { get; set; }

    public bool ExactColumnMatch { get; set; }

    public bool ColumnRestrict { get; set; }

    public Color Color { get; set; } = Color.Black;

    public int SpreadBefore { get; set; }

    public int SpreadBehind { get; set; }

    public bool IsInvert { get; set; }

    public bool IsRangeSearch { get; set; }

    public bool IsRegex { get; set; }

    /// <summary>
    /// Restricts the result to lines that match <see cref="HighlightCriteria"/>. All of them, if there is no search text.
    /// </summary>
    public bool OnlyHighlightedLines { get; set; }

    /// <summary>
    /// The rules for <see cref="OnlyHighlightedLines"/>. Not saved: they come from the current highlight group.
    /// </summary>
    [JsonIgnore]
    [field: NonSerialized]
    public MarkerCriteria HighlightCriteria { get; set; }

    /// <summary>
    /// Returns the column splitter of the calling thread, for <see cref="HighlightCriteria"/> in word mode. A columnizer is not thread-safe.
    /// </summary>
    [JsonIgnore]
    [field: NonSerialized]
    public Func<Func<int, ILogLineMemory, IReadOnlyList<ITextValueMemory>>> HighlightColumns { get; set; }

    // list of columns in which to search
    public Collection<int> ColumnList { get; } = [];

    [JsonConverter(typeof(ColumnizerJsonConverter))]
    public ILogLineMemoryColumnizer CurrentColumnizer { get; set; }

    /// <summary>
    /// false=looking for start
    /// true=looking for end
    /// </summary>
    [JsonIgnore]
    [field: NonSerialized]
    public bool IsInRange { get; set; }

    [JsonIgnore]
    [field: NonSerialized]
    public Dictionary<int, ReadOnlyMemory<char>> LastNonEmptyCols { get; set; } = [];

    [JsonIgnore]
    [field: NonSerialized]
    public bool LastResult { get; set; }

    // Whether the result for a line depends on the lines before it, so that they must be tested in order.
    [JsonIgnore]
    internal bool NeedsLinesInOrder => IsRangeSearch || (ColumnRestrict && EmptyColumnUsePrev);

    ///Returns RangeSearchText.ToUpperInvariant
    [JsonIgnore]
    internal string NormalizedRangeSearchText => RangeSearchText?.ToUpperInvariant();

    ///Returns SearchText.ToUpperInvariant
    [JsonIgnore]
    internal string NormalizedSearchText => SearchText?.ToUpperInvariant();

    [JsonIgnore]
    [field: NonSerialized]
    public Regex RangeRex { get; set; }

    [JsonIgnore]
    [field: NonSerialized]
    public Regex Regex { get; set; }

    #endregion

    #region Public methods

    /// <summary>
    /// Returns a new FilterParams object with the current columnizer set to the one used in this object.
    /// </summary>
    /// <returns></returns>
    public FilterParams CloneWithCurrentColumnizer ()
    {
        var newParams = Clone();
        newParams.Init();
        // removed cloning of columnizer for filtering, because this causes issues with columnizers that hold internal states (like CsvColumnizer)
        // newParams.currentColumnizer = Util.CloneColumnizer(this.currentColumnizer);
        newParams.CurrentColumnizer = CurrentColumnizer;
        return newParams;
    }

    // A copy for one filtering thread. Threads that share a Regex compete for its cached matcher, which made regex
    // filters two to three times slower.
    internal FilterParams CloneForThread ()
    {
        var clone = CloneWithCurrentColumnizer();
        clone.Regex = CopyOf(Regex);
        clone.RangeRex = CopyOf(RangeRex);
        clone.HighlightCriteria = HighlightCriteria?.CloneForThread();
        return clone;

        static Regex CopyOf (Regex regex) => regex == null ? null : new Regex(regex.ToString(), regex.Options, regex.MatchTimeout);
    }

    // call after deserialization!
    public void Init ()
    {
        LastNonEmptyCols = [];
        ForgetLastLine();
    }

    // Reset before a new search
    public void Reset ()
    {
        LastNonEmptyCols.Clear();
        IsInRange = false;
        ForgetLastLine();
    }

    internal bool IsLastLine (ReadOnlySpan<char> line)
    {
        return line.Length == _lastLineLength && line.SequenceEqual(_lastLine.AsSpan(0, _lastLineLength));
    }

    internal void RememberLastLine (ReadOnlySpan<char> line)
    {
        if (_lastLine.Length < line.Length)
        {
            _lastLine = new char[line.Length * 2];
        }

        line.CopyTo(_lastLine);
        _lastLineLength = line.Length;
    }

    public void CreateRegex ()
    {
        if (SearchText != null)
        {
            Regex = RegexHelper.GetOrCreateCached(SearchText, IsCaseSensitive ? RegexOptions.None : RegexOptions.IgnoreCase);
        }

        if (RangeSearchText != null && IsRangeSearch)
        {
            RangeRex = RegexHelper.GetOrCreateCached(RangeSearchText, IsCaseSensitive ? RegexOptions.None : RegexOptions.IgnoreCase);
        }
    }

    /// <summary>
    /// Shallow Copy
    /// </summary>
    /// <returns></returns>
    public FilterParams Clone ()
    {
        var clone = (FilterParams)MemberwiseClone();
        clone.Init();
        return clone;
    }

    /// <summary>
    /// Shallow Copy
    /// </summary>
    /// <returns></returns>
    object ICloneable.Clone ()
    {
        return Clone();
    }

    // With a new buffer: a clone must not write to that of the original.
    private void ForgetLastLine ()
    {
        _lastLine = [];
        _lastLineLength = -1;
    }

    #endregion
}