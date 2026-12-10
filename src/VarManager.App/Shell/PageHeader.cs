using System.Globalization;
using System.Windows;
using System.Windows.Controls;

namespace VarManager.App.Shell;

/// <summary>
/// The header on top of every main screen (U2-2): a small label (the sidebar area), the screen's title,
/// a one-line description, and the screen's main buttons at the top right. Drawn by the PageHeader
/// style in Themes/Shell.xaml; the shell shows one for whichever section is open.
/// </summary>
public sealed class PageHeader : Control
{
    public static readonly DependencyProperty LabelProperty = DependencyProperty.Register(
        nameof(Label), typeof(string), typeof(PageHeader), new PropertyMetadata("", (d, e) =>
            d.SetValue(LabelTextPropertyKey, ((string?)e.NewValue ?? "").ToUpper(CultureInfo.CurrentCulture))));

    private static readonly DependencyPropertyKey LabelTextPropertyKey = DependencyProperty.RegisterReadOnly(
        nameof(LabelText), typeof(string), typeof(PageHeader), new PropertyMetadata(""));

    public static readonly DependencyProperty LabelTextProperty = LabelTextPropertyKey.DependencyProperty;

    public static readonly DependencyProperty TitleProperty = DependencyProperty.Register(
        nameof(Title), typeof(string), typeof(PageHeader), new PropertyMetadata(""));

    public static readonly DependencyProperty DescriptionProperty = DependencyProperty.Register(
        nameof(Description), typeof(string), typeof(PageHeader), new PropertyMetadata(""));

    public static readonly DependencyProperty ActionsProperty = DependencyProperty.Register(
        nameof(Actions), typeof(object), typeof(PageHeader), new PropertyMetadata(null));

    static PageHeader()
    {
        FocusableProperty.OverrideMetadata(typeof(PageHeader), new FrameworkPropertyMetadata(false));
    }

    /// <summary>The sidebar area the screen sits in, such as "Var Management".</summary>
    public string Label
    {
        get => (string)GetValue(LabelProperty);
        set => SetValue(LabelProperty, value);
    }

    /// <summary>The label as drawn: in capitals.</summary>
    public string LabelText => (string)GetValue(LabelTextProperty);

    public string Title
    {
        get => (string)GetValue(TitleProperty);
        set => SetValue(TitleProperty, value);
    }

    /// <summary>One line: what the screen is for. Trimmed when the window is narrow; the tooltip has all of it.</summary>
    public string Description
    {
        get => (string)GetValue(DescriptionProperty);
        set => SetValue(DescriptionProperty, value);
    }

    /// <summary>The screen's main buttons, at the top right.</summary>
    public object? Actions
    {
        get => GetValue(ActionsProperty);
        set => SetValue(ActionsProperty, value);
    }
}

/// <summary>
/// Lays out the page header (U2-2): the text on the left and the buttons on the right while the text keeps
/// at least <see cref="MinTextWidth"/>; on a narrower screen the buttons go under the text, so the title
/// never shrinks to an ellipsis. Takes exactly two children: the text, then the buttons.
/// </summary>
public sealed class PageHeaderPanel : Panel
{
    public static readonly DependencyProperty MinTextWidthProperty = DependencyProperty.Register(
        nameof(MinTextWidth), typeof(double), typeof(PageHeaderPanel), new FrameworkPropertyMetadata(280.0, FrameworkPropertyMetadataOptions.AffectsMeasure));

    /// <summary>The gap between the text and the buttons beside it.</summary>
    public static readonly DependencyProperty SpacingProperty = DependencyProperty.Register(
        nameof(Spacing), typeof(double), typeof(PageHeaderPanel), new FrameworkPropertyMetadata(16.0, FrameworkPropertyMetadataOptions.AffectsMeasure));

