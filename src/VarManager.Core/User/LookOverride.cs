namespace VarManager.Core.User;

/// <summary>
/// A manual "look" / "not a look" choice, which wins over the heuristic on every rescan. Stored in
/// user.json as "look" / "notLook". It lives outside Shared because VaM's plugin compiler crashes on
/// enums; the shared heuristic takes the choice as a bool? (<see cref="LookOverrides.AsChoice"/>).
/// </summary>
public enum LookOverride
{
    None,
    Look,
    NotLook,
}

public static class LookOverrides
{
    /// <summary>The choice as <see cref="Shared.LookHeuristic.Resolve"/> takes it: true, false, or null for none.</summary>
    public static bool? AsChoice(this LookOverride manual) => manual switch
    {
        LookOverride.Look => true,
        LookOverride.NotLook => false,
        _ => null,
    };
}
