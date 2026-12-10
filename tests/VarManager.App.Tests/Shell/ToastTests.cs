using VarManager.App.Mvvm;
using VarManager.App.Sections;
using VarManager.App.Shell;
using VarManager.Core.Files;
using VarManager.Core.Logging;
using VarManager.Core.Pending;
using VarManager.Core.Settings;
using VarManager.Fixtures;

namespace VarManager.App.Tests.Shell;

/// <summary>
/// U2-5: every screen's notice is shown as one toast at the bottom right. A plain notice hides itself after a few
/// seconds; one with a button (Apply, Open Pending, its own action) or an error stays until closed.
/// </summary>
public sealed class ToastTests : IDisposable
{
    private readonly TempDirectory _temp = new();
    private readonly FakeTimers _timers = new();

    public void Dispose() => _temp.Dispose();

    [Fact]
    public void A_plain_notice_shows_and_hides_itself_after_a_few_seconds()
    {
        var section = new TestSection("a");
        var toast = new ToastViewModel(_timers.Start) { Section = section };

        section.Say("Tagged 3 packages.");

        Assert.True(toast.IsVisible);
        Assert.False(toast.IsSticky);
        var timer = Assert.Single(_timers.Running);
        Assert.Equal(ToastViewModel.AutoHideAfter, timer.After);
        Assert.InRange(ToastViewModel.AutoHideAfter.TotalSeconds, 3, 10);

        timer.Elapse();

        Assert.False(section.HasNotice);
        Assert.False(toast.IsVisible);
    }

    [Fact]
    public void A_new_notice_starts_the_time_over()
    {
        var section = new TestSection("a");
        var toast = new ToastViewModel(_timers.Start) { Section = section };
        section.Say("First.");
        var first = Assert.Single(_timers.Running);

        section.Say("First.");

        Assert.True(first.Stopped);
        Assert.Single(_timers.Running);
        Assert.True(toast.IsTimerRunning);
    }

    [Fact]
    public void An_error_stays_until_closed()
    {
        var section = new TestSection("a");
        var toast = new ToastViewModel(_timers.Start) { Section = section };

        section.ShowNotice("user.json couldn't be saved: disk full", isError: true);

        Assert.True(section.NoticeIsError);
        Assert.True(toast.IsSticky);
        Assert.Empty(_timers.Running);

        section.DismissNoticeCommand.Execute(null);

        Assert.False(toast.IsVisible);
    }

    [Fact]
    public void A_notice_marked_as_an_error_stays_whatever_it_says()
    {
        var section = new TestSection("a");
        var toast = new ToastViewModel(_timers.Start) { Section = section };

        section.ShowNotice("Something happened.", isError: true);

        Assert.True(toast.IsSticky);
        Assert.Empty(_timers.Running);
    }

    [Fact]
    public void A_notice_with_its_own_button_stays()
    {
        var section = new TestSection("a");
        var toast = new ToastViewModel(_timers.Start) { Section = section };
        var clicked = false;

        section.ShowNotice("Choose an Inbox folder.", new NoticeAction("Open Settings", new RelayCommand(() => clicked = true)));

        Assert.True(section.HasNoticeAction);
        Assert.True(toast.IsSticky);
        Assert.Empty(_timers.Running);
        section.NoticeAction!.Command.Execute(null);
        Assert.True(clicked);

        section.DismissNotice();

        Assert.False(section.HasNoticeAction);
    }

    [Fact]
    public void The_staged_notice_keeps_its_Apply_button_and_stays()
    {
        var (queue, pending, file) = Queue();
        var section = new TestSection("a") { QuickApply = new QuickApplyViewModel(queue, pending) };
        var toast = new ToastViewModel(_timers.Start) { Section = section };
        queue.Stage("Archive", "a", [PendingStep.Copy(file, _temp.Combine("Archive", "a.var"))]);

        section.Say("Staged 1 package to archive.");

        Assert.True(toast.ShowsApply);
        Assert.Equal("Apply", section.QuickApply!.ButtonText);
        Assert.True(section.ApplyNowCommand.CanExecute(null));
        Assert.True(toast.IsSticky);
        Assert.Empty(_timers.Running);
    }

