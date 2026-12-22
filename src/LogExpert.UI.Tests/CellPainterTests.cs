using System.Runtime.Versioning;

using LogExpert.UI.Entities;

using NUnit.Framework;

namespace LogExpert.UI.Tests;

[TestFixture]
[Apartment(ApartmentState.STA)]
[SupportedOSPlatform("windows")]
public class CellPainterTests
{
    private const TextFormatFlags FLAGS = TextFormatFlags.Left | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix | TextFormatFlags.PreserveGraphicsClipping
        | TextFormatFlags.NoPadding | TextFormatFlags.VerticalCenter | TextFormatFlags.TextBoxControl;

    private static readonly string[] _texts =
    [
        "2026-01-01 10:00:00.123 INFO worker-7 request 42 took 13 ms", " leading and trailing ", "iiiWWW{}[]|\\/_^~`&&", "Größe änderung ÄÖÜß €",
        "Спасибо большое", "日志文件 中文测试", "emoji 🙂🚀 mixed", "עברית and العربية together", "a\u0301 combining e\u0308", "tab\there", "", "x",
        "a != b => c -> d === e <= f >= g www :: // /* */", new('m', 9_000), new('ü', 9_000)
    ];

    [Test]
    public void TextLooksAndMeasuresAsWithTextRenderer (
        [Values("Courier New", "Consolas", "Cascadia Code", "Cascadia Mono", "Lucida Console", "Segoe UI", "Arial")] string family,
        [Values(8.25f, 9f, 10f, 11.3f, 14f)] float size,
        [Values(FontStyle.Regular, FontStyle.Bold, FontStyle.Bold | FontStyle.Italic)] FontStyle style,
        [Values(15, 20, 25)] int rowHeight)
    {
        AssertSameAsTextRenderer(family, size, style, _texts, new Rectangle(3, 2, 420, rowHeight));
    }

    [Test]
    public void OtherStylesLookAsWithTextRenderer (
        [Values("Courier New", "Consolas", "Cascadia Mono", "Lucida Console", "Segoe UI")] string family,
        [Values(FontStyle.Italic, FontStyle.Underline, FontStyle.Strikeout, FontStyle.Bold | FontStyle.Underline)] FontStyle style)
    {
        AssertSameAsTextRenderer(family, 9, style, _texts, new Rectangle(3, 2, 420, 20));
    }

    // A line with a highlighted word far to the right: the text before it is much longer than GDI takes at once.
    [Test]
    public void TextFarBeyondTheVisiblePart_LooksAsWithTextRenderer ([Values(3, -1_003, -100_000)] int left)
    {
        AssertSameAsTextRenderer("Courier New", 9, FontStyle.Regular, [new string('m', 20_000)], new Rectangle(left, 2, 240_000, 20));
    }

    // TextRenderer is no reference here: it measures 40,000 characters too wide and 60,000 as 0.
    [Test]
    public void ExtremelyLongText_IsMeasuredExactly ([Values(40_000, 100_000)] int length)
    {
        using var font = new Font("Courier New", 9);
        using var cellFont = new CellFont(font);
        using var screen = Graphics.FromHwnd(0);
        using var painter = new CellPainter(screen, Rectangle.Empty);

        Assert.That(painter.MeasureText(new string('m', length), cellFont), Is.EqualTo(length * painter.MeasureWithGdi("m", cellFont).Width));
    }

    private static void AssertSameAsTextRenderer (string family, float size, FontStyle style, string[] texts, Rectangle cell)
    {
        using var font = new Font(family, size, style);
        Assume.That(font.Name, Is.EqualTo(family), "font is not installed");
        using var cellFont = new CellFont(font);
        foreach (var text in texts)
        {
            var clip = new Rectangle(0, 0, 400, 25);
            int expectedWidth;
            using var expected = Paint(graphics =>
            {
                graphics.SetClip(clip);
                graphics.FillRectangle(Brushes.LightYellow, cell);
                TextRenderer.DrawText(graphics, text, font, cell, Color.DarkBlue, FLAGS);
            });
            using (var graphics = Graphics.FromImage(expected))
            {
                expectedWidth = TextRenderer.MeasureText(graphics, text, font, cell.Size, FLAGS).Width;
            }

            var width = 0;
            using var actual = Paint(graphics =>
            {
                using var painter = new CellPainter(graphics, clip);
                painter.Fill(cell, Color.LightYellow);
                painter.DrawText(text, cellFont, cell, Color.DarkBlue);
                width = painter.MeasureText(text, cellFont);
            });

            Assert.That(width, Is.EqualTo(expectedWidth), $"width of '{text[..Math.Min(text.Length, 60)]}'");
            Assert.That(Pixels(actual), Is.EqualTo(Pixels(expected)), $"pixels of '{text[..Math.Min(text.Length, 60)]}'");
        }
    }

    [TestCase(255, 10, 20, 30)]
    [TestCase(0, 200, 200, 200)]
    [TestCase(128, 105, 110, 115)]
    public void Blend_GivesTheColorThatIsSeen (int alpha, int red, int green, int blue)
    {
        var blended = CellPainter.Blend(Color.FromArgb(alpha, 10, 20, 30), Color.FromArgb(200, 200, 200));

        Assert.That(blended.R, Is.EqualTo(red).Within(1));
        Assert.That(blended.G, Is.EqualTo(green).Within(1));
        Assert.That(blended.B, Is.EqualTo(blue).Within(1));
        Assert.That(blended.A, Is.EqualTo(255));
    }

    // Into a screen buffer, like a double-buffered grid. In a bitmap, GDI does not see what GDI+ painted before.
    private static Bitmap Paint (Action<Graphics> paint)
    {
        var bitmap = new Bitmap(440, 30);
        using var screen = Graphics.FromHwnd(0);
        using var buffer = BufferedGraphicsManager.Current.Allocate(screen, new Rectangle(Point.Empty, bitmap.Size));
        buffer.Graphics.Clear(Color.White);
        paint(buffer.Graphics);
        using var target = Graphics.FromImage(bitmap);
        buffer.Render(target);
        return bitmap;
    }

    private static int[] Pixels (Bitmap bitmap)
    {
        var data = bitmap.LockBits(new Rectangle(Point.Empty, bitmap.Size), System.Drawing.Imaging.ImageLockMode.ReadOnly, System.Drawing.Imaging.PixelFormat.Format32bppRgb);
        var pixels = new int[bitmap.Width * bitmap.Height];
        System.Runtime.InteropServices.Marshal.Copy(data.Scan0, pixels, 0, pixels.Length);
        bitmap.UnlockBits(data);
        return [.. pixels.Select(pixel => pixel & 0xFFFFFF)];
    }
}