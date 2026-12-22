using System.Drawing;
using System.Text.RegularExpressions;

using LogExpert.Core.Helpers;

using Newtonsoft.Json;

namespace LogExpert.Core.Classes.Highlight;

[Serializable]
[method: JsonConstructor]
public class HighlightEntry () : ICloneable
{
    #region Fields

    [NonSerialized] private Regex _regex = null;

    [NonSerialized] private bool _hasOwnRegex;

    private string _searchText = string.Empty;

    #endregion Fields

    #region Properties

    public bool IsStopTail { get; set; }

    public bool IsSetBookmark { get; set; }

    public bool IsRegex { get; set; }

    public bool IsCaseSensitive { get; set; }

    public Color ForegroundColor { get; set; }

    public Color BackgroundColor { get; set; }

    public string SearchText
    {
        get => _searchText;
        set
        {
            _searchText = value;
            _regex = null;
        }
    }

    public bool IsLedSwitch { get; set; }

    public ActionEntry ActionEntry { get; set; }

    public bool IsActionEntry { get; set; }

    public string BookmarkComment { get; set; }

    public Regex Regex
    {
        get
        {
            _regex ??= IsRegex
                    ? GetRegex(SearchText, (IsCaseSensitive
                        ? RegexOptions.None
                        : RegexOptions.IgnoreCase) | (UseCompiledRegex ? RegexOptions.Compiled : RegexOptions.None))
                    : GetRegex(Regex.Escape(SearchText),
                                IsCaseSensitive
                                ? RegexOptions.None
                                : RegexOptions.IgnoreCase);

            return _regex;
        }
    }

    public bool IsWordMatch { get; set; }

    // Highlight search result
    [field: NonSerialized]
    public bool IsSearchHit { get; set; }

    public bool IsBold { get; set; }

    /// <summary>
    /// When true, a sound is played whenever a newly tailed line matches this
    /// entry. The sound is throttled globally across all log windows; see
    /// <see cref="CooldownSeconds"/>.
    /// </summary>
    public bool AlertOnHit { get; set; }

    /// <summary>
    /// Absolute path to an audio file to play when <see cref="AlertOnHit"/> fires.
    /// When empty or null, the Windows default beep is played instead.
    /// </summary>
    public string SoundFilePath { get; set; } = string.Empty;

    /// <summary>
    /// Minimum seconds between two alert plays (process-wide, across all
    /// highlight entries and log windows). <c>0</c> disables throttling.
    /// </summary>
    public int CooldownSeconds { get; set; } = 2;

    public bool NoBackground { get; set; }

    /// <summary>
    /// When true, lines matching this entry are removed from the Log Window's main grid. Display state only:
    /// the lines stay in the reader and remain eligible for search, filtering and triggers.
    /// </summary>
    public bool IsHideLine { get; set; }

    // Compiles Regex: worth it only for a copy that scans many lines. Not saved and not cloned.
    [field: NonSerialized]
    internal bool UseCompiledRegex { get; set; }

    public object Clone ()
    {
        var highLightEntry = new HighlightEntry
        {
            SearchText = SearchText,
            ForegroundColor = ForegroundColor,
            BackgroundColor = BackgroundColor,
            IsRegex = IsRegex,
            IsCaseSensitive = IsCaseSensitive,
            IsLedSwitch = IsLedSwitch,
            IsStopTail = IsStopTail,
            IsSetBookmark = IsSetBookmark,
            IsActionEntry = IsActionEntry,
            ActionEntry = ActionEntry != null ? (ActionEntry)ActionEntry.Clone() : null,
            IsWordMatch = IsWordMatch,
            IsBold = IsBold,
            AlertOnHit = AlertOnHit,
            SoundFilePath = SoundFilePath,
            CooldownSeconds = CooldownSeconds,
            BookmarkComment = BookmarkComment,
            NoBackground = NoBackground,
            IsHideLine = IsHideLine,
            IsSearchHit = IsSearchHit
        };

        return highLightEntry;
    }

    // A copy for one of several scanning threads. Threads that share a Regex compete for its cached matcher, which made
    // parallel scans about three times slower.
    internal HighlightEntry CloneForThread ()
    {
        var clone = (HighlightEntry)Clone();
        clone.UseCompiledRegex = UseCompiledRegex;
        clone._hasOwnRegex = true;
        return clone;
    }

    private Regex GetRegex (string pattern, RegexOptions options)
    {
        return _hasOwnRegex ? RegexHelper.CreateSafeRegex(pattern, options) : RegexHelper.GetOrCreateCached(pattern, options);
    }

    #endregion Properties
}