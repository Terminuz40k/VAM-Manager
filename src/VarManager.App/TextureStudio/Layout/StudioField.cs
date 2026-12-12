using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Controls;

namespace VarManager.App.TextureStudio.Layout;

/// <summary>
/// One setting (U3-1): its label above, the value on the right ("70%"), the control, and a line of help.
/// The label is also the control's name for screen readers, unless it has one of its own.
/// </summary>
public sealed class StudioField : HeaderedContentControl
{
    public static readonly DependencyProperty ValueProperty = DependencyProperty.Register(
        nameof(Value), typeof(string), typeof(StudioField), new PropertyMetadata(null));

    public static readonly DependencyProperty HintProperty = DependencyProperty.Register(
        nameof(Hint), typeof(string), typeof(StudioField), new PropertyMetadata(null));

    static StudioField()
    {
        FocusableProperty.OverrideMetadata(typeof(StudioField), new FrameworkPropertyMetadata(false));
    }

    public string? Value { get => (string?)GetValue(ValueProperty); set => SetValue(ValueProperty, value); }

    public string? Hint { get => (string?)GetValue(HintProperty); set => SetValue(HintProperty, value); }

    protected override void OnHeaderChanged(object oldHeader, object newHeader)
    {
        base.OnHeaderChanged(oldHeader, newHeader);
        NameContent(oldHeader as string);
    }

    protected override void OnContentChanged(object oldContent, object newContent)
    {
        base.OnContentChanged(oldContent, newContent);
        NameContent(null);
    }

    private void NameContent(string? previous)
    {
        if (Content is not FrameworkElement element || Header is not string header)
            return;
        var name = AutomationProperties.GetName(element);
        if (name.Length == 0 || name == previous)
            AutomationProperties.SetName(element, header);
    }
}

/// <summary>
/// A closed section under the settings (U3-1): "Map files", "Earlier runs", "Technical details". Click, Enter
/// or Space opens it; <see cref="Summary"/> is what it holds, on the right ("all from the look", "3").
/// </summary>
public sealed class StudioFold : Expander
{
    public static readonly DependencyProperty SummaryProperty = DependencyProperty.Register(
        nameof(Summary), typeof(string), typeof(StudioFold), new PropertyMetadata(null));

    public string? Summary { get => (string?)GetValue(SummaryProperty); set => SetValue(SummaryProperty, value); }
}

/// <summary>A text block that tells screen readers when its text changes (the bottom bar's status).</summary>
public sealed class StudioLiveText : TextBlock
{
    static StudioLiveText()
    {
        TextProperty.OverrideMetadata(typeof(StudioLiveText), new FrameworkPropertyMetadata("", OnTextChanged));
    }

    public StudioLiveText()
    {
        AutomationProperties.SetLiveSetting(this, AutomationLiveSetting.Polite);
    }

    private static void OnTextChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (AutomationPeer.ListenerExists(AutomationEvents.LiveRegionChanged))
            UIElementAutomationPeer.CreatePeerForElement((UIElement)d)?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
    }
}
