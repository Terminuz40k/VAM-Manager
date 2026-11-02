namespace VarManager.Core.Tests;

/// <summary>
/// Tests that measure time against a target run in this collection, which xUnit never runs in
/// parallel with other tests. On a small CI runner, heavy tests running side by side otherwise
/// compete for the same cores and disk and make the timings meaningless.
/// </summary>
[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class PerformanceCollection
{
    public const string Name = "Performance (runs alone)";
}
