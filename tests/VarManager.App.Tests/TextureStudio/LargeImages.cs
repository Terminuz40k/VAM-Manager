using System.Runtime;

namespace VarManager.App.Tests.TextureStudio;

/// <summary>
/// Test classes that build images of 2048 px or more (CLAUDE.md, "Test runs and memory"), as in the
/// Textures tests: they run one at a time, after the parallel ones, and give memory back afterwards.
/// </summary>
[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class LargeImages
{
    public const string Name = "Large images";
}

/// <summary>Gives the memory a large images class used back to Windows when the class finishes.</summary>
public sealed class ReleaseAfterClass<TClass> : IDisposable
{
    public void Dispose()
    {
        GCSettings.LargeObjectHeapCompactionMode = GCLargeObjectHeapCompactionMode.CompactOnce;
        GC.Collect(GC.MaxGeneration, GCCollectionMode.Aggressive, blocking: true, compacting: true);
        GC.WaitForPendingFinalizers();
    }
}
