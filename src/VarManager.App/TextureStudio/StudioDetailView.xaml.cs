using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;

namespace VarManager.App.TextureStudio;

/// <summary>The Texture Studio's detail pane (T9-8): the tab's guide, and below it the tab's own detail; <see cref="StudioDetailViewModel"/>.</summary>
public partial class StudioDetailView : UserControl
{
    public StudioDetailView()
    {
        InitializeComponent();
    }
}

/// <summary>Fills a TextBlock with a guide block's text: bold spans (control labels) as semibold runs in the primary text colour.</summary>
public static class GuideText
{
    public static readonly DependencyProperty SpansProperty = DependencyProperty.RegisterAttached(
        "Spans", typeof(IReadOnlyList<GuideSpan>), typeof(GuideText), new PropertyMetadata(null, OnSpansChanged));

    public static IReadOnlyList<GuideSpan>? GetSpans(DependencyObject element) => (IReadOnlyList<GuideSpan>?)element.GetValue(SpansProperty);

    public static void SetSpans(DependencyObject element, IReadOnlyList<GuideSpan>? value) => element.SetValue(SpansProperty, value);

    private static void OnSpansChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not TextBlock text)
            return;
        text.Inlines.Clear();
        if (e.NewValue is not IReadOnlyList<GuideSpan> spans)
            return;
        foreach (var span in spans)
        {
            var run = new Run(span.Text);
            if (span.IsBold)
            {
                run.FontWeight = FontWeights.SemiBold;
                run.SetResourceReference(TextElement.ForegroundProperty, "TextFillColorPrimaryBrush");
            }
            text.Inlines.Add(run);
        }
    }
}
