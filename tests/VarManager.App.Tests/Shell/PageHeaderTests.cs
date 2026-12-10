using VarManager.App.Sections;
using VarManager.App.Shell;
using VarManager.Core.Settings;

namespace VarManager.App.Tests.Shell;

/// <summary>U2-2: every main screen's page header: the sidebar area as its label, the title and one line.</summary>
public class PageHeaderTests
{
    private sealed class StubSection(string key, bool pinned = false) : SectionViewModel(key, key, "", pinned);

    [Fact]
    public void The_label_is_the_area_the_screen_sits_in_and_the_shared_screens_say_the_app_name()
    {
        string[] keys = ["library", "texture-studio", "health-check", "something-new", "pending", "log", "settings"];
        var shell = new ShellViewModel(keys.Select(k => (SectionViewModel)new StubSection(k, k == "settings")), new UiState(), "status");
        var area = shell.TopSections.Concat(shell.BottomSections).ToDictionary(s => s.Key, s => s.Area);

        Assert.Equal("Var Management", area["library"]);
        Assert.Equal("Texture Studio", area["texture-studio"]);
        Assert.Equal("Tools", area["health-check"]);
        // A screen the layout doesn't know joins the first group, and takes its label.
        Assert.Equal("Var Management", area["something-new"]);
        Assert.All(["pending", "log", "settings"], k => Assert.Equal(ShellViewModel.BottomArea, area[k]));
    }

    [Fact]
    public void The_Library_and_Looks_describe_themselves_in_one_line()
    {
        var library = new LibrarySectionViewModel(new ListViewState(), () => null);
        var looks = new LibrarySectionViewModel(new ListViewState(), () => null, looks: _ => new Core.Shared.LookVerdict(true, "", false), looksOnly: true);

        Assert.StartsWith("Every package", library.Description);
        Assert.StartsWith("Packages with an appearance preset", looks.Description);
        Assert.DoesNotContain('\n', library.Description + looks.Description);
    }

    [Fact]
    public void The_header_label_is_drawn_in_capitals_and_the_selector_finds_nothing_for_a_screen_without_buttons()
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try
            {
                var header = new PageHeader { Label = "Var Management" };
                Assert.Equal("VAR MANAGEMENT", header.LabelText);
                Assert.False(header.Focusable);
                var template = new HeaderActionsTemplateSelector().SelectTemplate(new StubSection("report"), new System.Windows.Controls.ContentPresenter());
                Assert.NotNull(template);
                Assert.Null(template.VisualTree);
            }
            catch (Exception ex)
            {
                failure = ex;
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        if (failure is not null)
            throw failure;
    }
}
