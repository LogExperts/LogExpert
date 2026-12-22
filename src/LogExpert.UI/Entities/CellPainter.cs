using System.Drawing;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace LogExpert.UI.Entities;

// Paints with GDI on the device context of a Graphics. Getting and releasing the context takes longer than drawing a text, and
// TextRenderer does it for every single one; here everything a cell consists of shares one.
[SupportedOSPlatform("windows")]
internal sealed partial class CellPainter : IDisposable
{
    private const uint ETO_OPAQUE = 0x2;
    private const uint ETO_CLIPPED = 0x4;
    private const int TRANSPARENT = 1;
    private const uint DT_VCENTER = 0x4;
    private const uint DT_SINGLELINE = 0x20;
    private const uint DT_CALCRECT = 0x400;
    private const uint DT_NOPREFIX = 0x800;
    private const uint DT_EDITCONTROL = 0x2000;
    private const uint TEXT_FLAGS = DT_VCENTER | DT_SINGLELINE | DT_NOPREFIX | DT_EDITCONTROL;

    private readonly Graphics _graphics;
    private readonly nint _hdc;
    private readonly int _savedState;
    private readonly Rectangle _clip;
    private CellFont? _selectedFont;

    // The Graphics must not be used until this is disposed.
    public CellPainter (Graphics graphics, Rectangle clip)
    {
        _graphics = graphics;
        _hdc = graphics.GetHdc();
        _savedState = SaveDC(_hdc);
        _clip = clip;
        _ = IntersectClipRect(_hdc, clip.Left, clip.Top, clip.Right, clip.Bottom);
        _ = SetBkMode(_hdc, TRANSPARENT);
    }

    public void Fill (Rectangle rectangle, Color color)
    {
        var bounds = Rect.From(rectangle);
        _ = SetBkColor(_hdc, ColorTranslator.ToWin32(color));
        _ = ExtTextOutW(_hdc, 0, 0, ETO_OPAQUE, in bounds, default, 0, 0);
    }

    // GDI ignores alpha.
    public static Color Blend (Color color, Color background)
    {
        int Channel (int over, int under) => ((over * color.A) + (under * (255 - color.A)) + 127) / 255;
        return color.A == 255 ? color : Color.FromArgb(Channel(color.R, background.R), Channel(color.G, background.G), Channel(color.B, background.B));
    }

    // The same output as TextRenderer.DrawText with SingleLine, VerticalCenter, NoPrefix, NoPadding and TextBoxControl.
    public void DrawText (ReadOnlySpan<char> text, CellFont font, Rectangle rectangle, Color color)
    {
        var bounds = Rect.From(rectangle);
        Select(font);
        _ = SetTextColor(_hdc, ColorTranslator.ToWin32(color));
        if (font.FixedWidth(this) is var charWidth and > 0 && IsPrintableAscii(text))
        {
            // DrawText analyses every text for complex scripts, which takes longer than drawing it.
            // ExtTextOut takes a limited number of characters; the others are clipped anyway. One more on each side for overhang.
            var skipped = Math.Clamp(((_clip.Left - rectangle.Left) / charWidth) - 1, 0, text.Length);
            var left = rectangle.Left + (skipped * charWidth);
            var visibleWidth = Math.Max(0, Math.Min(rectangle.Right, _clip.Right) - left);
            text = text.Slice(skipped, Math.Min(text.Length - skipped, (visibleWidth / charWidth) + 2));

            // Like DrawText, this rounds towards zero when the text is higher than the row.
            var top = rectangle.Top + ((rectangle.Height - font.Height(this)) / 2);
            _ = ExtTextOutW(_hdc, left, top, ETO_CLIPPED, in bounds, text, text.Length, 0);
        }
        else
        {
            _ = DrawTextW(_hdc, text, text.Length, ref bounds, TEXT_FLAGS);
        }
    }

    public int MeasureText (ReadOnlySpan<char> text, CellFont font)
    {
        return font.FixedWidth(this) is var charWidth and > 0 && IsPrintableAscii(text)
            ? text.Length * charWidth
            : MeasureWithGdi(text, font).Width;
    }

    public void Dispose ()
    {
        _ = RestoreDC(_hdc, _savedState);
        _graphics.ReleaseHdc(_hdc);
    }

    internal Size MeasureWithGdi (ReadOnlySpan<char> text, CellFont font)
    {
        Rect bounds = default;
        Select(font);
        _ = DrawTextW(_hdc, text, text.Length, ref bounds, (TEXT_FLAGS & ~DT_VCENTER) | DT_CALCRECT);
        return new Size(bounds.Right - bounds.Left, bounds.Bottom - bounds.Top);
    }

