using System.Reflection;
using System.Runtime;

namespace VarManager.Textures.Tests;

/// <summary>
/// The test collection for classes that load the real samples or build large (2048 and up)
/// images. Its classes run one at a time, after the parallel ones, so only one large working set
/// is alive at a time (R1-21). Small procedural classes stay parallel.
/// <para>
/// Such a class is marked <c>[Collection(LargeImages.Name)]</c> and implements
/// <c>IClassFixture&lt;ReleaseAfterClass&lt;TheClass&gt;&gt;</c>, which drops its static caches
/// (<see cref="ClassCache{T}"/>, <see cref="CacheDictionary{TKey, TValue}"/>) and gives the
/// memory back to Windows when the class finishes.
/// </para>
/// </summary>
[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class LargeImages
{
    public const string Name = "Large images";

    /// <summary>A full blocking collection that compacts the large object heap and decommits freed memory.</summary>
    public static void Collect()
    {
        GCSettings.LargeObjectHeapCompactionMode = GCLargeObjectHeapCompactionMode.CompactOnce;
        GC.Collect(GC.MaxGeneration, GCCollectionMode.Aggressive, blocking: true, compacting: true);
        GC.WaitForPendingFinalizers();
    }
}

/// <summary>A static cache that <see cref="ReleaseAfterClass{TClass}"/> empties when its test class finishes.</summary>
internal interface IClassCache
{
    void Reset();
}

/// <summary>
/// A lazily built value shared by the tests of one class, like <see cref="Lazy{T}"/>, but dropped
/// when the class finishes (and built again if it's used after that).
/// </summary>
internal sealed class ClassCache<T>(Func<T> factory) : IClassCache
{
    private Lazy<T> _value = new(factory);

    public T Value => _value.Value;

    public void Reset() => _value = new Lazy<T>(factory);
}

/// <summary>A static dictionary cache that is cleared when its test class finishes.</summary>
internal sealed class CacheDictionary<TKey, TValue> : Dictionary<TKey, TValue>, IClassCache
    where TKey : notnull
{
    public void Reset()
    {
        lock (this)
            Clear();
    }
}

/// <summary>
/// Class fixture for a <see cref="LargeImages"/> class: when the class has finished, resets every
/// static <see cref="IClassCache"/> field of the class (and of its nested types), then runs a
/// compacting collection so the next class starts from a small heap.
/// </summary>
public sealed class ReleaseAfterClass<TClass> : IDisposable
{
    public void Dispose()
    {
        Reset(typeof(TClass));
        LargeImages.Collect();
    }

    private static void Reset(Type type)
    {
        foreach (var field in type.GetFields(BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic))
        {
            if (field.GetValue(null) is IClassCache cache)
                cache.Reset();
        }
        foreach (var nested in type.GetNestedTypes(BindingFlags.Public | BindingFlags.NonPublic))
        {
            if (!nested.ContainsGenericParameters)
                Reset(nested);
        }
    }
}
