using System.Collections.ObjectModel;
using System.IO;
using System.Windows.Input;
using VarManager.App.Mvvm;
using VarManager.Core.Bridge;

namespace VarManager.App.Sections;

/// <summary>
/// Requests from the VaM plugin (D13-2), shown on the Pending screen for confirmation. Accepting a
/// file action stages it in the pending queue like any other; a tag, favorite or rating change
/// applies at once. Accepted or dismissed, a request is recorded in queue-done.json and never
/// shown or run again.
/// </summary>
public sealed class PluginRequestsViewModel : ObservableObject
{
    private readonly Func<BridgeQueue?> _queue;
    private readonly Func<PluginAction, Task<(string Outcome, string Message)>> _accept;
    private string? _status;
    private string? _problem;

    /// <param name="queue">The bridge queue for the current VaM folder; null when none is set.</param>
    /// <param name="accept">Carries out a request; returns its outcome (staged, applied, failed) and what happened.</param>
    public PluginRequestsViewModel(Func<BridgeQueue?> queue, Func<PluginAction, Task<(string Outcome, string Message)>> accept)
    {
        _queue = queue;
        _accept = accept;
        Items.CollectionChanged += (_, _) =>
        {
            OnPropertyChanged(nameof(HasItems));
            OnPropertyChanged(nameof(Header));
        };
    }

    public ObservableCollection<PluginRequestViewModel> Items { get; } = [];

    public bool HasItems => Items.Count > 0;

    /// <summary>"The VaM plugin asks for 3 changes".</summary>
    public string Header => Items.Count == 1 ? "The VaM plugin asks for 1 change" : $"The VaM plugin asks for {Items.Count:N0} changes";

    /// <summary>What the last accept or dismiss did.</summary>
    public string? Status
    {
        get => _status;
        private set => SetProperty(ref _status, value);
    }

    /// <summary>Why the plugin's queue couldn't be read, if it couldn't.</summary>
    public string? Problem
    {
        get => _problem;
        private set => SetProperty(ref _problem, value);
    }

    /// <summary>Reads the plugin's queue again (on start and Refresh, never by watching the folder).</summary>
    public async Task ReloadAsync()
    {
        var queue = _queue();
        if (queue is null)
        {
            Items.Clear();
            return;
        }
        var actions = await Task.Run(queue.ReadPending);
        Problem = queue.Problem;
        Items.Clear();
        foreach (var action in actions)
            Items.Add(new PluginRequestViewModel(action, this));
    }

    internal async Task AcceptAsync(PluginRequestViewModel item)
    {
        if (!item.CanAccept || _queue() is not { } queue)
            return;
        var (outcome, message) = await _accept(item.Action);
        Record(queue, item, outcome, message);
    }

    internal void Dismiss(PluginRequestViewModel item)
    {
        if (_queue() is { } queue)
            Record(queue, item, BridgeQueue.Dismissed, "Dismissed.");
    }

    private void Record(BridgeQueue queue, PluginRequestViewModel item, string outcome, string message)
    {
        try
        {
            queue.MarkDone(item.Action.Id, outcome, message);
            Items.Remove(item);
            Status = $"{item.Text}: {message}";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Status = $"queue-done.json couldn't be saved, so the request stays: {ex.Message}";
        }
    }
}

/// <summary>One request from the plugin, in words, with Accept and Dismiss.</summary>
public sealed class PluginRequestViewModel
{
    public PluginRequestViewModel(PluginAction action, PluginRequestsViewModel owner)
    {
        Action = action;
        CanAccept = Describe(action) is not null && (action.Type != PluginActionTypes.Strip || action.Dependencies.Count > 0);
        Text = Describe(action) ?? $"Unknown request \"{action.Type}\" for {action.Package}";
        Note = action.Type == PluginActionTypes.Strip
            ? action.Dependencies.Count == 0 ? "It names no dependencies to strip; dismiss it." : "Accepting stages the strip; your strip settings apply."
            : null;
        AcceptCommand = new RelayCommand(() => _ = owner.AcceptAsync(this), () => CanAccept);
        DismissCommand = new RelayCommand(() => owner.Dismiss(this));
    }

    public PluginAction Action { get; }

    public string Text { get; }

    public string? Note { get; }

    public bool CanAccept { get; }

    public ICommand AcceptCommand { get; }

    public ICommand DismissCommand { get; }

    private static string? Describe(PluginAction a) => a.Type switch
    {
        PluginActionTypes.Debloat => $"De-bloat {a.Package}",
        PluginActionTypes.RestoreFromArchive => $"Restore {a.Package} from the archive",
        PluginActionTypes.Strip => $"Strip {string.Join(", ", a.Dependencies)} from {a.Package}",
        PluginActionTypes.AddTag => $"Tag {a.Package} \"{a.Tag}\"",
        PluginActionTypes.RemoveTag => $"Remove the tag \"{a.Tag}\" from {a.Package}",
        PluginActionTypes.Favorite => a.Favorite == false ? $"Remove {a.Package} from favorites" : $"Mark {a.Package} as a favorite",
        PluginActionTypes.Rating => a.Rating is null or 0 ? $"Clear the rating of {a.Package}" : $"Rate {a.Package} {a.Rating} of 5",
        _ => null,
    };
}
