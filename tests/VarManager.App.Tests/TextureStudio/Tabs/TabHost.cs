using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Documents;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using VarManager.App.TextureStudio;
using VarManager.App.TextureStudio.Layout;
using VarManager.App.Tests.TextureStudio.Layout;

namespace VarManager.App.Tests.TextureStudio.Tabs;

/// <summary>
/// U3-2: the real Texture Studio screen over the synthetic library, in a stand-in for the app's window (sidebar, page margins,
/// the title row, details pane and status bar at their real sizes), for the tab layout tests and the review renders. Nothing is
/// shown on screen: it is measured, arranged and rendered, and a message-only HwndSource gives it the dispatcher.
/// </summary>
internal sealed class TabHost : IDisposable
{
    public const double Sidebar = 220;
    public const double DetailsPane = 325;

    private readonly List<string> _bindingErrors = [];
    private readonly BindingErrorListener _listener;
    private HwndSource? _source;

    public TabHost(StudioFixture fixture)
    {
        Fixture = fixture;
        Studio = fixture.Studio;
        Studio.Runs.OpenFile = Opened.Add;
        Studio.Runs.OpenFolder = Opened.Add;
        _listener = new BindingErrorListener(_bindingErrors);
        View = new TextureStudioView { DataContext = Studio };
        Root = Window(View, details: false);
    }

    public StudioFixture Fixture { get; }

    public TextureStudioSectionViewModel Studio { get; }

    public TextureStudioView View { get; }

    public FrameworkElement Root { get; private set; }

    public List<string> Opened { get; } = [];

    /// <summary>The binding errors WPF has reported since the host was made.</summary>
    public IReadOnlyList<string> BindingErrors => _bindingErrors;

    public StudioFrame? Frame => StudioStage.Find<StudioFrame>(Root).FirstOrDefault();

    public void Dispose()
    {
        _listener.Dispose();
        _source?.Dispose();
    }

    /// <summary>For the review pictures only: the application's theme, as on screen. The tests leave it out, as it is owned by one thread.</summary>
    public static void EnsureApplication()
    {
        if (Application.Current is null)
            _ = new Application();
#pragma warning disable WPF0001
        Application.Current!.ThemeMode = ThemeMode.Dark;
#pragma warning restore WPF0001
        if (!Application.Current.Resources.MergedDictionaries.Any(d => d.Source?.OriginalString.EndsWith("Shell.xaml", StringComparison.Ordinal) == true))
            Application.Current.Resources.MergedDictionaries.Add(new ResourceDictionary { Source = new Uri($"pack://application:,,,/{typeof(StudioFrame).Assembly.GetName().Name};component/Themes/Shell.xaml") });
    }

    /// <summary>Gives the host a window of its own that is never shown, so templates load as they do on screen.</summary>
    public void Attach(double width, double height)
    {
        _source ??= new HwndSource(new HwndSourceParameters("U3-2 tabs") { ParentWindow = new IntPtr(-3), WindowStyle = 0, Width = (int)width, Height = (int)height })
        {
            RootVisual = Root,
        };
    }

