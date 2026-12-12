using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using VarManager.App.Mvvm;
using VarManager.App.TextureSets;
using VarManager.App.TextureStudio;
using VarManager.App.TextureStudio.Layout;
using VarManager.Core.SkinBuilder;
using VarManager.Core.TextureSets;
using VarManager.Core.User;
using VarManager.Textures.Imaging;
using VarManager.Textures.Normals;

namespace VarManager.App.Tests.TextureStudio.Layout;

/// <summary>
/// U3-1: the new Texture Studio parts put together as Body swap and Cleanup, over invented looks and
/// procedural pictures, in a stand-in for the app's window (sidebar, page margins, details pane, status bar
/// at their real sizes). For tests and review renders only; U3-2 puts the parts in the real tabs.
/// </summary>
internal sealed class StudioStage : IDisposable
{
    public const double Sidebar = 220;
    public const double DetailsPane = 325;

    private static readonly ICommand Nothing = new RelayCommand(() => { });

    private readonly string _folder = Directory.CreateTempSubdirectory("vm-stage-").FullName;

    public StudioStage(int looks = 312)
    {
        User = new UserStore(_folder);
        User.Load();
        Entries = [.. Enumerable.Range(0, looks).Select(Entry)];
        Looks = Sets(Entries);
        Bodies = Sets(Entries);
        if (looks > 2)
            User.SetTextureSetFavorite([Entries[0].Key, Entries[2].Key], true);

        FaceCard = new StudioSourceCardViewModel("Keep the face of", "look", Looks, () => { }, () => Left++);
        BodyCard = new StudioSourceCardViewModel("Use the body of", "body", Bodies, () => { });
        WorkCard = new StudioSourceCardViewModel("Working on", "look", Looks, () => { }, () => Left++);
        SwapSource = new StudioSourceBarViewModel(FaceCard, BodyCard);
        CleanupSource = new StudioSourceBarViewModel(WorkCard);

        Preview = new StudioPreviewViewModel(true, Render);
        Results = new StudioResultsViewModel(Opened.Add);
        SwapPicture = new StudioPreviewPicture(Preview, Results)
        {
            EmptyTitle = "No look chosen yet",
            EmptyText = "Choose the look whose face you keep, and the one whose body you want.",
            BeforeNote = "Before. Press Swap the body to see the result.",
        };
        ConvertCard = StudioSourceCardViewModel.ForFolder("Convert the skin in", "skin",
            [new StudioAction("Browse…", Nothing, "Pick the folder with the skin's map files"), new StudioAction("Package…", Nothing, "Pick a package with the map files in it")],
            "Pick the folder with the skin's map files, or a package.");
        ConvertSource = new StudioSourceBarViewModel(ConvertCard);
        SwapParts = new StudioPartStripViewModel(p => SwapPicture.ShowPart(p.Id));
        CleanupParts = new StudioPartStripViewModel();
        SwapBar = new StudioActionBarViewModel(new StudioAction("Swap the body", Nothing), Nothing)
        {
            RunAgain = new StudioAction("Swap again", Nothing),
            Next = new StudioAction("Send to Skin Builder", Nothing),
            AfterRun = [new StudioAction("Open folder", Nothing)],
        };
        CleanupBar = new StudioActionBarViewModel(new StudioAction("Clean the torso", Nothing), Nothing) { Extra = [new StudioAction("Find again", Nothing)] };
    }

    public UserStore User { get; }

    public IReadOnlyList<TextureSetEntry> Entries { get; }

    public TextureSetPickerViewModel Looks { get; }

    public TextureSetPickerViewModel Bodies { get; }

    public StudioSourceCardViewModel FaceCard { get; }

    public StudioSourceCardViewModel BodyCard { get; }

    public StudioSourceCardViewModel WorkCard { get; }

    /// <summary>Convert's card: a folder or a package, no library.</summary>
    public StudioSourceCardViewModel ConvertCard { get; }

    public StudioSourceBarViewModel ConvertSource { get; }

    public StudioSourceBarViewModel SwapSource { get; }

    public StudioSourceBarViewModel CleanupSource { get; }

    public StudioPreviewViewModel Preview { get; }

    public StudioPreviewPicture SwapPicture { get; }

    public StudioResultsViewModel Results { get; }

    public StudioPartStripViewModel SwapParts { get; }

    public StudioPartStripViewModel CleanupParts { get; private set; }

    public StudioActionBarViewModel SwapBar { get; }

