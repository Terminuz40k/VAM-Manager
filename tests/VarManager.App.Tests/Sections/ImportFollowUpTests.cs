using VarManager.App.Sections;
using VarManager.Core.Files;
using VarManager.Core.Inbox;
using VarManager.Core.Index;
using VarManager.Core.Pending;

namespace VarManager.App.Tests.Sections;

public class ImportFollowUpTests
{
    private const string Addon = @"C:\VaM\AddonPackages";

    private static IndexRecord Rec(string fullName, params string[] deps)
    {
        var name = fullName.Split('.');
        return new IndexRecord
        {
            Path = Path.Combine(Addon, fullName + ".var"), Location = PackageLocation.AddonPackages, FullName = fullName,
            Creator = name[0], Package = name[1], Version = int.Parse(name[2]), Dependencies = deps, AllDependencies = deps,
        };
    }

    private static EntryRunResult Done(string action, string destination) => new(
        new PendingEntry { Action = action, Title = action, Steps = [PendingStep.Copy(@"D:\Inbox\x.var", destination)] },
        EntryRunStatus.Done, null, []);

    [Fact]
    public void Lists_what_newly_imported_packages_miss()
    {
        var index = new PackageIndex([Rec("New.Scene.1", "Gone.A.1", "Have.B.1", "Gone.C.latest"), Rec("Have.B.1"), Rec("Old.Thing.1", "Other.Gone.1")]);
        var report = new QueueRunReport(false, [Done(InboxActions.ImportAction, Path.Combine(Addon, "New.Scene.1.var")), Done("Archive", @"D:\Archive\Old\Old.Thing.1.var")], new SpaceChange(0, 0, 0, 0));

        Assert.Equal("Newly imported packages need 2 missing dependencies: Gone.A.1, Gone.C.latest", ImportFollowUp.For(report, index));
    }

    [Fact]
    public void Nothing_to_say_when_the_imports_are_complete_or_nothing_was_imported()
    {
        var index = new PackageIndex([Rec("New.Scene.1", "Have.B.1"), Rec("Have.B.1")]);

        Assert.Null(ImportFollowUp.For(new QueueRunReport(false, [Done(InboxActions.ImportAction, Path.Combine(Addon, "New.Scene.1.var"))], new SpaceChange(0, 0, 0, 0)), index));
        Assert.Null(ImportFollowUp.For(new QueueRunReport(false, [], new SpaceChange(0, 0, 0, 0)), index));
    }
}
