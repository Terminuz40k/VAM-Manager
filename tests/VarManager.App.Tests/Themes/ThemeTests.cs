using System.Text.RegularExpressions;

namespace VarManager.App.Tests.Themes;

/// <summary>
/// U2-1: every colour lives in one theme file, src/VarManager.App/Themes/Theme.xaml. These tests read the
/// app's source files and fail when a screen, dialog, code-behind or view model writes a colour itself.
/// </summary>
public class ThemeTests
{
    private const string ThemeFile = "Themes/Theme.xaml";

    /// <summary>
    /// App .cs files allowed to make colours, each with the reason and how many colour expressions it has.
    /// A new colour in one of them still fails the test until the count here is raised with a reason.
    /// </summary>
    private static readonly Dictionary<string, (int Count, string Reason)> CodeExceptions = new(StringComparer.OrdinalIgnoreCase)
    {
        ["TextureStudio/CleanupCandidates.cs"] = (6,
            "Outline colours of the spots drawn on the texture (and their legend dots): chosen to show on any skin, not UI chrome."),
        ["TextureStudio/CleanupMasks.cs"] = (5,
            "The painted mask layers' colours, drawn over the texture's pixels: image overlay, not UI chrome."),
        ["TextureStudio/PreviewView.cs"] = (14,
            "The split line, light handle, guides and labels drawn on top of the texture: white and black halos keep them visible on any skin."),
        ["TextureStudio/TileView.cs"] = (5,
            "The halo and selection ring drawn around spots on the texture: image overlay, not UI chrome."),
    };

    // #RGB, #ARGB, #RRGGBB or #AARRGGBB, not a character reference such as &#xE70D; or &#123;.
    private static readonly Regex HexColour = new(@"(?<![&\w])#(?:[0-9A-Fa-f]{8}|[0-9A-Fa-f]{6}|[0-9A-Fa-f]{3,4})(?![0-9A-Za-z])");

    // A named colour written straight into a brush property, such as Foreground="White".
    private static readonly Regex NamedColour = new(
        @"\b(?:Foreground|Background|BorderBrush|Fill|Stroke|Color|CaretBrush|SelectionBrush|OpacityMask)=""(?!\{)(?!Transparent"")[A-Za-z]+""");

    // Colours made in code.
    private static readonly Regex CodeColour = new(
        @"Color\.From(?:Rgb|Argb|ScRgb)\s*\(|new\s+SolidColorBrush\s*\(|(?<![\w.])Colors\.[A-Z]|(?<![\w.])Brushes\.(?!Transparent\b)[A-Z]|ColorConverter\.ConvertFromString");

    private static readonly Regex XmlComment = new(@"<!--.*?-->", RegexOptions.Singleline);

