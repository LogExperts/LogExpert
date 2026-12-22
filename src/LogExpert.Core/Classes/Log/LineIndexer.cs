using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;

using Microsoft.Win32.SafeHandles;

namespace LogExpert.Core.Classes.Log;

// Consecutive complete lines that end at EndPos; they start where the previous segment ends.
internal readonly record struct LineSegment (long EndPos, int LineCount);

// Finds the line boundaries of a local file by scanning its raw bytes on several threads, without decoding any text. Lines end
// as in PositionAwareStreamReaderDirect: \n, \r\n or a bare \r, and positions are raw bytes after the preamble (ADR 0010).
// Only complete lines are reported: an unterminated last line, or a \r at the very end that a \n may still follow, is left to
// the caller.
internal static class LineIndexer
{
    public const int DEFAULT_BLOCK_SIZE = 1 << 20;

    // Returns null when the encoding can't be split on bytes or isStopped returned true. Throws an IOException when the file can't
    // be read or became shorter.
    public static List<LineSegment>? Index (string fileName, int preambleLength, Encoding encoding, int linesPerSegment, int blockSize,
        Action<long> reportPosition, Func<bool> isStopped)
    {
        var cr = encoding.GetBytes("\r");
        var lf = encoding.GetBytes("\n");
        if (cr.Length != lf.Length || lf.Length is not (1 or 2 or 4))
        {
            return null;
        }

        // Windows runs the reads of a synchronous handle one after the other, so concurrent reads need an asynchronous one.
        using var file = File.OpenHandle(fileName, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, FileOptions.Asynchronous);
        var length = Math.Max(0, RandomAccess.GetLength(file) - preambleLength);
        length -= length % lf.Length;

        var blocks = new List<LineSegment>[(length + blockSize - 1) / blockSize];
        var nextBlock = -1;
        var completedBlocks = 0;

        try
        {
            _ = Parallel.For(0, Math.Min(ScanThreads.Count, blocks.Length), new ParallelOptions { MaxDegreeOfParallelism = ScanThreads.Count }, _ =>
            {
                var buffer = GC.AllocateUninitializedArray<byte>(blockSize + lf.Length);
                int block;

                // Taken in file order, so a hard disk still sees an almost sequential read.
                while (!isStopped() && (block = Interlocked.Increment(ref nextBlock)) < blocks.Length)
                {
                    var blockStart = (long)block * blockSize;
                    // One unit more than the block shows whether a \n follows a \r at its end.
                    var bytes = buffer.AsSpan(0, (int)Math.Min(blockSize + lf.Length, length - blockStart));
                    ReadExactly(file, bytes, preambleLength + blockStart);

                    blocks[block] = lf.Length switch
                    {
                        1 => FindSegments(bytes, cr[0], lf[0], blockSize, blockStart, linesPerSegment),
                        2 => FindSegments(MemoryMarshal.Cast<byte, ushort>(bytes), MemoryMarshal.Read<ushort>(cr), MemoryMarshal.Read<ushort>(lf), blockSize, blockStart, linesPerSegment),
                        _ => FindSegments(MemoryMarshal.Cast<byte, uint>(bytes), MemoryMarshal.Read<uint>(cr), MemoryMarshal.Read<uint>(lf), blockSize, blockStart, linesPerSegment)
                    };

                    reportPosition(Math.Min(length, (long)Interlocked.Increment(ref completedBlocks) * blockSize));
                }
            });
        }
        catch (AggregateException ex) when (ex.InnerExceptions.All(inner => inner is IOException))
        {
            throw new IOException(ex.InnerExceptions[0].Message, ex.InnerExceptions[0]);
        }

        return completedBlocks < blocks.Length ? null : Merge(blocks, linesPerSegment);
    }

    private static void ReadExactly (SafeFileHandle file, Span<byte> buffer, long offset)
    {
        while (buffer.Length > 0)
        {
            var read = RandomAccess.Read(file, buffer, offset);
            if (read == 0)
            {
                throw new EndOfStreamException();
            }

            buffer = buffer[read..];
            offset += read;
        }
    }

    // A line belongs to the block that holds the last unit of its terminator.
    private static List<LineSegment> FindSegments<T> (ReadOnlySpan<T> units, T cr, T lf, int blockSize, long blockStart, int linesPerSegment)
        where T : unmanaged, IEquatable<T>
    {
        var unitSize = Unsafe.SizeOf<T>();
        var blockUnits = Math.Min(units.Length, blockSize / unitSize);
        List<LineSegment> segments = [];
        var lineCount = 0;
        var position = 0;

        while (true)
        {
            var hit = units[position..blockUnits].IndexOfAny(cr, lf);
            if (hit < 0)
            {
                break;
            }

            var terminator = position + hit;
            if (units[terminator].Equals(cr))
            {
                if (terminator + 1 == units.Length)
                {
                    break;
                }

                if (units[terminator + 1].Equals(lf) && ++terminator == blockUnits)
                {
                    break;
                }
            }

            position = terminator + 1;
            if (++lineCount == linesPerSegment)
            {
                segments.Add(new LineSegment(blockStart + ((long)position * unitSize), lineCount));
                lineCount = 0;
            }
        }

        if (lineCount > 0)
        {
            segments.Add(new LineSegment(blockStart + ((long)position * unitSize), lineCount));
        }

        return segments;
    }

    // Blocks with few long lines would otherwise give one small segment each.
    private static List<LineSegment> Merge (List<LineSegment>[] blocks, int linesPerSegment)
    {
        List<LineSegment> merged = [];
        foreach (var segment in blocks.SelectMany(block => block))
        {
            if (merged.Count > 0 && merged[^1].LineCount + segment.LineCount <= linesPerSegment)
            {
                merged[^1] = new LineSegment(segment.EndPos, merged[^1].LineCount + segment.LineCount);
            }
            else
            {
                merged.Add(segment);
            }
        }

        return merged;
    }
}