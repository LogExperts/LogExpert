# Filtering large files

Before/after measurements for the filter. "Before" is cc6cc98a, the end of the branch `perf/log-window-rendering`, "after" is the branch `perf/filter-from-file`.

The question was why ten open logs of 500 MB take 7 to 8 GB of memory, and whether that can be ten times less. It was the filter, not the lines in the grid. **The memory is about 45x less, and the filter is about 10x faster.**

## Results

Ten real application logs of 476 MB each (2 to 3 million lines), all filtering for a text at the same moment, as after opening files with saved filters. A real Log Window with default preferences, Release build, Ryzen 9 5900X, 64 GB, .NET 10. Two rounds, old and new alternating:

| | Before | After | |
|---|---:|---:|---:|
| Memory of the process (working set) | 11.9 / 11.3 GB | 249 / 262 MB | **45x less** |
| Until all ten filters are done | 10 / 12 s | 1 / 1 s | **about 10x faster** |

For comparison, the same ten files without a filter take about 150 MB, and LogExpert without a file about 120 MB.

One generated log of 2.5 GB, BenchmarkDotNet, mean of 3 iterations after 1 warm-up:

| Benchmark | Before | After | Faster | Allocated before | Allocated after |
|---|---:|---:|---:|---:|---:|
| Filter | 4,187 ms | 361 ms | **11.6x** | 11.25 GB | 355 MB |
| Load + filter | 4,262 ms | 672 ms | 6.3x | 11.36 GB | 372 MB |

A regex filter gains another factor of 2 to 3.5, because each thread now has its own `Regex`.

The hits are the same: 5 filters on each of the ten real logs, 16 million hits, compared line by line with the single-threaded filter.

## Where the memory went

- Every line went through the buffer cache. It keeps 100 buffers per file, but only cleans up every 10 seconds, and a filter reads 500 MB in much less than that. So the text of whole files was in memory, with 2 bytes per character.
- Every line was turned into a string, only to compare it with the next one.
- Little of this was still needed (0.5 GB), but .NET does not return such memory to Windows soon.

## What changed

- `ParallelFilterEngine` evaluates the lines straight from the file, with the parallel scan that search and highlights already use. It neither fills the buffer cache nor keeps the text.
- Only a range filter still remembers the previous line, in a buffer that it reuses.
- Range filters and "use previous column content" depend on earlier lines and now run in line order on one thread.

## Wrong results that are fixed

- A case-sensitive filter missed a line when the one before differed only in case.
- An empty first line could be missing from an inverted filter.
- A range filter could show wrong lines, because its threads did not know that they started inside a range. An inverted range filter over one of the real logs showed 783,770 lines instead of 783,631.
- "Use previous column content" could compare with the text of another line.

## Limits

These filters still go through the buffer cache and need as much memory as before, for ten large files at once up to 12 GB:

- range filters, and "use previous column content",
- all filters in XML mode, for preprocessing columnizers (CSV) and over SFTP,
- filters with "multi-threaded filter" switched off, and filter tabs that are restored with a session.

A range filter is faster in one large file (1.4 s instead of 2.2 s) but slower when ten are filtered at once (20 s instead of 13 s). "Use previous column content" with a columnizer that takes long per line can take several times longer than before: one thread needed 60 s where many needed 8 s.

## Reproduce

```powershell
cd src/LogExpert.Benchmarks
dotnet run -c Release -- --filter "*FilterWholeFile*" "*OpenAndFilter*" --iterationCount 3 --warmupCount 1
```

For the "before" numbers, check out cc6cc98a in a second worktree and run the same command there. The measurement with ten windows used private logs and is not part of the repository.
