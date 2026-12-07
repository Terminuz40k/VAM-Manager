using System.Globalization;
using VarManager.Textures.Color;
using VarManager.Textures.Imaging;

namespace VarManager.Textures.Cli;

/// <summary>
/// vmtex: the command-line harness for the Phase 2 texture algorithms (docs/phase2/SPEC.md).
/// Every algorithm becomes reachable here before any UI exists; T1-4 adds job files.
/// </summary>
public static class Program
{
    private const string Usage = """
        vmtex - Var Manager texture tools

        Usage:
          vmtex info <image>                 size, channels, bit depth and mean Lab of an image
          vmtex resave <image> <out.png> [--16]
                                             load and save again as PNG (8-bit, or 16-bit with --16);
                                             the output may not be in the input's folder
        """;

    public static int Main(string[] args)
    {
        try
        {
            return args.FirstOrDefault()?.ToLowerInvariant() switch
            {
                "info" when args.Length == 2 => Info(args[1]),
                "resave" when args.Length is 3 or 4 => Resave(args[1], args[2], args.Skip(3).Contains("--16")),
                _ => Fail(Usage),
            };
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException or InvalidOperationException or System.Runtime.InteropServices.COMException or FileFormatException)
        {
            return Fail("vmtex: " + ex.Message);
        }
    }

    private static int Info(string path)
    {
        var loaded = ImageIO.Load(path);
        var image = loaded.Image;
        Console.WriteLine($"{Path.GetFileName(path)}: {image.Width}x{image.Height}, {image.Channels} channel(s), {loaded.BitDepth}-bit{(loaded.HasAlpha ? ", alpha" : "")}");
        if (image.Channels >= 3)
        {
            var lab = ColorSpace.SrgbToLab(image);
            Console.WriteLine(string.Create(CultureInfo.InvariantCulture,
                $"mean Lab: L {lab[0].Average():0.00}, a {lab[1].Average():0.00}, b {lab[2].Average():0.00}"));
        }
        else
        {
            Console.WriteLine(string.Create(CultureInfo.InvariantCulture, $"mean value: {image[0].Average():0.0000}"));
        }
        return 0;
    }

    private static int Resave(string input, string output, bool sixteen)
    {
        var inputFolder = Path.GetDirectoryName(Path.GetFullPath(input));
        var outputFolder = Path.GetDirectoryName(Path.GetFullPath(output));
        if (string.Equals(inputFolder, outputFolder, StringComparison.OrdinalIgnoreCase))
            return Fail("vmtex: won't write into the input's folder (texture rule 1); choose another output folder.");
        var loaded = ImageIO.Load(input);
        ImageIO.SavePng(loaded.Image, output, sixteen ? 16 : 8);
        Console.WriteLine($"wrote {output}");
        return 0;
    }

    private static int Fail(string message)
    {
        Console.Error.WriteLine(message);
        return 1;
    }
}
