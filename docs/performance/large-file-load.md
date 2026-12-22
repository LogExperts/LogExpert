# Loading and scanning large files

Before/after measurements for the index-only load and the parallel scans. "Before" is `Development` at f79b8a61, "after" is the branch `perf/logfile-reader-fast-load`.

The goal was 100x. **It was not reached for speed: loading is 13x faster, highlight scans are 9x to 17x faster.** Loading allocates 320x less memory. See [Why not 100x](#why-not-100x).

## Results

2.5 GB application log (8,526,609 lines, UTF-8), default preferences, Release build, file in the Windows file cache. Ryzen 9 5900X (12 cores), 64 GB DDR4-3600, NVMe SSD, .NET 10.0.16. BenchmarkDotNet, mean of 3 iterations after 1 warm-up. Both versions ran back to back in one session.

| Benchmark | Before | After | Faster | Allocated before | Allocated after |
|---|---:|---:|---:|---:|---:|
| **Load** | 2,066 ms | 156 ms | **13.2x** | 5.35 GB | 17 MB |
| **Marker bar scan**, 5 highlights, 1 of them a regex | 6,157 ms | 359 ms | **17.2x** | 6.69 GB | 25 MB |
| **Highlight bookmark scan** | 4,224 ms | 328 ms | **12.9x** | 8.19 GB | 6 MB |
| **Hide-line scan**, text rule | 4,047 ms | 414 ms | **9.8x** | 6.50 GB | 309 MB |
| **Hide-line scan**, regex rule | 5,371 ms | 574 ms | **9.4x** | 6.50 GB | 454 MB |
| Search, not found (reads the file twice) | 5,581 ms | 648 ms | 8.6x | 6.60 GB | 22 MB |
| Filter | 5,108 ms | 3,311 ms | 1.5x | 10.87 GB | 11.09 GB |
| Load + last screen + marker bar scan | 4,044 ms | 512 ms | 7.9x | 6.61 GB | 42 MB |
| Load + search | 3,282 ms | 796 ms | 4.1x | 5.98 GB | 39 MB |
| Load + filter | 3,820 ms | 3,634 ms | 1.05x | 10.80 GB | 11.14 GB |

The rows from the marker bar scan to the filter start with evicted buffers, the state a window is in at most 10 seconds after loading. The "Load + ..." rows start right after loading, when the old version still had the whole text in memory, so they show a smaller gain.

First load of a new process, file not in the Windows file cache (fresh `robocopy /J` copy, 3 runs each, median): **4,129 ms before, 571 ms after (7.2x)**.

### In the Log Window

The same file opened in a real window with 4 highlights and the marker bar, 2 runs each:

| | Before | After |
|---|---:|---:|
| File shown (including about 1.3 s to create the window) | 8.2 s | 4.8 s |
| All highlight markers complete | 12.6 s | 6.7 s |
| Working set | 6.3 GB | 0.5 GB |

The reader is no longer the bottleneck here. Most of the remaining time is `DataGridView`: setting `RowCount` to 8.5 million visits every row, about 2 s in a profile.

## Why not 100x

100x of a 2,066 ms load is 21 ms, or 120 GB/s. This machine's memory delivers about 57 GB/s at best. Reading the file from the Windows cache with 12 threads and only looking for line ends takes about 164 ms (15 GB/s), so the load now runs at that limit. Only not reading the whole file before showing it could be faster.

## What changed

- **Load.** The old load decoded every line to UTF-16 and kept it until the next eviction, although only about 100 buffers of 500 lines stay in memory. `LineIndexer` now scans the raw bytes for line ends on several threads and creates evicted buffers. Their text is read when it is first used.
- **Scans.** `LogfileReader.ScanLines` evaluates lines on several threads and reads evicted buffers straight from the file, without the buffer cache and its locks. Each thread has its own `Regex`: sharing one made a regex highlight about three times slower.
- **Line-by-line passes** (filter) read ahead on several threads, and local files are no longer re-read under one global lock. Without this, the first filter or search after opening would have become slower, because the text is no longer in memory.
- **Bug fixed on the way.** Reloading a buffer reset its line count for a moment, so a second thread could get "no such line". In a stress test on a 60 MB file, 381 of 1.6 million reads failed before and none after.

## Files that are written or rolled while they are open

Behaviour did not change. Compared on both versions with a program writing to a 90 MB log, and covered by `LogfileReaderLiveFileTests`: lines written during and after the load all arrive once; a renamed and recreated file is noticed at the next poll, also in the middle of a load; in multi-file mode no line is lost over several rolls; the writer is never blocked from writing or renaming.

## Limits

- **Not faster:** files under 16 MB (loaded as before), XML mode, preprocessing columnizers (CSV) and SFTP. They are still read line by line.
- **Not measured:** hard disks and network drives. Scans read from several places of the file at once, which may help less there.
- A file that another process locks after loading can't be shown until it is readable again. Before, up to about 100 buffers of it were still in memory.
- Between a roll and the next poll (250 ms by default), rows that are scrolled into view are read from the new file and can be empty or wrong. Before, this only affected buffers that were already evicted.
- A new file is recognised by its size being smaller than the last one seen (unchanged). Two rolls within one poll interval can therefore go unnoticed.

## Reproduce

```powershell
cd src/LogExpert.Benchmarks
dotnet run -c Release -- --filter "*LargeFileBenchmarks*" --iterationCount 3 --warmupCount 1
```

This generates a 2.5 GB log in the temp folder and deletes it afterwards. `LOGEXPERT_BENCH_FILE` uses an existing log instead, `LOGEXPERT_BENCH_GB` and `LOGEXPERT_BENCH_DIR` set the size and folder of the generated one.

For the "before" numbers, check out f79b8a61 in a second worktree, copy `LargeFileBenchmarks.cs` there and put `#define BASELINE` on its first line. Run both versions in the same session on an otherwise idle machine: with other work running, the old load varied between 2.0 and 4.1 s.