    private static string AppFolder()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            if (File.Exists(Path.Combine(dir.FullName, "VarManager.slnx")))
                return Path.Combine(dir.FullName, "src", "VarManager.App");
        }
        throw new InvalidOperationException("repo root not found");
    }

    private static IEnumerable<(string Relative, string Text)> Files(string pattern)
    {
        var root = AppFolder();
        foreach (var path in Directory.EnumerateFiles(root, pattern, SearchOption.AllDirectories))
        {
            var relative = Path.GetRelativePath(root, path).Replace('\\', '/');
            if (relative.StartsWith("bin/", StringComparison.Ordinal) || relative.StartsWith("obj/", StringComparison.Ordinal))
                continue;
            yield return (relative, File.ReadAllText(path));
        }
    }

    private static int Line(string text, int index) => text.AsSpan(0, index).Count('\n') + 1;

    [Fact]
    public void No_XAML_file_but_the_theme_writes_a_hex_colour()
    {
        var found = Files("*.xaml")
            .Where(f => f.Relative != ThemeFile)
            .SelectMany(f => HexColour.Matches(XmlComment.Replace(f.Text, m => new string('\n', m.Value.Count(c => c == '\n'))))
                .Select(m => $"{f.Relative}:{Line(f.Text, m.Index)} {m.Value}"))
            .ToList();

        Assert.True(found.Count == 0, "Hex colours outside " + ThemeFile + ":\n" + string.Join("\n", found));
    }

    [Fact]
    public void No_XAML_file_but_the_theme_writes_a_named_colour()
    {
        var found = Files("*.xaml")
            .Where(f => f.Relative != ThemeFile)
            .SelectMany(f => NamedColour.Matches(f.Text).Select(m => $"{f.Relative}:{Line(f.Text, m.Index)} {m.Value}"))
            .ToList();

        Assert.True(found.Count == 0, "Named colours outside " + ThemeFile + ":\n" + string.Join("\n", found));
    }

    [Fact]
    public void App_code_makes_no_colours_outside_the_listed_image_overlays()
    {
        var problems = new List<string>();
        foreach (var (relative, text) in Files("*.cs"))
        {
            var matches = CodeColour.Matches(text);
            CodeExceptions.TryGetValue(relative, out var allowed);
            if (matches.Count > allowed.Count)
            {
                problems.Add($"{relative}: {matches.Count} colour expressions, {allowed.Count} allowed: "
                    + string.Join(", ", matches.Select(m => $"line {Line(text, m.Index)} {m.Value}")));
            }
        }

        Assert.True(problems.Count == 0, "Colours made in code; use a key from " + ThemeFile + ":\n" + string.Join("\n", problems));
    }

    [Fact]
    public void Every_listed_exception_still_exists_and_has_a_reason()
    {
        var root = AppFolder();
        foreach (var (relative, (count, reason)) in CodeExceptions)
        {
            Assert.True(File.Exists(Path.Combine(root, relative)), relative + " is listed but gone; remove it from the list.");
            Assert.True(count > 0 && reason.Length > 20, relative + " needs a count and a written reason.");
            var actual = CodeColour.Matches(File.ReadAllText(Path.Combine(root, relative))).Count;
            Assert.True(actual == count, $"{relative} has {actual} colour expressions, the list says {count}; update the count (and the reason).");
        }
    }

    [Fact]
    public void Every_brush_and_colour_key_the_screens_use_is_defined_in_the_theme()
    {
        var theme = File.ReadAllText(Path.Combine(AppFolder(), ThemeFile));
        var defined = Regex.Matches(theme, @"x:Key=""([^""]+)""").Select(m => m.Groups[1].Value).ToHashSet(StringComparer.Ordinal);
        var used = Files("*.xaml")
            .Where(f => f.Relative != ThemeFile)
            .SelectMany(f => Regex.Matches(f.Text, @"\{(?:Dynamic|Static)Resource\s+(\w+(?:Brush|Color|Fill|Foreground|Background|Stroke))\}")
                .Select(m => (f.Relative, Key: m.Groups[1].Value)))
            .ToList();

        Assert.NotEmpty(used);
        var missing = used.Where(u => !defined.Contains(u.Key)).Select(u => $"{u.Relative}: {u.Key}").Distinct().ToList();
        Assert.True(missing.Count == 0, "Colour keys not defined in " + ThemeFile + ":\n" + string.Join("\n", missing));
    }

    [Fact]
    public void The_accent_is_written_once_so_changing_it_changes_every_accent_brush()
    {
        var theme = File.ReadAllText(Path.Combine(AppFolder(), ThemeFile));
        var accent = Regex.Match(theme, @"<Color x:Key=""AccentColor"">(#[0-9A-Fa-f]{6,8})</Color>");

        Assert.True(accent.Success, "AccentColor is missing from the theme.");
        Assert.Single(Regex.Matches(theme, Regex.Escape(accent.Groups[1].Value), RegexOptions.IgnoreCase));
        foreach (var key in new[] { "AccentFillColorDefaultBrush", "AccentButtonBackground", "AccentTextFillColorPrimaryBrush", "HyperlinkForeground", "CheckBoxCheckBackgroundFillChecked" })
            Assert.Matches(@"x:Key=""" + key + @""" Color=""\{StaticResource AccentColor\}""", theme);
    }

    [Fact]
    public void The_app_is_dark_whatever_the_Windows_setting()
    {
        var app = File.ReadAllText(Path.Combine(AppFolder(), "App.xaml"));

        Assert.Contains(@"ThemeMode=""Dark""", app);
        Assert.Contains(@"Source=""Themes/Shell.xaml""", app);
        Assert.Contains(@"Source=""Theme.xaml""", File.ReadAllText(Path.Combine(AppFolder(), "Themes", "Shell.xaml")));
    }

    [Fact]
    public void Every_window_takes_its_background_text_colour_and_font_from_the_theme()
    {
        var windows = Files("*.xaml").Where(f => Regex.IsMatch(f.Text, @"^\s*(?:<\?xml[^>]*>\s*)?<Window\b", RegexOptions.Multiline)).ToList();

        Assert.NotEmpty(windows);
        foreach (var (relative, text) in windows)
        {
            Assert.True(text.Contains(@"Background=""{DynamicResource WindowBackgroundBrush}""", StringComparison.Ordinal), relative + " has no theme background");
            Assert.True(text.Contains(@"Foreground=""{DynamicResource TextBrush}""", StringComparison.Ordinal), relative + " has no theme text colour");
            Assert.True(text.Contains(@"FontFamily=""{DynamicResource TextFont}""", StringComparison.Ordinal), relative + " has no theme font");
        }
    }
}