    private static bool IsPrintableAscii (ReadOnlySpan<char> text) => !text.ContainsAnyExceptInRange(' ', '~');

    private void Select (CellFont font)
    {
        if (_selectedFont != font)
        {
            _ = SelectObject(_hdc, font.Handle);
            _selectedFont = font;
        }
    }

    [LibraryImport("gdi32.dll")]
    private static partial int SaveDC (nint hdc);

    [LibraryImport("gdi32.dll")]
    private static partial int RestoreDC (nint hdc, int savedState);

    [LibraryImport("gdi32.dll")]
    private static partial int IntersectClipRect (nint hdc, int left, int top, int right, int bottom);

    [LibraryImport("gdi32.dll")]
    private static partial int SetBkMode (nint hdc, int mode);

    [LibraryImport("gdi32.dll")]
    private static partial int SetBkColor (nint hdc, int color);

    [LibraryImport("gdi32.dll")]
    private static partial int SetTextColor (nint hdc, int color);

    [LibraryImport("gdi32.dll")]
    private static partial nint SelectObject (nint hdc, nint handle);

    [LibraryImport("gdi32.dll", StringMarshalling = StringMarshalling.Utf16)]
    private static partial int ExtTextOutW (nint hdc, int x, int y, uint options, in Rect bounds, ReadOnlySpan<char> text, int count, nint spacing);

    [LibraryImport("user32.dll", StringMarshalling = StringMarshalling.Utf16)]
    private static partial int DrawTextW (nint hdc, ReadOnlySpan<char> text, int length, ref Rect bounds, uint format);

    private struct Rect
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;

        public static Rect From (Rectangle rectangle)
        {
            return new Rect { Left = rectangle.Left, Top = rectangle.Top, Right = rectangle.Right, Bottom = rectangle.Bottom };
        }
    }
}

// A font as GDI uses it.
[SupportedOSPlatform("windows")]
internal sealed partial class CellFont : IDisposable
{
    private const int SAMPLE_LENGTH = 100;
    private const uint OUT_TT_PRECIS = 4;

    // Look the same without DrawText's analysis of the text, see CellPainterTests. Others have ligatures or adjust the space
    // between letters, even some with a fixed width.
    private static readonly string[] _simpleFonts = ["Courier New", "Consolas", "Lucida Console"];

    private static readonly float _systemDpi = GetSystemDpi();

    private readonly bool _isSimple;
    private int _fixedWidth = -1;
    private int _height;

    // The same handle as TextRenderer uses: it rounds the height up, Font.ToHfont does not.
    public CellFont (Font font)
    {
        Handle = CreateFontW(-(int)Math.Ceiling(_systemDpi * font.SizeInPoints / 72), 0, 0, 0, font.Bold ? 700 : 400, font.Italic ? 1u : 0,
            font.Underline ? 1u : 0, font.Strikeout ? 1u : 0, font.GdiCharSet, OUT_TT_PRECIS, 0, 0, 0, font.FontFamily.Name);
        _isSimple = _simpleFonts.Contains(font.FontFamily.Name);
    }

    public nint Handle { get; private set; }

    // Width of every ASCII character; 0 when text of this font must be measured and drawn by DrawText.
    public int FixedWidth (CellPainter painter)
    {
        if (_fixedWidth < 0)
        {
            var narrow = painter.MeasureWithGdi(new string('i', SAMPLE_LENGTH), this).Width;
            var wide = painter.MeasureWithGdi(new string('W', SAMPLE_LENGTH), this).Width;
            _fixedWidth = _isSimple && narrow == wide && narrow % SAMPLE_LENGTH == 0 ? narrow / SAMPLE_LENGTH : 0;
        }

        return _fixedWidth;
    }

    public int Height (CellPainter painter)
    {
        return _height > 0 ? _height : _height = painter.MeasureWithGdi("X", this).Height;
    }

    public void Dispose ()
    {
        if (Handle != 0)
        {
            _ = DeleteObject(Handle);
            Handle = 0;
        }
    }

    // Once per process, like TextRenderer, which also measures the columns.
    private static float GetSystemDpi ()
    {
        using var screen = Graphics.FromHwnd(0);
        return screen.DpiY;
    }

    [LibraryImport("gdi32.dll", StringMarshalling = StringMarshalling.Utf16)]
    private static partial nint CreateFontW (int height, int width, int escapement, int orientation, int weight, uint italic, uint underline, uint strikeOut,
        uint charSet, uint outputPrecision, uint clipPrecision, uint quality, uint pitchAndFamily, string faceName);

    [LibraryImport("gdi32.dll")]
    private static partial int DeleteObject (nint handle);
}