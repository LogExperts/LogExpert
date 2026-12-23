using LogExpert.Core.Callback;
using LogExpert.Core.Classes;
using LogExpert.Core.Classes.Filter;

using Range = LogExpert.Core.Entities.Range;

namespace LogExpert.UI.Controls.LogWindow;

/// <summary>
/// Provides functionality to find a range of lines in a log based on specified search criteria.
/// Delivers the range (from..to) that matches the current range filter settings starting from a given line.
/// </summary>
/// <remarks>The <see cref="RangeFinder"/> class is used to locate a contiguous block of log lines that match
/// specified search criteria. It utilizes a callback mechanism to interact with the log data and determine the start
/// and end of the range. The search is performed by evaluating filter conditions on each line, starting from a
/// specified line number and searching both forwards and backwards as necessary.</remarks>
/// <param name="filterParams"></param>
/// <param name="callback"></param>
internal class RangeFinder (FilterParams filterParams, ColumnizerCallback callback)
{
    #region Fields

    private readonly FilterParams _filterParams = filterParams.CloneWithCurrentColumnizer();

    #endregion

    #region Public methods

    public Range FindRange (int startLine)
    {
        //_logger.Info($"Starting range search for {_filterParams.SearchText} ... {_filterParams.RangeSearchText}");

        if (_filterParams.RangeSearchText == null || _filterParams.RangeSearchText.Trim().Length == 0)
        {
            //_logger.Info("Search text not set. Cancelling range search.");
            return null;
        }

        if (_filterParams.SearchText == null || _filterParams.SearchText.Trim().Length == 0)
        {
            //_logger.Info("Range search text not set. Cancelling range search.");
            return null;
        }

        _filterParams.OnlyHighlightedLines = false; // the range ends at the end marker, not at the first line without a highlight
        _filterParams.IsRangeSearch = false;
        _filterParams.IsInRange = false;

        var lineCount = callback.GetLineCount();
        var lineNum = startLine;
        var foundStartLine = false;

        Range range = new();
        var tmpParam = _filterParams.CloneWithCurrentColumnizer();

        tmpParam.SearchText = _filterParams.RangeSearchText;

        // search backward for starting keyword
        var line = callback.GetLogLineMemory(lineNum);

        while (lineNum >= 0)
        {
            callback.LineNum = lineNum;

            if (Util.TestFilterCondition(_filterParams, line, callback))
            {
                foundStartLine = true;
                break;
            }

            lineNum--;
            line = callback.GetLogLineMemory(lineNum);

            if (lineNum < 0 || Util.TestFilterCondition(tmpParam, line, callback)) // do not crash on Ctrl+R when there is not start line found
            {
                // lower range bound found --> we are not in between a valid range
                break;
            }
        }

        if (!foundStartLine)
        {
            //_logger.Info("Range start not found");
            return null;
        }

        range.StartLine = lineNum;
        _filterParams.IsRangeSearch = true;
        _ = Util.TestFilterCondition(_filterParams, line, callback); // remembers the line: repeated, it does not end the range
        _filterParams.IsInRange = true;
        lineNum++;

        while (lineNum < lineCount)
        {
            line = callback.GetLogLineMemory(lineNum);
            callback.LineNum = lineNum;

            if (!Util.TestFilterCondition(_filterParams, line, callback))
            {
                break;
            }

            lineNum++;
        }

        lineNum--;
        range.EndLine = lineNum;

        //_logger.Info($"Range search finished. Found {range.EndLine - range.StartLine} lines");

        return range;
    }

    #endregion
}