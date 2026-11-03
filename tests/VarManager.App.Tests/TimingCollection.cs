namespace VarManager.App.Tests;

/// <summary>
/// Test classes with timing assertions run here, on their own, so other tests running in parallel
/// on a small CI runner don't make them look slow.
/// </summary>
[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class TimingCollection
{
    public const string Name = "Timing";
}
