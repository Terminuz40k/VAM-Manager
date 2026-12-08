using VarManager.Textures.Jobs;

namespace VarManager.Textures.Tests;

/// <summary>T1-6: job types are found by discovery, so a new handler class needs no registration edit.</summary>
public class JobRegistryTests
{
    [Fact]
    public void Every_existing_job_type_is_registered()
    {
        var types = JobRegistry.CreateDefault().Types.ToList();
        foreach (var expected in new[] { ResaveJob.TypeName, UvWireJob.TypeName, SheetJob.TypeName, FillJob.TypeName })
            Assert.Contains(expected, types);
    }

    [Fact]
    public void Discovery_finds_only_public_concrete_handlers_in_a_fixed_order()
    {
        var found = JobRegistry.DiscoverHandlerTypes().ToList();
        Assert.All(found, t => Assert.True(t.IsPublic && !t.IsAbstract && typeof(IJobHandler).IsAssignableFrom(t)));
        Assert.Equal(found.Select(t => t.FullName).Order(StringComparer.Ordinal), found.Select(t => t.FullName));
        Assert.Equal(found.Count, JobRegistry.CreateDefault().Types.Count());
    }

    [Fact]
    public void A_duplicate_type_name_still_fails_clearly()
    {
        var registry = new JobRegistry().Register(new ResaveJob());
        var e = Assert.Throws<InvalidOperationException>(() => registry.Register(new ResaveJob()));
        Assert.Contains(ResaveJob.TypeName, e.Message);
    }
}