    public StudioActionBarViewModel CleanupBar { get; }

    public List<string> Opened { get; } = [];

    /// <summary>How often the user left a folder for the library's look.</summary>
    public int Left { get; private set; }

    public void Dispose()
    {
        try
        {
            Directory.Delete(_folder, true);
        }
        catch (IOException)
        {
        }
    }

    /// <summary>An invented look. Number 1 has no genitals, number 4 no limbs and no genitals; the rest have every part.</summary>
    private static TextureSetEntry Entry(int i)
    {
        string[] first = ["Amber", "Birch", "Cobalt", "Dune", "Ember", "Fern", "Garnet", "Hazel", "Ivory", "Juniper"];
        var name = i switch { 0 => "Example look", 1 => "Example body", _ => $"{first[i % first.Length]} {i}" };
        var zones = TextureSlots.Zones.Where(z => !(z == TextureSlots.Genitals && i is 1 or 4) && !(z == TextureSlots.Limbs && i == 4));
        return new TextureSetEntry
        {
            Key = $"Studio{i % 7}.Look{i}:/a.vap",
            Kind = TextureSetKind.Preset,
            Label = name,
            Source = "a.vap",
            Maps = [.. zones.Select(z => new TextureSetMap(z, TextureSlots.Diffuse, z + ".png", @"X:\none\" + z + ".png", null, null, 4096, 4096))],
        };
    }

    private TextureSetPickerViewModel Sets(IReadOnlyList<TextureSetEntry> entries) =>
        new(() => entries, User, (entry, _) => Task.FromResult<ImageSource?>(entry.Label.EndsWith('3') ? Skin(48, 0.1, false) : null));

    // ------------------------------ states ------------------------------

    public static PreviewSources Sources(bool done) => new(
        [.. TextureSlots.Zones.Select(z => new PreviewTile(z, StudioNames.Part(z),
        [
            new PreviewMapSource(TextureSlots.Diffuse, "before", done ? "after" : null),
            new PreviewMapSource(TextureSlots.Normal, "before", done ? "after" : null),
        ]))], done ? "strip" : null, NormalDefaults.VaM);

    public void PickBoth()
    {
        Looks.Selected = Looks.Items.First(i => i.Label == "Example look");
        Bodies.Selected = Bodies.Items.First(i => i.Label == "Example body");
    }

    public void SwapReady()
    {
        PickBoth();
        SwapParts.Update(() =>
        {
            foreach (var part in SwapParts.Parts)
            {
                part.Thumbnail = new("", _ => Task.FromResult<ImageSource?>(Skin(96, 0, false)));
                part.Show(part.Id == TextureSlots.Face ? "stays" : "will change");
            }
            SwapParts.Select(TextureSlots.Torso);
        });
        Preview.Update(Sources(false));
        SwapBar.ShowReady();
    }

    public void SwapDone()
    {
        SwapReady();
        SwapParts.Update(() =>
        {
            foreach (var part in SwapParts.Parts)
                part.Show(part.Id == TextureSlots.Face ? "kept" : "new");
        });
        Preview.Update(Sources(true));
        SwapBar.ShowDone("Done in 41 s. 4 parts are ready.");
        Results.Show(Files());
    }

    /// <summary>A run's files: real small PNGs in the stage's folder, one of them missing, plus the check files.</summary>
    public IReadOnlyList<StudioResultFile> Files()
    {
        var files = new List<StudioResultFile>();
        foreach (var (skin, zones) in new[] { ("Example look", TextureSlots.Zones), ("Example look, second make-up", [TextureSlots.Face]) })
        {
            foreach (var zone in zones)
            {
                foreach (var map in SkinTrayKinds.TileMapTypes)
                {
                    var path = Path.Combine(_folder, $"{skin.Length}_{zone}_{map}.png");
                    if (map != TextureSlots.Gloss || zone != TextureSlots.Limbs)
                    {
                        Save(map switch
                        {
                            TextureSlots.Diffuse => Skin(256, 0, true),
                            TextureSlots.Normal => Flat(0x80, 0x80, 0xF0),
                            TextureSlots.Specular => Flat(0x60, 0x60, 0x60),
                            _ => Flat(0x90, 0x90, 0x90),
                        }, path);
                    }
                    files.Add(new StudioResultFile(path, skin, SkinTrayKinds.Tile(zone, map)));
                }
            }
        }
        files.Add(new StudioResultFile(Path.Combine(_folder, "body-swap_review_3fa91c.png"), "Example look", null));
        files.Add(new StudioResultFile(Path.Combine(_folder, "seam_report_3fa91c.json"), "Example look", null));
        files.Add(new StudioResultFile(Path.Combine(_folder, "job_3fa91c.json"), "Example look", null));
        return files;
    }

    // ------------------------------ the page ------------------------------

    private static StudioField Field(string label, object content, string? value = null, string? hint = null) =>
        new() { Header = label, Content = content, Value = value, Hint = hint };

    /// <summary>Choices of which one is chosen at a time, the first to start with.</summary>
    public static IReadOnlyList<StudioChoice> Group(params StudioChoice[] choices)
    {
        foreach (var choice in choices)
        {
            choice.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName != nameof(StudioChoice.IsSelected) || !choice.IsSelected)
                    return;
                foreach (var other in choices.Where(c => c != choice))
                    other.IsSelected = false;
            };
        }
        choices[0].IsSelected = true;
        return choices;
    }

    private static CheckBox Tick(string text) => new() { Content = text, IsChecked = true, Margin = new Thickness(0, 0, 0, 20) };

    public static StudioChoiceList Segments(params string[] labels)
    {
        var list = new StudioChoiceList { ItemsSource = Group([.. labels.Select(l => new StudioChoice(l, l))]) };
        list.SetResourceReference(FrameworkElement.StyleProperty, "StudioSegments");
        return list;
    }

    private static StackPanel SwapSettings()
    {
        var panel = new StackPanel();
        panel.Children.Add(Tick("Match the skin tone"));
        panel.Children.Add(Field("Change the tone of", Segments("The body", "The face")));
        panel.Children.Add(Field("Match", Segments("Overall", "Area by area")));
        panel.Children.Add(Field("Strength", new Slider { Maximum = 100, Value = 100 }, "100%"));
        panel.Children.Add(Tick("Smooth the border at the neck"));
        panel.Children.Add(Field("How much the face adapts", new Slider { Maximum = 100, Value = 70 }, "70%", "The torso takes the rest."));
        panel.Children.Add(Field("Shine of the skin from", Segments("The look", "The body")));
        panel.Children.Add(Tick("Also make the genital map"));
        return panel;
    }

    private static StackPanel CleanupSettings(ObservableCollection<CleanupCandidate> spots)
    {
        var tools = Group([.. new[] { "Pick spots", "Paint to fix", "Protect", "Mark hair", "Copy from", "Eraser" }.Select(l => new StudioChoice(l, l))]);
        string[] glyphs = ["\uE8B3", "\uE790", "\uE72E", "\uE7E6", "\uE8C8", "\uE75C"];
        var list = new StudioChoiceList { ItemsSource = tools.Select((t, i) => new StudioToolChoice(t, glyphs[i])).ToList() };
        list.SetResourceReference(FrameworkElement.StyleProperty, "StudioTools");
        var panel = new StackPanel();
        panel.Children.Add(Field("How much to find", new Slider { Maximum = 100, Value = 30 }, "Calm", "Clear blemishes only. Move right for fainter spots."));
        panel.Children.Add(Field("Tool", list));
        if (spots.Count == 0)
            return panel;
        var found = new StudioSpotList { ItemsSource = spots };
        panel.Children.Add(Field("Found on the torso", found, $"{spots.Count(x => x.IsEnabled)} of {spots.Count} will be cleaned"));
        return panel;
    }

    private static StackPanel Sections()
    {
        var panel = new StackPanel();
        panel.Children.Add(new StudioFold { Header = "Map files", Summary = "all from the look" });
        panel.Children.Add(new StudioFold { Header = "Earlier runs", Summary = "3" });
        panel.Children.Add(new StudioFold { Header = "Technical details" });
        return panel;
    }

    /// <summary>The resources a screen has: the app's theme and shell styles (unless the application has them), and the parts.</summary>
    public static ResourceDictionary Resources(bool withShell)
    {
        _ = System.IO.Packaging.PackUriHelper.UriSchemePack;
        var assembly = typeof(StudioFrame).Assembly.GetName().Name;
        var all = new ResourceDictionary();
        if (withShell)
            all.MergedDictionaries.Add((ResourceDictionary)Application.LoadComponent(new Uri($"/{assembly};component/Themes/Shell.xaml", UriKind.Relative)));
        all.MergedDictionaries.Add((ResourceDictionary)Application.LoadComponent(new Uri($"/{assembly};component/TextureStudio/Layout/StudioParts.xaml", UriKind.Relative)));
        return all;
    }

    private static void BindPicker(StudioFrame frame, StudioSourceBarViewModel source) =>
        frame.SetBinding(StudioFrame.PickerProperty, new System.Windows.Data.Binding(nameof(StudioSourceBarViewModel.OpenPicker)) { Source = source });

    public StudioFrame SwapFrame() => Frame(SwapSource, SwapSettings(), SwapParts, SwapPicture, SwapBar);

    /// <summary>The Cleanup page over the real tile canvas; without <paramref name="found"/> as it is before a look is picked.</summary>
    /// <param name="after">As it is after a run, with four buttons in the bottom bar.</param>
    public StudioFrame CleanupFrame(bool found, bool after = false)
    {
        var spots = new ObservableCollection<CleanupCandidate>();
        var tile = new StudioPictureView("spots", "Spots", toolTip: "The spots found. Click one to keep it as it is.") { IsFirst = true, HasPicture = false, ZoomStep = 2 };
        var preview = new StudioPreviewViewModel(false, Render);
        var picture = new StudioPreviewPicture(preview, null, tile)
        {
            EmptyTitle = "No look chosen yet",
            EmptyText = "Choose a look above. Then press Find spots to look for blemishes.",
        };
        CleanupParts = new StudioPartStripViewModel(p => picture.ShowPart(p.Id));
        if (found)
        {
            Looks.Selected = Looks.Items.First(i => i.Label == "Example look");
            WorkCard.UseFolder(@"X:\VaM\Custom\Textures\Example", "Example look");
            preview.Update(Sources(after));
            CleanupParts.Update(() =>
            {
                foreach (var part in CleanupParts.Parts)
                {
                    part.Show("none yet");
                    part.Thumbnail = new("", _ => Task.FromResult<ImageSource?>(Skin(96, 0, true)));
                }
                CleanupParts[TextureSlots.Torso].Show("5 found");
                CleanupParts[TextureSlots.Genitals].Block("not in this look");
                CleanupParts.Select(TextureSlots.Torso);
            });
            (string Id, string Task, string Source, int X, int Y, int R)[] at =
            [
                ("Spot 1", "blemish", "diffuse", 190, 350, 17), ("Spot 2", "blemish", "diffuse", 392, 158, 15), ("Bump 1", "blemish", "normal", 440, 372, 16),
                ("Hair area", "hair", "diffuse", 300, 533, 40), ("Spot 3", "blemish", "diffuse", 262, 118, 13),
            ];
            foreach (var (id, task, source, x, y, r) in at)
                spots.Add(new CleanupCandidate(id, task, source, x, y, r, (x - r, y - r, 2 * r, 2 * r), 1, r * r));
            spots[4].IsEnabled = false;
            tile.Content = new TileView { Source = Skin(600, 0, true), Resolution = 600, Candidates = spots };
            tile.HasPicture = true;
            tile.Zoom = 1;
            tile.Actions = [new StudioAction("Undo", Nothing, Glyph: "\uE7A7")];
            CleanupBar.ShowReady("4 spots and areas will be cleaned");
            if (after)
            {
                CleanupBar.RunAgain = new StudioAction("Clean again", Nothing);
                CleanupBar.AfterRun = [new StudioAction("Open folder", Nothing)];
                CleanupBar.Next = new StudioAction("Send to Skin Builder", Nothing, Id: "SendToSkinBuilder");
                CleanupBar.ShowDone("Done in 8 s. The torso is ready.");
            }
        }
        else
        {
            CleanupParts.Update(() =>
            {
                foreach (var part in CleanupParts.Parts)
                    part.Block("no look yet");
            });
            CleanupBar.Run = new StudioAction("Find spots", Nothing);
            CleanupBar.Extra = [];
            CleanupBar.ShowBlocked(["Choose a look first."]);
        }
        return Frame(CleanupSource, CleanupSettings(spots), CleanupParts, picture, CleanupBar);
    }

    /// <summary>The Convert page: a folder card with two buttons, drop-down lists, and a message about missing files.</summary>
    public StudioFrame ConvertFrame()
    {
        ConvertCard.UseFolder(@"X:\Skins\Example skin");
        ConvertCard.FileCount = 24;
        var settings = new StackPanel();
        settings.Children.Add(new ContentControl
        {
            Focusable = false,
            Content = new StudioNoticeViewModel
            {
                Title = "2 DAZ files are missing", Text = "The converter needs them for this figure. Put them in the DAZ files folder.", IsShown = true,
                Actions = [new StudioAction("Open folder", Nothing), new StudioAction("Check again", Nothing)],
            },
        });
        settings.Children.Add(Field("Convert", Segments("Map by map", "The whole set")));
        settings.Children.Add(Field("The skin is made for", new ComboBox { ItemsSource = new[] { "Genesis 8 Female", "Genesis 3 Female" }, SelectedIndex = 0, HorizontalAlignment = HorizontalAlignment.Stretch }));
        settings.Children.Add(Field("Size of the new maps", Segments("As the skin", "2048 px", "4096 px", "8192 px")));
        var list = new StudioPictureView("set", "All files", new TextBlock { Text = "24 files", Margin = new Thickness(20) }) { IsFirst = true, IsOfPart = false };
        var bar = new StudioActionBarViewModel(new StudioAction("Convert the skin", Nothing, Id: "RunJob"), Nothing);
        bar.ShowBlocked(["The route from Genesis 8 Female needs two files that are missing. They are listed on the left."]);
        var parts = new StudioPartStripViewModel();
        parts.Update(() =>
        {
            foreach (var part in parts.Parts)
                part.Block("after a run");
        });
        return Frame(ConvertSource, settings, parts, new StudioPreviewPicture(new StudioPreviewViewModel(false, Render), null, list), bar);
    }

    private static StudioFrame Frame(StudioSourceBarViewModel source, object settings, StudioPartStripViewModel parts, StudioPictureViewModel picture, StudioActionBarViewModel bar)
    {
        var frame = new StudioFrame { SourceBar = source, Settings = settings, Sections = Sections(), Parts = parts, Picture = picture, ActionBar = bar };
        BindPicker(frame, source);
        return frame;
    }

    /// <summary>The frame as the open tab of a stand-in for the app's window.</summary>
    /// <param name="details">With the app's details pane open.</param>
    public static FrameworkElement Window(StudioFrame frame, int tab, bool withShell, bool details = false)
    {
        var root = new Grid();
        root.Resources.MergedDictionaries.Add(Resources(withShell));
        root.SetResourceReference(Panel.BackgroundProperty, "WindowBackgroundBrush");
        root.SetResourceReference(TextElement.ForegroundProperty, "TextBrush");
        root.SetResourceReference(TextElement.FontFamilyProperty, "TextFont");
        TextElement.SetFontSize(root, 14);
        root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(Sidebar) });
        root.ColumnDefinitions.Add(new ColumnDefinition());
        root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(details ? DetailsPane : 0) });
        root.RowDefinitions.Add(new RowDefinition());
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(28) });

        var tabs = new TabControl();
        tabs.SetResourceReference(FrameworkElement.StyleProperty, "StudioTabControl");
        foreach (var name in new[] { "Body swap", "Cleanup", "Brows", "Convert", "Skin Builder" })
            tabs.Items.Add(new TabItem { Header = name });
        ((TabItem)tabs.Items[tab]!).Content = frame;
        tabs.SelectedIndex = tab;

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
        page.Children.Add(tabs);

        root.Children.Add(Pane("(sidebar)", "SidebarBackgroundBrush", 0, 0, new Thickness(0)));
        var content = new Border { Child = page, BorderThickness = new Thickness(1, 1, 0, 0) };
        content.SetResourceReference(Border.BorderBrushProperty, "LineBrush");
        Grid.SetColumn(content, 1);
        root.Children.Add(content);
        root.Children.Add(Pane("(details pane)", "WindowBackgroundBrush", 2, 0, new Thickness(1, 1, 0, 0)));
        var status = Pane("(status bar)", "WindowBackgroundBrush", 0, 1, new Thickness(0, 1, 0, 0));
        Grid.SetColumnSpan(status, 3);
        root.Children.Add(status);
        return root;
    }

    private static Border Pane(string text, string background, int column, int row, Thickness line)
    {
        var pane = new Border { BorderThickness = line, Child = new TextBlock { Text = text, Opacity = 0.5, Margin = new Thickness(14, 4, 0, 0) } };
        pane.SetResourceReference(Border.BorderBrushProperty, "LineBrush");
        pane.SetResourceReference(Border.BackgroundProperty, background);
        Grid.SetColumn(pane, column);
        Grid.SetRow(pane, row);
        return pane;
    }

    // ------------------------------ pictures ------------------------------

    private static PreviewFrame Render(PreviewRequest request, CancellationToken cancel)
    {
        if (request.Tile is null)
            return PreviewFrame.Note("No job yet.");
        if (request.Mode == PreviewModes.SeamStrip && request.SeamStrip is null)
            return PreviewFrame.Note("The neck border shows after a run.");
        return new PreviewFrame(Skin(600, 0.12, false), request.Tile.HasAfter ? Skin(600, 0, true) : null, null, TimeSpan.FromMilliseconds(12));
    }

    private static BitmapSource Flat(byte r, byte g, byte b)
    {
        var pixels = Enumerable.Range(0, 64 * 64).SelectMany(_ => new[] { b, g, r, (byte)255 }).ToArray();
        return Frozen(BitmapSource.Create(64, 64, 96, 96, PixelFormats.Bgra32, null, pixels, 64 * 4));
    }

    /// <summary>A made-up skin square: a soft gradient with a little noise.</summary>
    /// <param name="light">The lighter of the two skins.</param>
    public static BitmapSource Skin(int size, double darker, bool light)
    {
        var pixels = new byte[size * size * 4];
        var random = new Random(4);
        (double R, double G, double B) tone = light ? (226, 178, 152) : (214, 158, 128);
        for (var y = 0; y < size; y++)
        {
            for (var x = 0; x < size; x++)
            {
                double dx = (x - size * 0.5) / size, dy = (y - size * 0.42) / size;
                var f = (1 - darker) * (1.02 - 0.35 * (dx * dx + dy * dy)) + (random.NextDouble() - 0.5) * 0.02;
                var i = (y * size + x) * 4;
                pixels[i] = (byte)Math.Clamp(tone.B * f, 0, 255);
                pixels[i + 1] = (byte)Math.Clamp(tone.G * f, 0, 255);
                pixels[i + 2] = (byte)Math.Clamp(tone.R * f, 0, 255);
                pixels[i + 3] = 255;
            }
        }
        return Frozen(BitmapSource.Create(size, size, 96, 96, PixelFormats.Bgra32, null, pixels, size * 4));
    }

    private static BitmapSource Frozen(BitmapSource source)
    {
        source.Freeze();
        return source;
    }

    private static void Save(BitmapSource image, string path)
    {
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(image));
        using var file = File.Create(path);
        encoder.Save(file);
    }

    // ------------------------------ running it ------------------------------

    /// <summary>Runs on an STA thread with a dispatcher; nothing is shown.</summary>
    public static void OnSta(Action test)
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try
            {
                SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(Dispatcher.CurrentDispatcher));
                test();
            }
            catch (Exception e)
            {
                failure = e;
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        Assert.True(thread.Join(TimeSpan.FromMinutes(5)));
        if (failure is not null)
            throw new Xunit.Sdk.XunitException(failure.ToString());
    }

    /// <summary>Runs everything queued on the dispatcher, after <paramref name="task"/>.</summary>
    public static void Pump(Task? task = null)
    {
        if (task is not null)
        {
            var wait = new DispatcherFrame();
            task.ContinueWith(_ => wait.Continue = false, TaskScheduler.Default);
            Dispatcher.PushFrame(wait);
        }
        var drain = new DispatcherFrame();
        Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, () => drain.Continue = false);
        Dispatcher.PushFrame(drain);
    }

    public void Layout(FrameworkElement root, double width, double height)
    {
        for (var pass = 0; pass < 5; pass++)
        {
            root.Measure(new Size(width, height));
            root.Arrange(new Rect(0, 0, width, height));
            root.UpdateLayout();
            Pump(Preview.Pending);
        }
    }

    /// <summary>On the page: it and everything around it is visible and it has a size. (IsVisible needs a window.)</summary>
    public static bool IsShown(FrameworkElement element)
    {
        for (DependencyObject? at = element; at is not null; at = VisualTreeHelper.GetParent(at))
        {
            if (at is UIElement { Visibility: not Visibility.Visible })
                return false;
        }
        return element is { ActualWidth: > 0, ActualHeight: > 0 };
    }

    public static IEnumerable<T> Find<T>(DependencyObject root) where T : DependencyObject
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is T match)
                yield return match;
            foreach (var deeper in Find<T>(child))
                yield return deeper;
        }
    }
}
