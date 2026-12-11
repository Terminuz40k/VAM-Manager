using System.IO;
using System.Text;
using System.Text.RegularExpressions;

namespace VarManager.App.TextureStudio;

/// <summary>A run of a guide's text; bold ones are the exact labels of the tab's controls.</summary>
public sealed record GuideSpan(string Text, bool IsBold);

/// <summary>One block of a guide: a heading, a paragraph, a numbered step or a bullet.</summary>
public abstract class GuideBlock
{
    protected GuideBlock(IReadOnlyList<GuideSpan> spans) => Spans = spans;

    public IReadOnlyList<GuideSpan> Spans { get; }

    /// <summary>The block's text without the bold marks.</summary>
    public string Text => string.Concat(Spans.Select(s => s.Text));
}

public sealed class GuideHeading(IReadOnlyList<GuideSpan> spans) : GuideBlock(spans);

public sealed class GuideParagraph(IReadOnlyList<GuideSpan> spans) : GuideBlock(spans);

public sealed class GuideBullet(IReadOnlyList<GuideSpan> spans) : GuideBlock(spans);

public sealed class GuideStep(int number, IReadOnlyList<GuideSpan> spans) : GuideBlock(spans)
{
    public int Number { get; } = number;

    public string NumberText => Number + ".";
}

/// <summary>
/// T9-8: a short guide for one Texture Studio tab, shown in the detail pane. Each guide is a plain text
/// file embedded in the app (<c>TextureStudio/Guides/&lt;tab key&gt;.md</c>), in a small part of Markdown:
/// <c># title</c>, <c>## heading</c>, <c>1. step</c>, <c>- bullet</c>, paragraphs, and <c>**bold**</c> for
/// the tab's control labels. Anything else is shown as plain text.
/// </summary>
public sealed partial class StudioGuide
{
    /// <summary>The headings every guide has, in this order (the guide test checks them).</summary>
    public static readonly IReadOnlyList<string> RequiredHeadings =
        ["What it is for", "What you need", "Steps", "A good result", "Where the result goes"];

    private const string ResourcePrefix = "VarManager.App.TextureStudio.Guides.";

    private StudioGuide(string key, string title, IReadOnlyList<GuideBlock> blocks)
    {
        Key = key;
        Title = title;
        Blocks = blocks;
    }

    /// <summary>The tab's key (<see cref="StudioTabViewModel.Key"/>).</summary>
    public string Key { get; }

    /// <summary>The guide's title, the tab's name.</summary>
    public string Title { get; }

    public IReadOnlyList<GuideBlock> Blocks { get; }

    /// <summary>"How to use Body swap": the header of the guide's expander.</summary>
    public string Header => "How to use " + Title;

    /// <summary>Every bold label in the guide, in order.</summary>
    public IEnumerable<string> BoldLabels => Blocks.SelectMany(b => b.Spans).Where(s => s.IsBold).Select(s => s.Text);

    /// <summary>The guide for a tab, from the app's embedded guides; a one-line guide when there is none.</summary>
    public static StudioGuide For(string key, string title)
    {
        using var stream = typeof(StudioGuide).Assembly.GetManifestResourceStream(ResourcePrefix + key + ".md");
        if (stream is null)
            return new StudioGuide(key, title, [new GuideParagraph([new GuideSpan("There is no guide for this tool yet.", false)])]);
        using var reader = new StreamReader(stream, Encoding.UTF8);
        return Parse(key, reader.ReadToEnd(), title);
    }

    /// <summary>Reads a guide's text. <paramref name="fallbackTitle"/> is used when it has no <c># title</c>.</summary>
    public static StudioGuide Parse(string key, string text, string fallbackTitle)
    {
        var title = fallbackTitle;
        var blocks = new List<GuideBlock>();
        var paragraph = new List<string>();

        void EndParagraph()
        {
            if (paragraph.Count > 0)
                blocks.Add(new GuideParagraph(Spans(string.Join(" ", paragraph))));
            paragraph.Clear();
        }

        foreach (var raw in text.Replace("\r\n", "\n").Split('\n'))
        {
            var line = raw.Trim();
            if (line.Length == 0)
            {
                EndParagraph();
                continue;
            }
            if (line.StartsWith("# ", StringComparison.Ordinal))
            {
                EndParagraph();
                title = line[2..].Trim();
                continue;
            }
            if (line.StartsWith("## ", StringComparison.Ordinal))
            {
                EndParagraph();
                blocks.Add(new GuideHeading(Spans(line[3..].Trim())));
                continue;
            }
            if (line.StartsWith("- ", StringComparison.Ordinal))
            {
                EndParagraph();
                blocks.Add(new GuideBullet(Spans(line[2..].Trim())));
                continue;
            }
            var step = StepLine().Match(line);
            if (step.Success)
            {
                EndParagraph();
                blocks.Add(new GuideStep(int.Parse(step.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture), Spans(step.Groups[2].Value)));
                continue;
            }
            paragraph.Add(line);
        }
        EndParagraph();
        return new StudioGuide(key, title, blocks);
    }

    /// <summary>Splits text on <c>**</c>: every second part is bold. An unclosed mark is shown as it is.</summary>
    internal static IReadOnlyList<GuideSpan> Spans(string text)
    {
        var parts = text.Split("**");
        if (parts.Length % 2 == 0)
            return [new GuideSpan(text, false)];
        var spans = new List<GuideSpan>();
        for (var i = 0; i < parts.Length; i++)
        {
            if (parts[i].Length > 0)
                spans.Add(new GuideSpan(parts[i], i % 2 == 1));
        }
        return spans;
    }

    [GeneratedRegex(@"^(\d+)\.\s+(.*)$", RegexOptions.CultureInvariant)]
    private static partial Regex StepLine();
}
