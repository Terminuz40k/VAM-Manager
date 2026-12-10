using VarManager.Core.Health;
using VarManager.Core.Index;
using VarManager.Core.Shared;

namespace VarManager.App.Sections;

/// <summary>The detail pane's health line: what it says and its colour (<see cref="DetailHealth"/> kinds).</summary>
public sealed record HealthLine(string Text, string Kind);

/// <summary>
/// U2-4: the health line under the detail pane's title. It finds nothing itself: it words what the pane
/// already has, the dependency links (as the Dependencies tab lists them) and the health check's
/// per-package problems on the row (U2-2's review reasons, D18-5), the way the health check sees them:
/// only an installed package's missing dependencies are a problem (VaM marks it red), and a missing
/// dependency marked Ignore on the Health check screen doesn't count. For a package that isn't installed
/// (archived, kept, in the inbox) the line says neutrally what isn't installed.
/// </summary>
public static class DetailHealth
{
    /// <summary>Green: nothing to look at.</summary>
    public const string Healthy = "healthy";

    /// <summary>Amber: something needs a look; the text says what.</summary>
    public const string Review = "review";

    /// <summary>Muted: worth knowing, not a problem (a stored package's dependencies that aren't installed).</summary>
    public const string Neutral = "neutral";

    public const string AllResolved = "All dependencies resolved";

    /// <summary>"1 dependency missing", "3 dependencies missing"; null when none is.</summary>
    public static string? Missing(int count) => Count(count, "dependency missing", "dependencies missing");

    /// <param name="unreadable">Why the file couldn't be read; null when it could.</param>
    /// <param name="installed">The package is in AddonPackages, where VaM reports missing dependencies.</param>
    /// <param name="missing">
    /// Dependencies nothing installed satisfies, at any depth, each with where a copy is (null when nowhere):
    /// the Dependencies tab's entries that aren't installed.
    /// </param>
    /// <param name="ignored">The health check's ignored problem keys ("missing-dependency|Creator.Package.1").</param>
    /// <param name="reviewReasons">The row's health check problems (U2-2); missing and unreadable are worded from the pane.</param>
    /// <param name="securityText">The security verdict's label, for a flagged package.</param>
    public static HealthLine For(
        string? unreadable,
        bool installed,
        IEnumerable<(string Reference, PackageLocation? Copy)> missing,
        IReadOnlySet<string>? ignored = null,
        IEnumerable<string>? reviewReasons = null,
        string? securityText = null)
    {
        var problems = new List<string>();
        var notes = new List<string>();
        var ignoredCount = 0;
        if (unreadable is not null)
            problems.Add("Unreadable: " + unreadable);
        else if (installed)
        {
            var active = 0;
            foreach (var (reference, _) in missing)
            {
                if (IsIgnored(reference, ignored))
                    ignoredCount++;
                else
                    active++;
            }
            if (Missing(active) is { } text)
                problems.Add(text);
        }
        else
        {
            // Not installed: nothing is red in VaM. A dependency in the inbox comes in with an import.
            var list = missing.ToList();
            if (Count(list.Count(m => m.Copy != PackageLocation.Inbox), "dependency not installed", "dependencies not installed") is { } away)
                notes.Add(away);
            if (Count(list.Count(m => m.Copy == PackageLocation.Inbox), "dependency is in the inbox, to import with it", "dependencies are in the inbox, to import with it") is { } inbox)
                notes.Add(inbox);
        }
        foreach (var reason in reviewReasons ?? [])
        {
            if (reason is HealthProblemTypes.MissingDependency or HealthProblemTypes.Unreadable)
                continue;
            problems.Add(reason switch
            {
                HealthProblemTypes.Duplicate => "Installed more than once",
                HealthProblemTypes.Security => string.IsNullOrEmpty(securityText) ? "Security warning" : "Security: " + securityText,
                _ => HealthProblemTypes.Title(reason),
            });
        }
        if (problems.Count > 0)
            return new HealthLine(string.Join(" · ", problems.Concat(notes)), Review);
        if (notes.Count > 0)
            return new HealthLine(string.Join(" · ", notes), Neutral);
        return ignoredCount > 0
            ? new HealthLine(ignoredCount == 1 ? "1 missing dependency, marked Ignore" : $"{ignoredCount:N0} missing dependencies, marked Ignore", Healthy)
            : new HealthLine(AllResolved, Healthy);
    }

    /// <summary>Ignored on the Health check screen: its key is the reference as the check writes it (the parsed form).</summary>
    private static bool IsIgnored(string reference, IReadOnlySet<string>? ignored)
    {
        if (ignored is null || ignored.Count == 0)
            return false;
        var canonical = PackageReference.TryParse(reference, out var parsed, out _) ? parsed.ToString() : reference.Trim();
        return ignored.Contains(HealthCheck.KeyOf(HealthProblemTypes.MissingDependency, canonical))
            || ignored.Contains(HealthCheck.KeyOf(HealthProblemTypes.MissingDependency, reference));
    }

    private static string? Count(int n, string one, string many) => n switch
    {
        <= 0 => null,
        1 => "1 " + one,
        _ => $"{n:N0} {many}",
    };
}
