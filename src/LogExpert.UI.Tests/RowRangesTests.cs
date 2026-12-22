using LogExpert.UI.Controls.LogWindow;

using NUnit.Framework;

namespace LogExpert.UI.Tests;

[TestFixture]
public class RowRangesTests
{
    [Test]
    public void AddAndTake_BehaveLikeASetOfRows ()
    {
        var random = new Random(1);
        for (var round = 0; round < 200; round++)
        {
            RowRanges ranges = new();
            SortedSet<int> expected = [];
            for (var step = 0; step < 12; step++)
            {
                var first = random.Next(60);
                var last = first + random.Next(12);
                var rows = Enumerable.Range(first, last - first + 1).ToArray();
                if (random.Next(3) == 0)
                {
                    var taken = ranges.Take(first, last);
                    Assert.That(taken.Rows, Is.EqualTo(rows.Where(expected.Contains)));
                    expected.ExceptWith(rows);
                }
                else
                {
                    ranges.Add(first, last);
                    expected.UnionWith(rows);
                }

                Assert.That(ranges.Rows, Is.EqualTo(expected));
                Assert.That(ranges.Count, Is.EqualTo(expected.Count));
                Assert.That(ranges.Ranges.Zip(ranges.Ranges.Skip(1)).All(pair => pair.First.Last + 1 < pair.Second.First), Is.True, "ranges must not touch");
            }
        }
    }
}