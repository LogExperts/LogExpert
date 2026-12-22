namespace LogExpert.UI.Controls.LogWindow;

// A set of rows, kept as ascending, separate ranges: a selection can cover millions of rows. Changed on the UI thread only; other
// threads can read it, because every change replaces the array.
internal sealed class RowRanges
{
    private volatile (int First, int Last)[] _ranges = [];

    public IReadOnlyList<(int First, int Last)> Ranges => _ranges;

    public int Count => _ranges.Sum(range => range.Last - range.First + 1);

    public IEnumerable<int> Rows => _ranges.SelectMany(range => Enumerable.Range(range.First, range.Last - range.First + 1));

    public void Clear () => _ranges = [];

    public void Add (int first, int last)
    {
        // Ranges that overlap or touch the new one become part of it.
        List<(int First, int Last)> ranges = [];
        foreach (var range in _ranges)
        {
            if (range.Last < first - 1 || range.First > last + 1)
            {
                ranges.Add(range);
            }
            else
            {
                (first, last) = (Math.Min(first, range.First), Math.Max(last, range.Last));
            }
        }

        ranges.Add((first, last));
        ranges.Sort();
        _ranges = [.. ranges];
    }

    // Removes the rows from first to last and returns the removed ones.
    public RowRanges Take (int first, int last)
    {
        List<(int First, int Last)> kept = [];
        List<(int First, int Last)> taken = [];
        foreach (var range in _ranges)
        {
            AddIfNotEmpty(kept, range.First, Math.Min(range.Last, first - 1));
            AddIfNotEmpty(taken, Math.Max(range.First, first), Math.Min(range.Last, last));
            AddIfNotEmpty(kept, Math.Max(range.First, last + 1), range.Last);
        }

        _ranges = [.. kept];
        return new RowRanges { _ranges = [.. taken] };
    }

    private static void AddIfNotEmpty (List<(int First, int Last)> ranges, int first, int last)
    {
        if (first <= last)
        {
            ranges.Add((first, last));
        }
    }
}