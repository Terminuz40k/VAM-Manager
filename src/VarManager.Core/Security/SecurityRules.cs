using System.Text.Json;
using System.Text.RegularExpressions;
using VarManager.Core.Data;

namespace VarManager.Core.Security;

/// <summary>One rule from SecurityRules.json, ready to use.</summary>
public sealed class SecurityRule
{
    public const string PatternKind = "pattern";
    public const string FileKind = "file";
    public const string LineLengthKind = "lineLength";
    public const string UnreadableKind = "unreadable";
    public const string TooLargeKind = "tooLarge";
    public const string TooComplexKind = "tooComplex";

    public required string Id { get; init; }

    public required SecurityVerdict Level { get; init; }

    public required string Kind { get; init; }

    public required string Reason { get; init; }

    /// <summary>Lower-case extensions with the dot (".cs").</summary>
    public IReadOnlyList<string> AppliesTo { get; init; } = [];

    /// <summary>For .cs files: true sees code only (comments and strings removed), false sees strings too.</summary>
    public bool CodeOnly { get; init; }

    /// <summary>
    /// U1-6: a code rule that doesn't see lines which only import a namespace ("using Microsoft.Win32;"),
    /// for rules whose other patterns catch every real use of that namespace.
    /// </summary>
    public bool IgnoreImports { get; init; }

    public Regex? Pattern { get; init; }

    public int MinLength { get; init; }

    public long MaxBytes { get; init; }

    public int MaxMilliseconds { get; init; }

    public bool Applies(string extension) => AppliesTo.Contains(extension, StringComparer.OrdinalIgnoreCase);
}

/// <summary>
/// The security scan's rules (U1-4), from the data file SecurityRules.json built into the app.
/// Each rule has a plain-words reason; the scan never flags anything without one.
/// </summary>
public sealed class SecurityRules
{
    public const string ResourceName = "VarManager.Core.Security.SecurityRules.json";

    /// <summary>How long one pattern may take on one line before the line counts as unreadable.</summary>
    public static readonly TimeSpan MatchTimeout = TimeSpan.FromSeconds(1);

    private static readonly Lazy<SecurityRules> Default = new(() =>
    {
        using var stream = typeof(SecurityRules).Assembly.GetManifestResourceStream(ResourceName)
            ?? throw new InvalidOperationException($"{ResourceName} is missing from the build.");
        using var reader = new StreamReader(stream);
        return Parse(reader.ReadToEnd());
    });

    private SecurityRules(int version, IReadOnlyList<string> codeExtensions, IReadOnlyList<SecurityRule> rules)
    {
        Version = version;
        CodeExtensions = codeExtensions;
        Rules = rules;
        PatternRules = rules.Where(r => r.Kind is SecurityRule.PatternKind or SecurityRule.LineLengthKind).ToList();
        Unreadable = rules.FirstOrDefault(r => r.Kind == SecurityRule.UnreadableKind)
            ?? throw new InvalidDataException("The security rules need an \"unreadable\" rule.");
        TooLarge = rules.FirstOrDefault(r => r.Kind == SecurityRule.TooLargeKind)
            ?? throw new InvalidDataException("The security rules need a \"tooLarge\" rule.");
        TooComplex = rules.FirstOrDefault(r => r.Kind == SecurityRule.TooComplexKind)
            ?? throw new InvalidDataException("The security rules need a \"tooComplex\" rule.");
    }

    /// <summary>The rules built into the app.</summary>
    public static SecurityRules Current => Default.Value;

    /// <summary>Raised in the data file whenever a rule changes; older results are checked again.</summary>
    public int Version { get; }

    /// <summary>Extensions (lower case, with the dot) that make a package count as having plugin code.</summary>
    public IReadOnlyList<string> CodeExtensions { get; }

    public IReadOnlyList<SecurityRule> Rules { get; }

    /// <summary>Rules tested line by line.</summary>
    public IReadOnlyList<SecurityRule> PatternRules { get; }

    public SecurityRule Unreadable { get; }

    public SecurityRule TooLarge { get; }

    /// <summary>Flags a code file that takes longer than its budget to check (or one pattern runs into its timeout).</summary>
    public SecurityRule TooComplex { get; }

