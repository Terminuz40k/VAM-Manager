using System.Text;

namespace VarManager.Textures.Converter;

/// <summary>A map and type where several images fit and the user chose to convert each of them (T11-10).</summary>
/// <param name="Files">The candidate files, in the order the assignment lists them.</param>
public sealed record VariantSlot(string Map, MapType Type, IReadOnlyList<string> Files);

/// <summary>One output set of a "convert all" run: its name suffix and the file it reads for each variant slot.</summary>
public sealed record ConvertVariant(string Suffix, IReadOnlyList<AssignedMap> Picks);

/// <summary>The variants of a run and how they were formed, or why they can't be.</summary>
/// <param name="Paired">True when several slots were paired by suffix; false for one slot or a combination of every file.</param>
public sealed record VariantPlan(IReadOnlyList<ConvertVariant> Variants, bool Paired, string? Problem)
{
    public static readonly VariantPlan None = new([], false, null);

    /// <summary>A line for the user: which sets the run writes.</summary>
    public string Describe(string name) => Variants.Count == 0
        ? ""
        : $"Convert all makes {Variants.Count} sets{(Paired ? ", the maps paired by name" : "")}: {string.Join(", ", Variants.Select(v => $"{name}_{v.Suffix}"))}.";
}

/// <summary>
/// "Convert all" (T11-10): when several images fit one map and type (two make-up variants of the face,
/// say), the conversion can run once per image, each output set named by a suffix taken from where
/// the file names differ. The convert job holds them in its <c>variants</c> parameter.
/// </summary>
public static class ConvertVariants
{
    /// <summary>The override file value that means "convert every candidate" (<c>--map face=*</c>).</summary>
    public const string All = "*";

    /// <summary>The most output sets one run makes; more is a problem for the user to narrow down.</summary>
    public const int MaxVariants = 8;

    /// <summary>The longest suffix taken from a file name.</summary>
    public const int MaxSuffixLength = 24;

    /// <summary>
    /// A suffix per file from where their names differ: the common start and end are dropped at a
    /// word boundary (<c>Face_MakeupA</c>, <c>Face_MakeupB</c> give <c>MakeupA</c>, <c>MakeupB</c>).
    /// When a name has nothing of its own, or two suffixes come out the same, the files are numbered
    /// 1, 2, ... in their order instead.
    /// </summary>
    public static IReadOnlyList<string> Suffixes(IReadOnlyList<string> files) => Suffixes(files, out _);

    /// <summary>The suffixes, with <paramref name="isNumbered"/> true when they are 1, 2, ... rather than taken from the names.</summary>
    public static IReadOnlyList<string> Suffixes(IReadOnlyList<string> files, out bool isNumbered)
    {
        var names = files.Select(f => Path.GetFileNameWithoutExtension(f) ?? "").ToList();
        var numbered = Enumerable.Range(1, names.Count).Select(i => i.ToString(System.Globalization.CultureInfo.InvariantCulture)).ToList();
        isNumbered = true;
        if (names.Count < 2)
            return numbered;

        var prefix = CommonPrefix(names);
        while (prefix > 0 && !names.All(n => Boundary(n, prefix)))
            prefix--;
        var rest = names.Select(n => n[prefix..]).ToList();
        var suffix = CommonPrefix(rest.Select(Reverse).ToList());
        while (suffix > 0 && !rest.All(n => Boundary(n, n.Length - suffix)))
            suffix--;
        var parts = rest.Select(n => Clean(n[..(n.Length - suffix)])).ToList();
        if (parts.Any(p => p.Length == 0) || parts.Distinct(StringComparer.OrdinalIgnoreCase).Count() < parts.Count)
            return numbered;
        isNumbered = false;
        return parts;
    }

    /// <summary>
    /// The output sets for the slots the user chose to convert all of. One slot: a set per file.
    /// Several slots whose files give the same suffixes: paired by suffix (the face and torso make-up
    /// <c>A</c> together). Otherwise every combination, its suffixes joined with <c>_</c>. More than
    /// <see cref="MaxVariants"/> sets is a problem, not a plan.
    /// </summary>
    public static VariantPlan Plan(IReadOnlyList<VariantSlot> slots)
    {
        if (slots.Count == 0)
            return VariantPlan.None;
        var named = slots.Select(s => (Slot: s, Suffixes: Suffixes(s.Files, out var numbered), Numbered: numbered)).ToList();

        // Paired only by suffixes taken from the names: numbered files (1, 2) say nothing about which go together.
        var first = named[0].Suffixes.Order(StringComparer.OrdinalIgnoreCase).ToList();
        var paired = named.Count > 1 && named.All(n => !n.Numbered)
            && named.All(n => n.Suffixes.Order(StringComparer.OrdinalIgnoreCase).SequenceEqual(first, StringComparer.OrdinalIgnoreCase));
        if (named.Count == 1 || paired)
        {
            var variants = named[0].Suffixes.Select(suffix => new ConvertVariant(suffix, named.Select(n =>
            {
                var k = n.Suffixes.ToList().FindIndex(s => string.Equals(s, suffix, StringComparison.OrdinalIgnoreCase));
                return Pick(n.Slot, n.Slot.Files[k]);
            }).ToList())).ToList();
            return Checked(variants, paired);
        }

        var total = named.Aggregate(1L, (product, n) => product * n.Slot.Files.Count);
        if (total > MaxVariants)
            return new VariantPlan([], false,
                $"Converting all of them makes {total} sets ({string.Join(" × ", named.Select(n => $"{n.Slot.Files.Count} {Lower(n.Slot.Type)} {n.Slot.Map}"))}); "
                + $"at most {MaxVariants}. Pick one file for some of the maps.");
        IEnumerable<(string Suffix, List<AssignedMap> Picks)> combos = [("", [])];
        foreach (var (slot, suffixes, _) in named)
        {
            combos = combos.SelectMany(c => slot.Files.Select((file, k) =>
                (c.Suffix.Length == 0 ? suffixes[k] : $"{c.Suffix}_{suffixes[k]}", new List<AssignedMap>([.. c.Picks, Pick(slot, file)])))).ToList();
        }
        return Checked(combos.Select(c => new ConvertVariant(Shorten(c.Suffix), c.Picks)).ToList(), false);
    }

