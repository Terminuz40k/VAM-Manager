using System.Windows.Input;
using VarManager.App.Mvvm;

namespace VarManager.App.Sections;

/// <summary>
/// One of the Library's summary cards under the page header (U2-2): an icon, a number and a short caption.
/// A clickable card filters the list; the card whose filter is on shows as selected.
/// </summary>
public sealed class SummaryCardViewModel : ObservableObject
{
    /// <summary>The colour the icon takes, from the theme: the accent, neutral, healthy green or needs-review amber.</summary>
    public const string AccentTone = "accent";
    public const string NeutralTone = "neutral";
    public const string HealthyTone = "healthy";
    public const string ReviewTone = "review";

    private string _value = "0";
    private string _toolTip = "";
    private bool _isActive;

    public SummaryCardViewModel(string key, string caption, string glyph, string tone, ICommand? command = null)
    {
        Key = key;
        Caption = caption;
        Glyph = glyph;
        Tone = tone;
        Command = command;
    }

    public string Key { get; }

    public string Caption { get; }

    /// <summary>Icon glyph from Segoe Fluent Icons.</summary>
    public string Glyph { get; }

    public string Tone { get; }

    /// <summary>Clicking filters the list; null for a card that only shows a number.</summary>
    public ICommand? Command { get; }

    public bool IsClickable => Command is not null;

    /// <summary>The number, formatted: "6,214" or "412 GB".</summary>
    public string Value
    {
        get => _value;
        set
        {
            if (SetProperty(ref _value, value))
                OnPropertyChanged(nameof(AutomationName));
        }
    }

    public string ToolTip
    {
        get => _toolTip;
        set => SetProperty(ref _toolTip, value);
    }

    /// <summary>Its filter is the one on (Total packages while no card filter is).</summary>
    public bool IsActive
    {
        get => _isActive;
        set => SetProperty(ref _isActive, value);
    }

    /// <summary>"Needs review: 12", for screen readers.</summary>
    public string AutomationName => $"{Caption}: {Value}";
}
