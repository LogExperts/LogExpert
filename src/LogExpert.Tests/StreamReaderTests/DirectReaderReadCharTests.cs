using System.Text;

using LogExpert.Core.Classes.Log.Streamreaders;
using LogExpert.Core.Entities;
using LogExpert.Core.Helpers;

using NUnit.Framework;

namespace LogExpert.Tests.StreamReaderTests;

// Issue #757: XML mode reads through ReadChar, whose position must count raw bytes as well (ADR 0010).
[TestFixture]
[System.Diagnostics.CodeAnalysis.SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Unit Tests")]
public class DirectReaderReadCharTests
{
    private const string VALID_TEXT = "<e>plain</e>\r\n<e>Größe 日志</e>\n<e>🙂 𝄞</e><e>警告</e>\n";

    // The smallest array the pool rents, so characters are split at refills all the time.
    private const int TINY_READ_SIZE = 16;

    private static IEnumerable<TestCaseData> Encodings ()
    {
        Encoding[] encodings = [.. EncodingRegistry.OfferedEncodings, Encoding.BigEndianUnicode, Encoding.UTF32, EncodingRegistry.GetEncoding(54936), EncodingRegistry.GetEncoding(932)];
        return encodings.Select(encoding => new TestCaseData(encoding).SetArgDisplayNames(encoding.WebName));
    }

    private static IEnumerable<TestCaseData> InvalidUtf8Cases ()
    {
        yield return Case("StrayContinuationBytes", [0x80, 0x81, 0xFF]);
        yield return Case("TruncatedSequence", [0xE6, 0x97]);
        yield return Case("TruncatedSequenceTwice", [0xE6, 0xE6]);
        yield return Case("TruncatedSequenceBeforeValidOne", [0xF0, 0x9F, 0x99, 0xE6, 0x97, 0xA5]);
        yield return Case("OverlongAndEncodedSurrogate", [0xC0, 0xAF, 0xED, 0xA0, 0x80]);
        yield return Case("GenuineReplacementCharacter", [0xEF, 0xBF, 0xBD]);
        yield return Case("SecondByteOrderMark", [0xEF, 0xBB, 0xBF]);

        static TestCaseData Case (string name, byte[] bytes) => new TestCaseData(bytes).SetArgDisplayNames(name);
    }

    [TestCaseSource(nameof(InvalidUtf8Cases))]
    public void ReadChar_InvalidUtf8_CountsRawBytes (byte[] invalid)
    {
        AssertMatchesRawBytes([.. "<e>a</e>"u8, .. invalid, .. "<e>b</e>\n"u8], Encoding.UTF8);
        AssertMatchesRawBytes([.. "<e>a</e>"u8, .. invalid], Encoding.UTF8);
    }

    [TestCaseSource(nameof(Encodings))]
    public void ReadChar_ValidText_CountsRawBytes (Encoding encoding)
    {
        AssertMatchesRawBytes(encoding.GetBytes(VALID_TEXT), encoding);
    }

    [TestCaseSource(nameof(Encodings))]
    public void ReadChar_RandomBytes_CountsRawBytes (Encoding encoding)
    {
        for (var seed = 0; seed < 50; seed++)
        {
            var random = new Random(seed);
            var bytes = new byte[random.Next(1, 400)];
            random.NextBytes(bytes);

            AssertMatchesRawBytes([.. bytes, .. encoding.GetBytes("<e>日志</e>"), .. bytes], encoding);
        }
    }

    [Test]
    public void ReadChar_SequenceAtBufferBoundary_CountsRawBytes ([Range(65_532, 65_536)] int prefixLength)
    {
        byte[] data = [.. Encoding.UTF8.GetBytes(new string('A', prefixLength)), .. "🙂日"u8, 0xE6, 0x97, .. "<e>b</e>\n"u8];

        var (text, position) = ReadToEnd(data, Encoding.UTF8, readSize: 65_536);

        Assert.That(text, Is.EqualTo(Encoding.UTF8.GetString(data)));
        Assert.That(position, Is.EqualTo(data.Length));
    }

    [Test]
    public void ReadChar_ByteOrderMark_IsNotCounted ()
    {
        byte[] data = [.. Encoding.UTF8.GetPreamble(), .. "🙂"u8, 0xFF];

        var (text, position) = ReadToEnd(data, Encoding.UTF8, TINY_READ_SIZE);

        Assert.That(text, Is.EqualTo("🙂\uFFFD"));
        Assert.That(position, Is.EqualTo(data.Length - 3));
    }

    // XmlLogReader calls again after the end of the file, to wait for the rest of an event.
    [Test]
    public void ReadChar_FileGrowsAfterEnd_ReadsTheNewText ()
    {
        using var stream = new MemoryStream();
        stream.Write("a🙂"u8);
        using var reader = CreateReader(stream, Encoding.UTF8, TINY_READ_SIZE);

        Assert.That(ReadToEnd(reader), Is.EqualTo("a🙂"));
        Assert.That(reader.ReadChar(), Is.EqualTo(-1));

        _ = stream.Seek(0, SeekOrigin.End);
        stream.Write("日b"u8);
        _ = stream.Seek(-4, SeekOrigin.End);

        Assert.That(ReadToEnd(reader), Is.EqualTo("日b"));
        Assert.That(reader.Position, Is.EqualTo(stream.Length));
    }

    // The next poll reads on from the position with a new reader. Counting the half code unit would shift every later one.
    [TestCase(1200)]
    [TestCase(12000)]
    public void ReadChar_FileEndsInsideACodeUnit_LeavesItForTheNextRead (int codePage)
    {
        var encoding = EncodingRegistry.GetEncoding(codePage);
        var data = encoding.GetBytes("<e>a</e>\n<e>b</e>");
        var firstLength = encoding.GetByteCount("<e>a</e>");

        using var firstStream = new MemoryStream(data[..(firstLength + 1)]);
        using var firstReader = CreateReader(firstStream, encoding, TINY_READ_SIZE);
        Assert.That(ReadToEnd(firstReader), Is.EqualTo("<e>a</e>"));
        Assert.That(firstReader.Position, Is.EqualTo(firstLength));

        using var stream = new MemoryStream(data);
        using var reader = CreateReader(stream, encoding, TINY_READ_SIZE);
        reader.Position = firstReader.Position;
        Assert.That(ReadToEnd(reader), Is.EqualTo("\n<e>b</e>"));
        Assert.That(reader.Position, Is.EqualTo(data.Length));
    }

    // The first character leaves the second half of the emoji, or the start of the next character, in the reader.
    [TestCase(new byte[] { 0xF0, 0x9F, 0x99, 0x82 }, TestName = "ReadChar_SeekAfterFirstHalfOfASurrogatePair_StartsClean")]
    [TestCase(new byte[] { 0xE6, 0xE6 }, TestName = "ReadChar_SeekAfterBrokenSequence_StartsClean")]
    public void ReadChar_Seek_StartsClean (byte[] first)
    {
        byte[] data = [.. first, .. "日"u8];
        using var stream = new MemoryStream(data);
        using var reader = CreateReader(stream, Encoding.UTF8, TINY_READ_SIZE);
        _ = reader.ReadChar();

        reader.Position = first.Length;

        Assert.That(reader.ReadChar(), Is.EqualTo('日'));
        Assert.That(reader.Position, Is.EqualTo(data.Length));
    }

    [Test]
    public void ReadChar_DoesNotAllocatePerCharacter ([Values(65001, 1200)] int codePage)
    {
        var encoding = EncodingRegistry.GetEncoding(codePage);
        var data = encoding.GetBytes(string.Concat(Enumerable.Repeat(VALID_TEXT, 2_000)));
        using var stream = new MemoryStream(data);
        using var reader = CreateReader(stream, encoding, readSize: 65_536);

        // The first pass creates the decoder.
        _ = CountChars(reader);
        reader.Position = 0;

        var before = GC.GetAllocatedBytesForCurrentThread();
        var count = CountChars(reader);
        var allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        Assert.That(count, Is.GreaterThan(50_000));
        Assert.That(allocated, Is.LessThan(1_024));

        static int CountChars (PositionAwareStreamReaderDirect reader)
        {
            var count = 0;
            while (reader.ReadChar() != -1)
            {
                count++;
            }

            return count;
        }
    }

    // The text is what a StreamReader decodes. After each end tag, reading on from the position must give the rest of it.
    private static void AssertMatchesRawBytes (byte[] data, Encoding encoding)
    {
        using var stream = new MemoryStream(data);
        using var reader = CreateReader(stream, encoding, TINY_READ_SIZE);

        // Part of a code unit at the end is not read.
        var bytes = data.AsMemory(reader.PreambleLength);
        bytes = bytes[..^(bytes.Length % encoding.GetByteCount("\n"))];
        var expected = Decode(bytes, encoding);

        var text = new StringBuilder();
        for (var next = reader.ReadChar(); next != -1; next = reader.ReadChar())
        {
            _ = text.Append((char)next);

            if (next == '>' && text.ToString().EndsWith("</e>", StringComparison.Ordinal))
            {
                var rest = Decode(bytes[(int)reader.Position..], encoding);
                Assert.That(rest, Is.EqualTo(expected[text.Length..]), $"Text after position {reader.Position}");
            }
        }

        Assert.That(text.ToString(), Is.EqualTo(expected));
        Assert.That(reader.Position, Is.EqualTo(bytes.Length));
    }

    private static string Decode (ReadOnlyMemory<byte> data, Encoding encoding)
    {
        // Like StreamReader: decode what was read, then flush at the end of the file.
        var decoder = encoding.GetDecoder();
        var chars = new char[encoding.GetMaxCharCount(data.Length)];
        var count = decoder.GetChars(data.Span, chars, flush: false);
        count += decoder.GetChars([], chars.AsSpan(count), flush: true);
        return new string(chars, 0, count);
    }

    private static (string Text, long Position) ReadToEnd (byte[] data, Encoding encoding, int readSize)
    {
        using var stream = new MemoryStream(data);
        using var reader = CreateReader(stream, encoding, readSize);
        return (ReadToEnd(reader), reader.Position);
    }

    private static string ReadToEnd (PositionAwareStreamReaderDirect reader)
    {
        var text = new StringBuilder();
        for (var next = reader.ReadChar(); next != -1; next = reader.ReadChar())
        {
            _ = text.Append((char)next);
        }

        return text.ToString();
    }

    private static PositionAwareStreamReaderDirect CreateReader (Stream stream, Encoding encoding, int readSize)
    {
        return new PositionAwareStreamReaderDirect(stream, new EncodingOptions { Encoding = encoding }, 500) { ReadSize = readSize };
    }
}