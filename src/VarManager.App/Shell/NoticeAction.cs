using System.Windows.Input;

namespace VarManager.App.Shell;

/// <summary>U2-5: a button a notice offers, for example "Open Settings" when a drop needs an Inbox folder.</summary>
public sealed record NoticeAction(string Label, ICommand Command, string? ToolTip = null);