    /// <summary>
    /// The convert job's <c>variants</c> parameter for <paramref name="inputs"/> (map, type, file each)
    /// once the variants' files are added: per input, the suffixes of the variants that read it joined
    /// with <c>+</c>, or empty for an input every variant reads. Adds each variant file to
    /// <paramref name="inputs"/> once. Null when there are no variants.
    /// </summary>
    public static string? AddTo(List<(string Map, MapType Type, string File)> inputs, VariantPlan plan)
    {
        if (plan.Variants.Count == 0)
            return null;
        var labels = inputs.Select(_ => new List<string>()).ToList();
        foreach (var variant in plan.Variants)
        {
            foreach (var pick in variant.Picks)
            {
                var k = inputs.FindIndex(i => string.Equals(i.Map, pick.Map, StringComparison.OrdinalIgnoreCase) && i.Type == pick.Type
                    && string.Equals(i.File, pick.File, StringComparison.OrdinalIgnoreCase));
                if (k < 0)
                {
                    inputs.Add((pick.Map, pick.Type, pick.File));
                    labels.Add([]);
                    k = inputs.Count - 1;
                }
                labels[k].Add(variant.Suffix);
            }
        }
        return string.Join(",", labels.Select(l => string.Join("+", l)));
    }

    /// <summary>True when <paramref name="suffix"/> can name a variant: letters, digits, '-' and '_' only.</summary>
    public static bool IsValidSuffix(string suffix) =>
        suffix.Length is > 0 and <= 64 && suffix.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_');

    private static VariantPlan Checked(List<ConvertVariant> variants, bool paired)
    {
        if (variants.Count > MaxVariants)
            return new VariantPlan([], false, $"Converting all of them makes {variants.Count} sets; at most {MaxVariants}. Pick one file for some of the maps.");
        // Shortened combinations can meet: number them instead, never two sets with one name.
        if (variants.Select(v => v.Suffix).Distinct(StringComparer.OrdinalIgnoreCase).Count() < variants.Count)
            variants = variants.Select((v, k) => v with { Suffix = (k + 1).ToString(System.Globalization.CultureInfo.InvariantCulture) }).ToList();
        return new VariantPlan(variants, paired, null);
    }

    private static AssignedMap Pick(VariantSlot slot, string file) =>
        new(slot.Map, slot.Type, file, AssignmentSource.Override, "convert all");

    private static int CommonPrefix(IReadOnlyList<string> names)
    {
        var length = names.Min(n => n.Length);
        for (var i = 0; i < length; i++)
        {
            var c = char.ToLowerInvariant(names[0][i]);
            if (names.Any(n => char.ToLowerInvariant(n[i]) != c))
                return i;
        }
        return length;
    }

    /// <summary>True when position <paramref name="at"/> of <paramref name="name"/> lies between words (or at an end).</summary>
    private static bool Boundary(string name, int at) =>
        at <= 0 || at >= name.Length || !char.IsLetterOrDigit(name[at - 1]) || !char.IsLetterOrDigit(name[at]);

    private static string Reverse(string text)
    {
        var chars = text.ToCharArray();
        Array.Reverse(chars);
        return new string(chars);
    }

    /// <summary>Letters, digits, '-' and '_' only; anything else becomes '-'; trimmed and shortened.</summary>
    private static string Clean(string text)
    {
        var clean = new StringBuilder();
        foreach (var c in text)
        {
            var keep = char.IsAsciiLetterOrDigit(c) ? c : '-';
            if (keep == '-' && (clean.Length == 0 || clean[^1] == '-'))
                continue;
            clean.Append(keep);
        }
        return Shorten(clean.ToString().Trim('-'));
    }

    private static string Shorten(string text) => text.Length <= MaxSuffixLength ? text : text[..MaxSuffixLength].TrimEnd('-', '_');

    private static string Lower(MapType type) => type.ToString().ToLowerInvariant();
}
