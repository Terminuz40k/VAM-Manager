using System.Globalization;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace VarManager.Textures.Review;

/// <summary>Rendered text as a coverage plane (0..1), for drawing labels into sheets.</summary>
public sealed record TextBitmap(float[] Coverage, int Width, int Height);

/// <summary>
/// Renders label text with WPF's built-in text stack (FormattedText into a RenderTargetBitmap), so
/// sheets need no font files or packages. Grey-scale antialiased; the same text gives the same
/// pixels on the same machine. WPF needs an STA thread, so off one the work runs on a short-lived one.
/// </summary>
public static class TextRaster
{
    public const string FontFamilyName = "Segoe UI";

    /// <summary>Renders <paramref name="text"/> in one line at <paramref name="sizePixels"/> (semibold, or bold).</summary>
    public static TextBitmap Render(string text, double sizePixels, bool bold = false)
    {
        if (string.IsNullOrEmpty(text))
            return new TextBitmap([0f], 1, 1);
        if (Thread.CurrentThread.GetApartmentState() == ApartmentState.STA)
            return RenderOnThisThread(text, sizePixels, bold);

        TextBitmap? result = null;
        Exception? error = null;
        var thread = new Thread(() =>
        {
            try
            {
                result = RenderOnThisThread(text, sizePixels, bold);
            }
            catch (Exception ex)
            {
                error = ex;
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        if (error is not null)
            throw new InvalidOperationException("Couldn't render label text: " + error.Message, error);
        return result!;
    }

    private static TextBitmap RenderOnThisThread(string text, double size, bool bold)
    {
        var typeface = new Typeface(new FontFamily(FontFamilyName), FontStyles.Normal, bold ? FontWeights.Bold : FontWeights.SemiBold, FontStretches.Normal);
        var formatted = new FormattedText(text, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, typeface, size, Brushes.White, pixelsPerDip: 1.0);
        var width = Math.Max(1, (int)Math.Ceiling(formatted.WidthIncludingTrailingWhitespace));
        var height = Math.Max(1, (int)Math.Ceiling(formatted.Height));
        var visual = new DrawingVisual();
        TextOptions.SetTextFormattingMode(visual, TextFormattingMode.Display);
        TextOptions.SetTextRenderingMode(visual, TextRenderingMode.Grayscale);
        using (var context = visual.RenderOpen())
            context.DrawText(formatted, new Point(0, 0));
        var bitmap = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(visual);
        var pixels = new byte[width * height * 4];
        bitmap.CopyPixels(pixels, width * 4, 0);
        var coverage = new float[width * height];
        for (var i = 0; i < coverage.Length; i++)
            coverage[i] = pixels[i * 4 + 3] / 255f; // premultiplied white: alpha is the coverage
        return new TextBitmap(coverage, width, height);
    }
}