    /// <summary>The screen as the open page of a stand-in for the app's window.</summary>
    public static FrameworkElement Window(UIElement view, bool details)
    {
        var root = new Grid();
        root.SetResourceReference(Panel.BackgroundProperty, "WindowBackgroundBrush");
        root.SetResourceReference(TextElement.ForegroundProperty, "TextBrush");
        root.SetResourceReference(TextElement.FontFamilyProperty, "TextFont");
        TextElement.SetFontSize(root, 14);
        root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(Sidebar) });
        root.ColumnDefinitions.Add(new ColumnDefinition());
        root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(details ? DetailsPane : 0) });
        root.RowDefinitions.Add(new RowDefinition());
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(28) });

        var title = new TextBlock { Text = "Texture Studio", FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center };
        title.SetResourceReference(TextBlock.FontSizeProperty, "TextSizePageTitle");
        var help = new Button { Content = "How to use this", VerticalAlignment = VerticalAlignment.Center };
        help.SetResourceReference(Control.PaddingProperty, "StudioButtonPadding");
        help.SetResourceReference(ContentControl.ContentTemplateProperty, "StudioHelpLabel");
        DockPanel.SetDock(help, Dock.Right);
        var header = new DockPanel { Margin = new Thickness(0, 0, 0, 6) };
        header.Children.Add(help);
        header.Children.Add(title);
        DockPanel.SetDock(header, Dock.Top);
        var page = new DockPanel { Margin = new Thickness(24, 20, 24, 16) };
        page.Children.Add(header);
        page.Children.Add(view);

        root.Children.Add(Pane("(sidebar)", 0, 0, new Thickness(0)));
        var content = new Border { Child = page, BorderThickness = new Thickness(1, 1, 0, 0) };
        content.SetResourceReference(Border.BorderBrushProperty, "LineBrush");
        Grid.SetColumn(content, 1);
        root.Children.Add(content);
        root.Children.Add(Pane("(details pane)", 2, 0, new Thickness(1, 1, 0, 0)));
        var status = Pane("(status bar)", 0, 1, new Thickness(0, 1, 0, 0));
        Grid.SetColumnSpan(status, 3);
        root.Children.Add(status);
        return root;
    }

    private static Border Pane(string text, int column, int row, Thickness line)
    {
        var pane = new Border { BorderThickness = line, Child = new TextBlock { Text = text, Opacity = 0.5, Margin = new Thickness(14, 4, 0, 0) } };
        pane.SetResourceReference(Border.BorderBrushProperty, "LineBrush");
        pane.SetResourceReference(Border.BackgroundProperty, "WindowBackgroundBrush");
        Grid.SetColumn(pane, column);
        Grid.SetRow(pane, row);
        return pane;
    }

    public void ShowDetails(bool on)
    {
        ((Grid)Root).ColumnDefinitions[2].Width = new GridLength(on ? DetailsPane : 0);
    }

    /// <summary>Measures and arranges at a window size, letting the pictures and the thumbnails settle.</summary>
    public void Layout(double width, double height)
    {
        Attach(width, height);
        for (var pass = 0; pass < 5; pass++)
        {
            Root.Measure(new Size(width, height));
            Root.Arrange(new Rect(0, 0, width, height));
            Root.UpdateLayout();
            StudioStage.Pump(Studio.SelectedTab.Preview.Pending);
        }
        // Thumbnails are read from disk on other threads.
        for (var i = 0; i < 30; i++)
        {
            StudioStage.Pump(Task.Delay(10));
            if (StudioStage.Find<FrameworkElement>(Root).Select(e => e.DataContext).OfType<StudioResultItem>().All(r => r.Thumbnail?.IsLoaded != false))
                break;
        }
        Root.Measure(new Size(width, height));
        Root.Arrange(new Rect(0, 0, width, height));
        Root.UpdateLayout();
    }

    public void Render(string path, double width, double height, double scale = 1)
    {
        Layout(width, height);
        var bitmap = new RenderTargetBitmap((int)Math.Round(width * scale), (int)Math.Round(height * scale), 96 * scale, 96 * scale, PixelFormats.Pbgra32);
        bitmap.Render(Root);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        using var file = File.Create(path);
        encoder.Save(file);
    }

    /// <summary>Collects WPF's binding errors (a path that finds nothing) as the tests see them.</summary>
    private sealed class BindingErrorListener : TraceListener
    {
        private readonly List<string> _errors;
        private readonly SourceLevels _before;

        public BindingErrorListener(List<string> errors)
        {
            _errors = errors;
            _before = PresentationTraceSources.DataBindingSource.Switch.Level;
            PresentationTraceSources.DataBindingSource.Switch.Level = SourceLevels.Error;
            PresentationTraceSources.DataBindingSource.Listeners.Add(this);
        }

        public override void Write(string? message)
        {
        }

        public override void WriteLine(string? message)
        {
            if (!string.IsNullOrWhiteSpace(message))
                lock (_errors)
                    _errors.Add(message);
        }

        protected override void Dispose(bool disposing)
        {
            PresentationTraceSources.DataBindingSource.Listeners.Remove(this);
            PresentationTraceSources.DataBindingSource.Switch.Level = _before;
            base.Dispose(disposing);
        }
    }
}