    /// <summary>How long all the rules together may take on one file.</summary>
    public TimeSpan TimeBudget => TimeSpan.FromMilliseconds(TooComplex.MaxMilliseconds);

    public bool IsCode(string entryPath) => CodeExtensions.Contains(Path.GetExtension(entryPath), StringComparer.OrdinalIgnoreCase);

    /// <summary>Reads the rules file; throws <see cref="InvalidDataException"/> on a rule that can't be used.</summary>
    public static SecurityRules Parse(string json)
    {
        var file = JsonSerializer.Deserialize<RulesFile>(json, JsonDefaults.DataFile)
            ?? throw new InvalidDataException("The security rules file is empty.");
        var rules = new List<SecurityRule>();
        var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var r in file.Rules)
        {
            if (string.IsNullOrWhiteSpace(r.Id) || !ids.Add(r.Id))
                throw new InvalidDataException($"A security rule has no id, or a repeated one: \"{r.Id}\".");
            if (string.IsNullOrWhiteSpace(r.Reason))
                throw new InvalidDataException($"Security rule {r.Id} has no reason.");
            var level = r.Level switch
            {
                "suspicious" => SecurityVerdict.Suspicious,
                "possibleMalware" => SecurityVerdict.PossibleMalware,
                _ => throw new InvalidDataException($"Security rule {r.Id} has an unknown level \"{r.Level}\"."),
            };
            Regex? pattern = null;
            switch (r.Kind)
            {
                case SecurityRule.PatternKind:
                    if (string.IsNullOrEmpty(r.Pattern))
                        throw new InvalidDataException($"Security rule {r.Id} has no pattern.");
                    // Run over the whole file (U1-4 review): ^ and $ mean the start and end of a line.
                    pattern = new Regex(r.Pattern, RegexOptions.Compiled | RegexOptions.CultureInvariant | RegexOptions.Multiline, MatchTimeout);
                    break;
                case SecurityRule.LineLengthKind when r.MinLength <= 0:
                    throw new InvalidDataException($"Security rule {r.Id} needs minLength.");
                case SecurityRule.TooLargeKind when r.MaxBytes <= 0:
                    throw new InvalidDataException($"Security rule {r.Id} needs maxBytes.");
                case SecurityRule.TooComplexKind when r.MaxMilliseconds <= 0:
                    throw new InvalidDataException($"Security rule {r.Id} needs maxMilliseconds.");
                case SecurityRule.LineLengthKind or SecurityRule.TooLargeKind or SecurityRule.TooComplexKind or SecurityRule.FileKind or SecurityRule.UnreadableKind:
                    break;
                default:
                    throw new InvalidDataException($"Security rule {r.Id} has an unknown kind \"{r.Kind}\".");
            }
            rules.Add(new SecurityRule
            {
                Id = r.Id,
                Level = level,
                Kind = r.Kind,
                Reason = r.Reason.Trim(),
                AppliesTo = r.AppliesTo.Select(e => e.ToLowerInvariant()).ToList(),
                CodeOnly = string.Equals(r.Scope, "code", StringComparison.OrdinalIgnoreCase),
                IgnoreImports = r.IgnoreImports,
                Pattern = pattern,
                MinLength = r.MinLength,
                MaxBytes = r.MaxBytes,
                MaxMilliseconds = r.MaxMilliseconds,
            });
        }
        if (file.Version <= 0)
            throw new InvalidDataException("The security rules need a version.");
        return new SecurityRules(file.Version, file.CodeExtensions.Select(e => e.ToLowerInvariant()).ToList(), rules);
    }

    private sealed class RulesFile
    {
        public int SchemaVersion { get; set; }

        public int Version { get; set; }

        public List<string> CodeExtensions { get; set; } = [];

        public List<RuleEntry> Rules { get; set; } = [];
    }

    private sealed class RuleEntry
    {
        public string Id { get; set; } = "";

        public string Level { get; set; } = "";

        public string Kind { get; set; } = "";

        public List<string> AppliesTo { get; set; } = [];

        public string? Scope { get; set; }

        public bool IgnoreImports { get; set; }

        public string? Pattern { get; set; }

        public int MinLength { get; set; }

        public long MaxBytes { get; set; }

        public int MaxMilliseconds { get; set; }

        public string Reason { get; set; } = "";
    }
}
