using System.Text;

using LogExpert.Core.Classes.Log.Streamreaders;
using LogExpert.Core.Classes.xml;
using LogExpert.Core.Entities;
using LogExpert.Core.Helpers;

using NUnit.Framework;

namespace LogExpert.Tests.StreamReaderTests;

[TestFixture]
public class XmlLogReaderTests
{
    private const string FIRST = "<log4j:event>first</log4j:event>";
    private const string SECOND = "<log4j:event>日志</log4j:event>";

    // The next poll reads on from the position with a new reader, so an event that is not complete yet must not count.
    [Test]
    public void ReadLine_IncompleteEvent_LeavesItForTheNextRead (
        [Values("<", "<log4j:ev", "<log4j:event>日", "<log4j:event>日志</log4j:ev")] string written,
        [Values(65001, 1200)] int codePage)
    {
        var encoding = EncodingRegistry.GetEncoding(codePage);

        // The broken character directly before the event is only recognized when '<' is decoded.
        byte[] broken = codePage == 1200 ? [0x3D, 0xD8] : [0xE6];
        byte[] start = [.. encoding.GetBytes(FIRST), .. broken];

        using var firstReader = CreateReader(new MemoryStream([.. start, .. encoding.GetBytes(written)]), encoding);
        Assert.That(firstReader.ReadLine(), Is.EqualTo(FIRST));
        Assert.That(firstReader.ReadLine(), Is.Null);
        Assert.That(firstReader.Position, Is.EqualTo(start.Length));

        using var reader = CreateReader(new MemoryStream([.. start, .. encoding.GetBytes(SECOND)]), encoding);
        reader.Position = firstReader.Position;
        Assert.That(reader.ReadLine(), Is.EqualTo(SECOND));
    }

    // A logger that was killed inside a start tag and writes on after its restart.
    [Test]
    public void ReadLine_BrokenStartTagBeforeEvent_ReadsTheEvent ()
    {
        using var reader = CreateReader(new MemoryStream(Encoding.UTF8.GetBytes("<log4j:ev" + FIRST)), Encoding.UTF8);

        Assert.That(reader.ReadLine(), Is.EqualTo(FIRST));
    }

    // Glassfish's field separator is also the first character of its end tag.
    [TestCase("[#|time||#]", TestName = "ReadLine_GlassfishEventWithEmptyMessage_EndsAtItsEndTag")]
    [TestCase("[#|time|a||#]", TestName = "ReadLine_GlassfishMessageEndsInSeparator_EndsAtItsEndTag")]
    [TestCase("[#|time|a|#|#]", TestName = "ReadLine_GlassfishMessageEndsInPartOfEndTag_EndsAtItsEndTag")]
    public void ReadLine_EndTagAfterPartOfItself_EndsTheEvent (string text)
    {
        using var reader = CreateReader(new MemoryStream(Encoding.UTF8.GetBytes(text + "\n\n[#|time|next|#]\n\n")), Encoding.UTF8);
        reader.StartTag = "[#|";
        reader.EndTag = "|#]";

        Assert.That(reader.ReadLine(), Is.EqualTo(text));
        Assert.That(reader.ReadLine(), Is.EqualTo("[#|time|next|#]"));
        Assert.That(reader.ReadLine(), Is.Null);
    }

    [Test]
    public void ReadLine_RestArrivesWhileWaiting_KeepsTheSplitCharacter ()
    {
        var data = Encoding.UTF8.GetBytes(FIRST + SECOND);
        var insideCharacter = Encoding.UTF8.GetByteCount(FIRST + "<log4j:event>") + 1;

        using var reader = CreateReader(new PausingStream(data, insideCharacter), Encoding.UTF8);

        Assert.That(reader.ReadLine(), Is.EqualTo(FIRST));
        Assert.That(reader.ReadLine(), Is.EqualTo(SECOND));
        Assert.That(reader.Position, Is.EqualTo(data.Length));
    }

    private static XmlLogReader CreateReader (Stream stream, Encoding encoding)
    {
        return new XmlLogReader(new PositionAwareStreamReaderDirect(stream, new EncodingOptions { Encoding = encoding }, 500));
    }

    // Seems to end at a position, like a file whose writer has not flushed the rest yet, until the reader waits. That
    // takes three empty reads: BufferedStream tries again, the broken character is returned, then the end of the file.
    private sealed class PausingStream (byte[] data, int pauseAt) : MemoryStream(data)
    {
        private int _emptyReads = 3;

        public override int Read (byte[] buffer, int offset, int count)
        {
            if (_emptyReads == 0)
            {
                return base.Read(buffer, offset, count);
            }

            var bytesRead = base.Read(buffer, offset, (int)Math.Min(count, pauseAt - Position));
            if (bytesRead == 0)
            {
                _emptyReads--;
            }

            return bytesRead;
        }
    }
}