    [Fact]
    public void Once_the_queue_is_empty_a_notice_without_buttons_hides_itself()
    {
        var (queue, pending, file) = Queue();
        var section = new TestSection("a") { QuickApply = new QuickApplyViewModel(queue, pending) };
        var toast = new ToastViewModel(_timers.Start) { Section = section };
        var entry = queue.Stage("Archive", "a", [PendingStep.Copy(file, _temp.Combine("Archive", "a.var"))]);
        section.Say("Staged 1 package to archive.");
        Assert.Empty(_timers.Running);

        queue.Remove(entry.Id);

        Assert.False(toast.ShowsApply);
        Assert.False(toast.IsSticky);
        Assert.Single(_timers.Running);
    }

    [Fact]
    public async Task Apply_from_the_toast_says_how_it_went_and_a_problem_stays()
    {
        var (queue, pending, file) = Queue();
        var section = new TestSection("a") { QuickApply = new QuickApplyViewModel(queue, pending) };
        var toast = new ToastViewModel(_timers.Start) { Section = section };
        // A copy onto a file that is already there fails: files are never overwritten.
        var taken = _temp.Combine("Taken.var");
        File.WriteAllText(taken, "x");
        queue.Stage("Copy", "a", [PendingStep.Copy(file, taken)]);
        section.Say("Staged.");

        await section.ApplyNowAsync();

        Assert.Contains("see the Pending screen", section.Notice);
        Assert.True(section.NoticeIsError);
        Assert.True(toast.IsSticky);
    }

    [Fact]
    public void Hovering_holds_a_plain_notice_until_the_mouse_leaves()
    {
        var section = new TestSection("a");
        var toast = new ToastViewModel(_timers.Start) { Section = section };
        section.Say("Tagged 3 packages.");
        toast.IsHovered = true;

        _timers.Running.Single().Elapse();

        Assert.True(section.HasNotice);

        toast.IsHovered = false;
        var grace = _timers.Running.Single();

        Assert.Equal(ToastViewModel.HideAfterHover, grace.After);
        Assert.True(ToastViewModel.HideAfterHover < ToastViewModel.AutoHideAfter);
        Assert.True(section.HasNotice);

        grace.Elapse();

        Assert.False(section.HasNotice);
    }

    [Fact]
    public void The_toast_follows_the_open_screen()
    {
        var a = new TestSection("a");
        var b = new TestSection("b");
        var shell = new ShellViewModel([a, b], new UiState { LastSection = "a" }, "");
        a.Say("On a.");

        Assert.Same(a, shell.Toast.Section);
        Assert.True(shell.Toast.IsVisible);

        shell.SelectedSection = b;

        Assert.Same(b, shell.Toast.Section);
        Assert.False(shell.Toast.IsVisible);
        Assert.True(a.HasNotice);
    }

    [Fact]
    public void Leaving_a_screen_stops_its_timer()
    {
        var a = new TestSection("a");
        var b = new TestSection("b");
        var toast = new ToastViewModel(_timers.Start) { Section = a };
        a.Say("On a.");
        var timer = _timers.Running.Single();

        toast.Section = b;

        Assert.True(timer.Stopped);
        Assert.False(toast.IsTimerRunning);
    }

    [Theory]
    [InlineData("Tagged Kestrel.ErrorFix.2 as favourite.")]
    [InlineData("Staged the undo of 3 changes; 1 can't be undone (it went to the Recycle Bin).")]
    [InlineData("Applied: 3 copies, 0 failed")]
    public void Only_a_notice_marked_as_an_error_counts_as_one(string text)
    {
        var section = new TestSection("a");
        var toast = new ToastViewModel(_timers.Start) { Section = section };

        section.Say(text);

        Assert.False(section.NoticeIsError);
        Assert.False(toast.IsSticky);
        Assert.Single(_timers.Running);
    }

