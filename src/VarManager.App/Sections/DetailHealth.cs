using VarManager.Core.Health;

namespace VarManager.App.Sections;

/// <summary>
/// U2-4: the health line under the detail pane's title. It finds nothing itself: it words what the pane
/// already has, the dependency links (installed, elsewhere or missing, as the Dependencies tab lists
/// them) and the health check's per-package problems on the row (U2-2's review reasons, D18-5).
/// </summary>
public static class DetailHealth
{
    /// <summary>Green: nothing to look at.</summary>
    public const string Healthy = "healthy";

    /// <summary>Amber: something needs a look; the text says what.</summary>
    public const string Review = "review";

    public const string AllResolved = "All dependencies resolved";

    /// <summary>"1 dependency missing", "3 dependencies missing"; null when none is.</summary>
    public static string? Missing(int count) => count switch
    {
        <= 0 => null,
        1 => "1 dependency missing",
        _ => $"{count:N0} dependencies missing",
    };

    /// <summary>
    /// The line's text: "All dependencies resolved", or the problems joined with " · ". Missing
    /// dependencies and unreadable come from the pane; the row's review reasons add the rest
    /// (installed twice, flagged plugin code) in the words a single package needs.
    /// </summary>
    public static string Text(string? unreadable, int missing, IEnumerable<string>? reviewReasons, string? securityText = null)
    {
        var problems = Problems(unreadable, missing, reviewReasons, securityText);
        return problems.Count == 0 ? AllResolved : string.Join(" · ", problems);
    }

    /// <summary><see cref="Healthy"/> or <see cref="Review"/>, for the line's colour and icon.</summary>
    public static string Kind(string? unreadable, int missing, IEnumerable<string>? reviewReasons) =>
        Problems(unreadable, missing, reviewReasons, null).Count == 0 ? Healthy : Review;

    private static List<string> Problems(string? unreadable, int missing, IEnumerable<string>? reviewReasons, string? securityText)
    {
        var problems = new List<string>();
        if (unreadable is not null)
            problems.Add("Unreadable: " + unreadable);
        else if (Missing(missing) is { } text)
            problems.Add(text);
        foreach (var reason in reviewReasons ?? [])
        {
            // Missing and unreadable are worded above, from what the pane shows.
            if (reason is HealthProblemTypes.MissingDependency or HealthProblemTypes.Unreadable)
                continue;
            problems.Add(reason switch
            {
                HealthProblemTypes.Duplicate => "Installed more than once",
                HealthProblemTypes.Security => string.IsNullOrEmpty(securityText) ? "Security warning" : "Security: " + securityText,
                _ => HealthProblemTypes.Title(reason),
            });
        }
        return problems;
    }
}
