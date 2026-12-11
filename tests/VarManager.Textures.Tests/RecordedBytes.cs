using System.IO;
using System.Security.Cryptography;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace VarManager.Textures.Tests;

/// <summary>
/// Tests that pin outputs to hashes recorded on the development PC. The last bits of Math.Pow, Exp, Cbrt
/// and so on come from the Windows C runtime, and the PNG bytes from Windows' own encoder, so another
/// Windows version (GitHub's CI runs Windows Server) can write other bytes from the same code. These tests
/// run only where a probe of both gives the recorded values; elsewhere they are reported as skipped.
/// The probe calls .NET and WPF directly, never our own code, so a change in our code can't skip them.
/// If they start to skip on the development PC (a Windows or .NET update), record the hashes again.
/// </summary>
internal static class RecordedBytes
{
    private const string RecordedMaths = "b024f2571683ef59";
    private const string RecordedPng = "0624a2ea621d8fa0";

    public static string? SkipReason { get; } = Check();

    private static string? Check()
    {
        var maths = Maths();
        var png = Png();
        var differs = new List<string>();
        if (maths != RecordedMaths)
            differs.Add($"maths functions ({maths})");
        if (png != RecordedPng)
            differs.Add($"PNG encoder ({png})");
        return differs.Count == 0 ? null : $"Recorded bytes: this Windows differs from the one they were recorded on: {string.Join(", ", differs)}.";
    }

    private static string Maths()
    {
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        for (var i = 1; i <= 20000; i++)
        {
            var x = i / 20000.0;
            var f = (float)x;
            writer.Write(Math.Pow(x, 2.4));
            writer.Write(Math.Pow(x, 1 / 2.4));
            writer.Write(Math.Cbrt(x));
            writer.Write(Math.Exp(-8 * x));
            writer.Write(Math.Log(x));
            writer.Write(Math.Sin(6.3 * x));
            writer.Write(Math.Cos(6.3 * x));
            writer.Write(Math.Atan2(x, 0.3));
            writer.Write(MathF.Pow(f, 2.4f));
            writer.Write(MathF.Pow(f, 1 / 2.4f));
            writer.Write(MathF.Exp(-8 * f));
            writer.Write(MathF.Log(f));
            writer.Write(MathF.Atan2(f, 0.3f));
        }
        writer.Flush();
        return Short(stream.ToArray());
    }

    private static string Png()
    {
        const int size = 64;
        var pixels = new byte[size * size * 3];
        var value = 1u;
        for (var i = 0; i < pixels.Length; i++)
        {
            value = value * 1664525 + 1013904223;
            pixels[i] = (byte)(i / 64 + (value >> 28));
        }
        var encoder = new PngBitmapEncoder { Interlace = PngInterlaceOption.Off };
        encoder.Frames.Add(BitmapFrame.Create(BitmapSource.Create(size, size, 96, 96, PixelFormats.Bgr24, null, pixels, size * 3)));
        using var stream = new MemoryStream();
        encoder.Save(stream);
        return Short(stream.ToArray());
    }

    private static string Short(byte[] bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes))[..16];
}

/// <summary>A fact that pins recorded output bytes: skipped where Windows writes other bytes.</summary>
internal sealed class RecordedBytesFactAttribute : FactAttribute
{
    public RecordedBytesFactAttribute() => Skip = RecordedBytes.SkipReason;
}

/// <summary>A theory that pins recorded output bytes: skipped where Windows writes other bytes.</summary>
internal sealed class RecordedBytesTheoryAttribute : TheoryAttribute
{
    public RecordedBytesTheoryAttribute() => Skip = RecordedBytes.SkipReason;
}
