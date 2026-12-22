# Showing the lines of large files

Before/after measurements for the grid of the Log Window. "Before" is 12690da2, the end of the branch `perf/logfile-reader-fast-load`, so the faster loading is already in both columns. "After" is the branch `perf/log-window-rendering`.

The goal was 100x. **Only changing the columnizer reached it (142x). A new line in a followed file blocks the window 18x shorter, opening is 7x faster, and drawing itself is only about 2x faster.** See [Why not 100x](#why-not-100x).

## Results

Generated log with 8.5 million lines, 8 highlight rules (3 of them a regex), marker bar on, Courier New 9, a real window of 1920x1080 at 150 % scaling with 33 visible lines, Release build. Ryzen 9 5900X, Windows 11, .NET 10. Median of 3 rounds, old and new alternating in one session.

| What the user waits for | Before | After | Faster |
|---|---:|---:|---:|
| **Open the file** until its lines are shown | 6,609 ms | 904 ms | **7.3x** |
| **Follow the file:** a new line appears | 645 ms | 111 ms | **5.8x** |
| **Follow the file:** longest freeze of the window meanwhile | 629 ms | 35 ms | **18x** |
| **Change the columnizer** | 20,342 ms | 143 ms | **142x** |
| Jump to a distant line and select it | 268 ms | 41 ms | 6.6x |
| Jump to the end | 205 ms | 52 ms | 3.9x |
| Scroll by three lines | 33 ms | 3.2 ms | 10x |
| Scroll by one page | 62 ms | 23 ms | 2.7x |
| Repaint all visible lines | 51 ms | 23 ms | 2.2x |
| Managed memory | 0.8 to 2.7 GB | 149 MB | |

Another program kept the machine 16 to 46 % busy in this session. In an earlier, quieter one with 2 rounds (5 to 10 % busy) both versions were 10 to 25 % faster and the factors about the same: open 8.1x, longest freeze 17x, columnizer 161x, repaint 2.2x.

## Why not 100x

Two different costs were hidden behind "showing the lines":

- **Work for lines nobody sees.** With every change, `DataGridView` walks through all of its rows, here 8.5 million for each new line. This part is gone. With 17 times as many lines (8.5 million instead of 0.5 million), scrolling, jumping, following and repainting take almost the same time; only opening (659 to 933 ms) and changing the columnizer (73 to 115 ms) still grow a little.
- **Drawing the visible lines.** This has to be done, whatever the size of the file. Windows (GDI) draws every piece of text on the CPU, and most of the remaining time is spent there. Much less would need another drawing technology such as Direct2D, and so a control other than `DataGridView`.

## What changed

- **A window of rows.** The grid holds at most 100,000 rows and moves over the file as the user scrolls, jumps or follows. A scroll bar for the whole file covers the one of the grid. The current line and the selection are kept by line number, also outside the window. See `VisibleRows` and `RowRanges`.
- **Drawing.** `CellPainter` draws everything in a cell with one GDI device context instead of a new one for each piece of text. The highlight rules run once per line instead of once per cell.
- **Smaller waits.** The end of loading is reported at once instead of at the next interval. The limits of the time control are looked for in the first and last 10,000 lines instead of in the whole file.

The output is the same: 24 screenshots of the grid (light and dark, two fonts, scrolled, selected, bookmarks, frozen column) are identical pixel by pixel, except where the old version painted over a frozen column.

## Bugs fixed on the way

Both were there before and have their own commits.

- In multi-file mode, follow tail switched itself off at every roll.
- Columns scrolled under a frozen column were painted over it.

## What behaves differently

Up to 100,000 visible lines, everything is as before. Above that:

- Dragging the mouse to select stops at the edge of the window of rows. Shift+click, the Shift keys and Ctrl+A select across the whole file.
- In cell selection mode, only cells close together can be selected and copied (at most 50,000 lines apart). Otherwise the status line shows a message, also for Ctrl+A.
- Ctrl+Insert and Ctrl+Shift+C copy in the format of the normal copy, no longer in that of the grid.

For all files: when the first or last 10,000 lines contain no timestamp, the time control has no lower or upper limit.

## Limits

- The list of filter results still holds all of its rows. A filter with millions of hits is as slow as before.
- The fastest way to draw text is used for Courier New, Consolas and Lucida Console. Other fonts can have ligatures or kerning and go through the slower `DrawText`. Even so, Cascadia Mono was repainted in 19 ms instead of 40 ms (one round in the quieter session).
- Not measured: Remote Desktop, several monitors with different scaling.

## Reproduce

```powershell
dotnet test src/LogExpert.UI.Tests/LogExpert.UI.Tests.csproj -c Release --logger "console;verbosity=detailed" --filter "Name~LargeFile_ReportsWhatTheUserWaitsFor"
```

This generates a log of about 700 MB in the temp folder and deletes it afterwards. `LOGEXPERT_BENCH_LINES`, `LOGEXPERT_BENCH_DIR` and `LOGEXPERT_BENCH_FONT` set the number of lines, the folder and the font.

For the "before" numbers, check out 12690da2 in a second worktree and copy `LogWindowRenderingPerformanceTests.cs` there. Run both versions alternately in the same session.
