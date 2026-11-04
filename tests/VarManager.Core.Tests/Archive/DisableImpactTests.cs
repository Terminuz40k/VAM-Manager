using VarManager.Core.Archive;
using VarManager.Core.Index;

namespace VarManager.Core.Tests.Archive;

/// <summary>D8-3: the enabled packages a Disable would break, named on the queue entry.</summary>
public class DisableImpactTests
{
    private const string Addon = @"C:\VaM\AddonPackages";

    private static IndexRecord Rec(string fullName, params string[] dependencies)
    {
        var name = fullName.Split('.');
        return new IndexRecord
        {
            Path = Path.Combine(Addon, fullName + ".var"),
            Location = PackageLocation.AddonPackages,
            FullName = fullName,
            Creator = name[0],
            Package = name[1],
            Version = int.Parse(name[2]),
            Dependencies = dependencies,
            AllDependencies = dependencies,
        };
    }

    [Fact]
    public void The_warning_names_the_dependent_packages()
    {
        var hair = Rec("Gale.Bob.3");
        var index = new PackageIndex([hair, Rec("Kestrel.Hana.1", "Gale.Bob.3"), Rec("Velvet.Noor.2", "Gale.Bob.latest"), Rec("Moss.Grove.1")]);

        var impact = new DisableImpact(index, [hair]);

        Assert.Equal(["Needed by 2 enabled packages: Kestrel.Hana.1, Velvet.Noor.2"], impact.Warnings(hair));
    }

    [Fact]
    public void Another_installed_version_that_still_satisfies_the_reference_breaks_nothing()
    {
        var old = Rec("Gale.Bob.2");
        var index = new PackageIndex([old, Rec("Gale.Bob.3"), Rec("Kestrel.Hana.1", "Gale.Bob.latest"), Rec("Velvet.Noor.1", "Gale.Bob.min2")]);

        Assert.Empty(new DisableImpact(index, [old]).Warnings(old));
    }

    [Fact]
    public void An_exact_version_reference_is_broken_even_if_another_version_stays()
    {
        var old = Rec("Gale.Bob.2");
        var index = new PackageIndex([old, Rec("Gale.Bob.3"), Rec("Kestrel.Hana.1", "Gale.Bob.2")]);

        Assert.Equal(["Needed by 1 enabled package: Kestrel.Hana.1"], new DisableImpact(index, [old]).Warnings(old));
    }

    [Fact]
    public void Packages_disabled_in_the_same_batch_are_not_dependents()
    {
        var hair = Rec("Gale.Bob.3");
        var look = Rec("Kestrel.Hana.1", "Gale.Bob.3");
        var index = new PackageIndex([hair, look]);

        Assert.Empty(new DisableImpact(index, [hair, look]).Warnings(hair));
    }

    [Fact]
    public void A_nested_reference_counts_because_VaM_marks_the_package_red_for_it()
    {
        var hair = Rec("Gale.Bob.3");
        var scene = Rec("Moss.Scene.1", "Kestrel.Hana.1") with { AllDependencies = ["Kestrel.Hana.1", "Gale.Bob.3"] };
        var index = new PackageIndex([hair, Rec("Kestrel.Hana.1", "Gale.Bob.3"), scene]);

        Assert.Equal(["Kestrel.Hana.1", "Moss.Scene.1"], new DisableImpact(index, [hair]).Dependents(hair).Select(r => r.FullName));
    }

    [Fact]
    public void Long_lists_are_cut_after_five_names()
    {
        var hair = Rec("Gale.Bob.3");
        var users = Enumerable.Range(1, 8).Select(i => Rec($"User.Look{i}.1", "Gale.Bob.3")).ToList();
        var index = new PackageIndex([hair, .. users]);

        Assert.Equal(["Needed by 8 enabled packages: User.Look1.1, User.Look2.1, User.Look3.1, User.Look4.1, User.Look5.1 and 3 more"],
            new DisableImpact(index, [hair]).Warnings(hair));
    }

    [Fact]
    public void Archive_and_inbox_copies_are_not_dependents()
    {
        var hair = Rec("Gale.Bob.3");
        var archived = Rec("Kestrel.Hana.1", "Gale.Bob.3") with { Location = PackageLocation.Archive, Path = @"D:\Archive\Kestrel\Kestrel.Hana.1.var" };

        Assert.Empty(new DisableImpact(new PackageIndex([hair, archived]), [hair]).Warnings(hair));
    }
}
