using System.Text;

using LogExpert.Core.Entities;

namespace LogExpert.Core.Classes.Log.Streamreaders;

public abstract class PositionAwareStreamReaderBase : LogStreamReaderBase
{

    #region Fields

    private readonly BufferedStream _stream;

    private readonly int _preambleLength;

    private long _position;

    private static readonly Encoding[] _preambleEncodings =
    [
        Encoding.UTF8,
        Encoding.UTF32, // before UTF-16 LE, whose preamble is the first half of this one
        new UTF32Encoding(bigEndian: true, byteOrderMark: true),
        Encoding.Unicode,
        Encoding.BigEndianUnicode
    ];

    #endregion

    #region cTor

    protected PositionAwareStreamReaderBase (Stream stream, EncodingOptions encodingOptions, int maximumLineLength)
    {
        ArgumentNullException.ThrowIfNull(stream);

        if (!stream.CanRead)
        {
            throw new ArgumentException("Stream must support reading.", nameof(stream));
        }

        if (!stream.CanSeek)
        {
            throw new ArgumentException("Stream must support seeking.", nameof(stream));
        }

        _stream = new BufferedStream(stream);

        // A negative cap counts as 0, so every reader can slice with it unchecked.
        MaximumLineLength = Math.Max(maximumLineLength, 0);

        (_preambleLength, Encoding? detectedEncoding) = DetectPreambleLength(_stream);

        Encoding = DetermineEncoding(encodingOptions, detectedEncoding);

        Position = 0;
    }

    #endregion

    #region Properties

    /// <summary>
    /// Current position in the stream.
    /// </summary>
    public sealed override long Position
    {
        get => _position;
        set
        {
            /*
             * 1: Sometime commented (+Encoding.GetPreamble().Length)
             * 2: Date 1.1 3207
             * 3: Error Message from Piet because of Unicode-Bugs.
             *    No Idea, if this is OK.
             * 4: 27.07.09: Preamble-Length is now calculated in CT, because Encoding.GetPreamble().Length
             *    always delivers a fixed length (does not mater what kind of data)
             */
            _position = value; //  +Encoding.GetPreamble().Length;      // 1
                               //stream.Seek(pos, SeekOrigin.Begin);     // 2
                               //stream.Seek(pos + Encoding.GetPreamble().Length, SeekOrigin.Begin);  // 3
            _ = _stream.Seek(_position + _preambleLength, SeekOrigin.Begin); // 4

            ResetReader();
        }
    }

    public sealed override Encoding Encoding { get; }

    public sealed override bool IsBufferComplete => true;

    protected int MaximumLineLength { get; }

    // Bytes of the byte order mark, which Position does not count.
    internal int PreambleLength => _preambleLength;

    #endregion

    #region Public methods

    /// <summary>
    /// Destroy and release the current stream reader.
    /// </summary>
    /// <param name="disposing">Specifies whether or not the managed objects should be released.</param>
    protected override void Dispose (bool disposing)
    {
        if (disposing)
        {
            _stream.Dispose();
            IsDisposed = true;
        }
    }

    protected abstract void ResetReader ();

    /// <summary>
    /// The raw byte stream, positioned where <see cref="Position"/> points (past the preamble), for
    /// readers that decode bytes themselves.
    /// </summary>
    protected Stream GetByteStream ()
    {
        ObjectDisposedException.ThrowIf(IsDisposed, GetType());
        return _stream;
    }

    protected void MovePosition (int offset)
    {
        _position += offset;
    }

    #endregion

    #region Private Methods

    public static Encoding DetermineEncoding (EncodingOptions options, Encoding detectedEncoding)
    {
        return options?.Encoding != null
            ? options.Encoding
            : detectedEncoding ?? options?.DefaultEncoding ?? Encoding.Default;
    }

    /// <summary>
    /// Determines the actual number of preamble bytes in the file and the Encoding.
    /// </summary>
    /// <param name="stream"></param>
    /// <returns>Number of preamble bytes in the file and the Encoding if there is one</returns>
    public static (int length, Encoding? detectedEncoding) DetectPreambleLength (Stream stream)
    {
        /*
        UTF-8:                          EF BB BF
        UTF-16-Big-Endian-Byteorder:    FE FF
        UTF-16-Little-Endian-Byteorder: FF FE
        UTF-32-Big-Endian-Byteorder:    00 00 FE FF
        UTF-32-Little-Endian-Byteorder: FF FE 00 00
        */

        if (!stream.CanSeek)
        {
            return (0, null);
        }

        var originalPos = stream.Position;
        Span<byte> buffer = stackalloc byte[4];
        _ = stream.Seek(0, SeekOrigin.Begin);
        var readBytes = stream.Read(buffer);
        _ = stream.Seek(originalPos, SeekOrigin.Begin);

        foreach (var encoding in _preambleEncodings)
        {
            var preamble = encoding.GetPreamble();
            if (buffer[..readBytes].StartsWith(preamble))
            {
                return (preamble.Length, encoding);
            }
        }

        return (0, null);
    }

    #endregion
}