    [Fact]
    public void The_screens_mark_their_failures_as_errors()
    {
        // The notices that report a failure say so explicitly; the toast doesn't guess from the wording.
        var sections = Path.Combine(RepoRoot(), "src", "VarManager.App", "Sections");
        foreach (var file in Directory.GetFiles(sections, "*SectionViewModel.cs"))
        {
            foreach (var line in File.ReadAllLines(file).Where(l => l.Contains("couldn't", StringComparison.Ordinal) && l.Contains("Notice", StringComparison.Ordinal)))
            {
                if (line.TrimStart().StartsWith("//", StringComparison.Ordinal) || line.Contains("UndoNotice", StringComparison.Ordinal))
                    continue;
                Assert.True(line.Contains("isError: true", StringComparison.Ordinal), $"{Path.GetFileName(file)}: {line.Trim()}");
            }
        }
    }

    [Fact]
    public void Every_screen_notice_is_one_toast_in_the_main_window_and_no_screen_draws_its_own()
    {
        var app = Path.Combine(RepoRoot(), "src", "VarManager.App");
        var window = File.ReadAllText(Path.Combine(app, "MainWindow.xaml"));
        Assert.Contains("DataContext=\"{Binding Toast}\"", window);
        Assert.Contains("Command=\"{Binding Section.ApplyNowCommand}\"", window);
        Assert.Contains("Command=\"{Binding Section.OpenPendingCommand}\"", window);
        Assert.Contains("Command=\"{Binding Section.DismissNoticeCommand}\"", window);
        Assert.Contains("Command=\"{Binding Section.NoticeAction.Command}\"", window);
        // The toast sits in the content row, so it never covers the status bar under it.
        var toast = window[window.IndexOf("x:Name=\"Toast\"", StringComparison.Ordinal)..];
        Assert.StartsWith("x:Name=\"Toast\" Grid.Row=\"0\"", toast);
        foreach (var file in Directory.GetFiles(Path.Combine(app, "Sections"), "*.xaml"))
        {
            var text = File.ReadAllText(file);
            Assert.DoesNotContain("Binding HasNotice", text);
            Assert.DoesNotContain("ApplyNowCommand", text);
        }
    }

    private (PendingQueue Queue, PendingSectionViewModel Pending, string File) Queue()
    {
        var data = _temp.Combine("VarManagerData");
        var addon = Directory.CreateDirectory(_temp.Combine("VaM", "AddonPackages")).FullName;
        var fileOps = new LoggingFileOps(new FileOps(() => new FileOpsLocations(addon, null), new NoVam(), new NoRecycleBin()), new ActionLog(data));
        var queue = new PendingQueue(data, fileOps, new NoVam(), () => new QueueLocations(addon, null, null));
        var file = Path.Combine(addon, "a.var");
        File.WriteAllText(file, "a");
        return (queue, new PendingSectionViewModel(queue), file);
    }

    private static string RepoRoot()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            if (File.Exists(Path.Combine(dir.FullName, "VarManager.slnx")))
                return dir.FullName;
        }
        throw new InvalidOperationException("repo root not found");
    }

    private sealed class TestSection(string key) : SectionViewModel(key, key, "")
    {
        public void Say(string text) => Notice = text;
    }

    private sealed class FakeTimers
    {
        public List<FakeTimer> All { get; } = [];

        public IEnumerable<FakeTimer> Running => All.Where(t => !t.Stopped && !t.Fired);

        public IDisposable Start(TimeSpan after, Action elapsed)
        {
            var timer = new FakeTimer(after, elapsed);
            All.Add(timer);
            return timer;
        }
    }

    private sealed class FakeTimer(TimeSpan after, Action elapsed) : IDisposable
    {
        public TimeSpan After { get; } = after;

        public bool Stopped { get; private set; }

        public bool Fired { get; private set; }

        public void Elapse()
        {
            Fired = true;
            elapsed();
        }

        public void Dispose() => Stopped = true;
    }

    private sealed class NoVam : IVamProcessDetector
    {
        public bool IsVamRunning() => false;
    }

    private sealed class NoRecycleBin : IRecycleBin
    {
        public void Send(string path) => throw new InvalidOperationException("Never deletes.");
    }
}