    /// <summary>The gap between the text and the buttons under it.</summary>
    public static readonly DependencyProperty StackedSpacingProperty = DependencyProperty.Register(
        nameof(StackedSpacing), typeof(double), typeof(PageHeaderPanel), new FrameworkPropertyMetadata(8.0, FrameworkPropertyMetadataOptions.AffectsMeasure));

    public double MinTextWidth
    {
        get => (double)GetValue(MinTextWidthProperty);
        set => SetValue(MinTextWidthProperty, value);
    }

    public double Spacing
    {
        get => (double)GetValue(SpacingProperty);
        set => SetValue(SpacingProperty, value);
    }

    public double StackedSpacing
    {
        get => (double)GetValue(StackedSpacingProperty);
        set => SetValue(StackedSpacingProperty, value);
    }

    /// <summary>True while the buttons sit under the text.</summary>
    public bool IsStacked => _stacked;

    private bool _stacked;

    protected override Size MeasureOverride(Size available)
    {
        if (InternalChildren.Count < 2)
        {
            foreach (UIElement child in InternalChildren)
                child.Measure(available);
            return InternalChildren.Count == 0 ? default : InternalChildren[0].DesiredSize;
        }
        var text = InternalChildren[0];
        var actions = InternalChildren[1];
        actions.Measure(new Size(double.PositiveInfinity, available.Height));
        var actionsSize = actions.DesiredSize;
        var hasActions = actionsSize.Width > 0;
        var beside = hasActions ? actionsSize.Width + Spacing : 0;
        _stacked = hasActions && !double.IsInfinity(available.Width) && available.Width - beside < MinTextWidth;
        if (_stacked)
        {
            text.Measure(new Size(available.Width, double.PositiveInfinity));
            return new Size(Math.Max(text.DesiredSize.Width, actionsSize.Width), text.DesiredSize.Height + StackedSpacing + actionsSize.Height);
        }
        text.Measure(new Size(Math.Max(0, available.Width - beside), available.Height));
        return new Size(text.DesiredSize.Width + beside, Math.Max(text.DesiredSize.Height, actionsSize.Height));
    }

    protected override Size ArrangeOverride(Size final)
    {
        if (InternalChildren.Count < 2)
        {
            foreach (UIElement child in InternalChildren)
                child.Arrange(new Rect(final));
            return final;
        }
        var text = InternalChildren[0];
        var actions = InternalChildren[1];
        var actionsSize = actions.DesiredSize;
        if (_stacked)
        {
            text.Arrange(new Rect(0, 0, final.Width, text.DesiredSize.Height));
            actions.Arrange(new Rect(0, text.DesiredSize.Height + StackedSpacing, Math.Min(actionsSize.Width, final.Width), actionsSize.Height));
        }
        else
        {
            var textWidth = Math.Max(0, final.Width - actionsSize.Width - (actionsSize.Width > 0 ? Spacing : 0));
            text.Arrange(new Rect(0, 0, textWidth, final.Height));
            // The buttons sit level with the middle of the text block, at the right edge.
            actions.Arrange(new Rect(final.Width - actionsSize.Width, Math.Max(0, (final.Height - actionsSize.Height) / 2), actionsSize.Width, actionsSize.Height));
        }
        return final;
    }
}

/// <summary>
/// Picks the page header's buttons for a section (U2-2): the DataTemplate keyed "HeaderActions.&lt;section key&gt;"
/// in the window's resources, or nothing for a screen without header buttons.
/// </summary>
public sealed class HeaderActionsTemplateSelector : DataTemplateSelector
{
    public const string KeyPrefix = "HeaderActions.";

    /// <summary>Draws nothing; without it the presenter would show the section's type name.</summary>
    private static readonly DataTemplate Nothing = new();

    public override DataTemplate SelectTemplate(object? item, DependencyObject container) =>
        item is SectionViewModel section && container is FrameworkElement element
            && element.TryFindResource(KeyPrefix + section.Key) is DataTemplate template
            ? template
            : Nothing;
}
