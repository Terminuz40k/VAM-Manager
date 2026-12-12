using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using VarManager.App.Sections;
using VarManager.App.Shell;

namespace VarManager.App.Tests.Shell;

/// <summary>
/// U2-2: the page header's buttons (Shell/HeaderActions.xaml) and the panel that lays the header out.
/// Loads the real XAML on an STA thread; nothing is shown.
/// </summary>
public class HeaderActionsTests
{
    private static void OnSta(Action test)
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try
            {
                test();
            }
            catch (Exception ex)
            {
                failure = ex;
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        Assert.True(thread.Join(TimeSpan.FromMinutes(1)));
        if (failure is not null)
            throw new Xunit.Sdk.XunitException(failure.ToString());
    }

    private static ResourceDictionary Load() =>
        (ResourceDictionary)Application.LoadComponent(new Uri($"/{typeof(PageHeader).Assembly.GetName().Name};component/Shell/HeaderActions.xaml", UriKind.Relative));

    /// <summary>The command binding path of every button in a template, in order.</summary>
    private static List<string> Commands(DataTemplate template)
    {
        var found = new List<string>();
        void Walk(object node)
        {
            if (node is ButtonBase button && BindingOperations.GetBinding(button, ButtonBase.CommandProperty) is { } binding)
                found.Add(binding.Path.Path);
            if (node is DependencyObject element)
                foreach (var child in LogicalTreeHelper.GetChildren(element))
                    Walk(child);
        }
        Walk(template.LoadContent());
        return found;
    }

    /// <summary>The section keys that have header buttons, the section type, and the commands they bind.</summary>
    private static readonly (string Key, Type Section, string[] Commands)[] Expected =
    [
        (LibrarySectionViewModel.SectionKey, typeof(LibrarySectionViewModel), ["DataContext.Scan.RefreshCommand", nameof(LibrarySectionViewModel.OpenInboxCommand)]),
        (LibrarySectionViewModel.LooksSectionKey, typeof(LibrarySectionViewModel), ["DataContext.Scan.RefreshCommand"]),
        (HealthCheckSectionViewModel.SectionKey, typeof(HealthCheckSectionViewModel), [nameof(HealthCheckSectionViewModel.RunCommand)]),
        (PendingSectionViewModel.SectionKey, typeof(PendingSectionViewModel),
            [nameof(PendingSectionViewModel.ClearCommand), nameof(PendingSectionViewModel.DryRunCommand), nameof(PendingSectionViewModel.ApplyCommand)]),
        (LogSectionViewModel.SectionKey, typeof(LogSectionViewModel), [nameof(LogSectionViewModel.UndoLastCommand), nameof(LogSectionViewModel.RefreshCommand)]),
        // U3-2: Texture Studio's "How to use this" opens the detail pane, which is the shell's.
        (VarManager.App.TextureStudio.TextureStudioSectionViewModel.SectionKey, typeof(VarManager.App.TextureStudio.TextureStudioSectionViewModel), ["DataContext.ToggleDetailPaneCommand"]),
    ];

    [Fact]
    public void Each_screen_with_header_buttons_has_a_template_under_its_section_key_binding_its_commands() => OnSta(() =>
    {
        var dictionary = Load();

        foreach (var (key, section, commands) in Expected)
        {
            var template = dictionary[HeaderActionsTemplateSelector.KeyPrefix + key] as DataTemplate;
            Assert.True(template is not null, $"No header buttons for {key}");
            var bound = Commands(template!);
            Assert.Equal(commands, bound);
            foreach (var path in bound)
            {
                // A path on the section must name a command it has; the Refresh path goes through the shell's Scan.
                if (path == "DataContext.ToggleDetailPaneCommand")
                    Assert.NotNull(typeof(ShellViewModel).GetProperty(nameof(ShellViewModel.ToggleDetailPaneCommand)));
                else if (path.StartsWith("DataContext.", StringComparison.Ordinal))
                {
                    Assert.Equal("DataContext.Scan.RefreshCommand", path);
                    Assert.NotNull(typeof(ShellViewModel).GetProperty(nameof(ShellViewModel.Scan)));
                    Assert.NotNull(typeof(ScanStatusViewModel).GetProperty(nameof(ScanStatusViewModel.RefreshCommand)));
                }
                else
                    Assert.True(section.GetProperty(path) is not null, $"{section.Name} has no {path}");
            }
        }
    });

    [Fact]
    public void Every_header_template_belongs_to_a_known_screen() => OnSta(() =>
    {
        var keys = Load().Keys.OfType<string>().Where(k => k.StartsWith(HeaderActionsTemplateSelector.KeyPrefix, StringComparison.Ordinal)).Order().ToList();

        Assert.Equal(Expected.Select(e => HeaderActionsTemplateSelector.KeyPrefix + e.Key).Order(), keys);
    });

    private static (PageHeaderPanel Panel, Border Text, Border Actions) Panel()
    {
        var text = new Border { Width = 300, Height = 60 };
        var actions = new Border { Width = 200, Height = 30 };
        var panel = new PageHeaderPanel { MinTextWidth = 260, Spacing = 16, StackedSpacing = 8 };
        panel.Children.Add(text);
        panel.Children.Add(actions);
        return (panel, text, actions);
    }

    [Fact]
    public void The_header_puts_its_buttons_beside_the_text_when_there_is_room() => OnSta(() =>
    {
        var (panel, text, actions) = Panel();

        panel.Measure(new Size(800, double.PositiveInfinity));
        panel.Arrange(new Rect(0, 0, 800, panel.DesiredSize.Height));

        Assert.False(panel.IsStacked);
        Assert.Equal(60, panel.DesiredSize.Height);
        // Right edge, centred on the text block; the text gets the rest less the gap.
        Assert.Equal(new Rect(600, 15, 200, 30), LayoutInformation.GetLayoutSlot(actions));
        Assert.Equal(584, LayoutInformation.GetLayoutSlot(text).Width);
    });

    [Fact]
    public void The_header_stacks_its_buttons_under_the_text_on_a_narrow_screen() => OnSta(() =>
    {
        var (panel, text, actions) = Panel();

        // 470 - 200 - 16 = 254, under the 260 the text needs.
        panel.Measure(new Size(470, double.PositiveInfinity));
        panel.Arrange(new Rect(0, 0, 470, panel.DesiredSize.Height));

        Assert.True(panel.IsStacked);
        Assert.Equal(60 + 8 + 30, panel.DesiredSize.Height);
        Assert.Equal(new Rect(0, 0, 470, 60), LayoutInformation.GetLayoutSlot(text));
        Assert.Equal(new Rect(0, 68, 200, 30), LayoutInformation.GetLayoutSlot(actions));

        // Exactly enough room: beside again.
        panel.Measure(new Size(476, double.PositiveInfinity));
        Assert.False(panel.IsStacked);
    });

    [Fact]
    public void A_header_without_buttons_never_stacks() => OnSta(() =>
    {
        var (panel, _, actions) = Panel();
        actions.Width = 0;

        panel.Measure(new Size(100, double.PositiveInfinity));

        Assert.False(panel.IsStacked);
        Assert.Equal(60, panel.DesiredSize.Height);
    });
}
