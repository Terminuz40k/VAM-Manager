using System.Text;
using VarManager.Textures.Imaging;
using VarManager.Textures.Jobs;

namespace VarManager.Textures.Tests;

/// <summary>
/// T9-4: a run with progress and cancel. A run that doesn't finish, cancelled or failed, leaves no
/// partial outputs; a finished run is the same with or without progress.
/// </summary>
public class JobRunCancelTests : IDisposable
{
    private readonly TempDir _temp = new();

    public void Dispose() => _temp.Dispose();

    /// <summary>A job type for these tests: writes files, then does what the test says.</summary>
    private sealed class StepJob : IJobHandler
    {
        public string Type => "test-steps";

        public IReadOnlyCollection<string>? ParameterNames { get; } = [];

        /// <summary>Runs after the files are written: cancel, throw, or nothing.</summary>
        public Action<JobContext>? After { get; set; }

        /// <summary>Runs between the first and the second file.</summary>
        public Action<JobContext>? Between { get; set; }

        public string Second { get; set; } = "second";

        /// <summary>False: the handler never reports, so only the output writer can see a cancel.</summary>
        public bool Reports { get; set; } = true;

        public void Run(JobContext context)
        {
            if (!Reports)
            {
                context.Output.Write("first", ".txt", Encoding.UTF8.GetBytes("one"));
                Between?.Invoke(context);
                context.Output.Write(Second, ".txt", Encoding.UTF8.GetBytes(Second));
                return;
            }
            context.Report("Step one", 0.25);
            context.Output.Write("first", ".txt", Encoding.UTF8.GetBytes("one"));
            Between?.Invoke(context);
            context.Output.In("sub/deeper").Write(Second, ".txt", Encoding.UTF8.GetBytes(Second));
            context.Report("Step two", 0.75);
            After?.Invoke(context);
        }
    }

    private (JobFile Job, string Output) Arrange(string output = "out/nested/job")
    {
        var input = _temp.File("inputs/in.txt");
        Directory.CreateDirectory(_temp.File("inputs"));
        File.WriteAllText(input, "input");
        var folder = _temp.File(output);
        return (new JobFile { Type = "test-steps", Output = folder, Inputs = [input] }, folder);
    }

    [Fact]
    public void A_cancelled_run_removes_the_files_and_the_folders_it_made()
    {
        var (job, output) = Arrange();
        using var cancel = new CancellationTokenSource();
        var handler = new StepJob { After = c => { cancel.Cancel(); c.Report("after"); } };

        Assert.ThrowsAny<OperationCanceledException>(() =>
            JobRunner.Run(job, _temp.Path, new JobRegistry().Register(handler), null, cancel.Token));

        Assert.False(Directory.Exists(output));
        Assert.False(Directory.Exists(_temp.File("out")));
        Assert.True(File.Exists(_temp.File("inputs/in.txt")));
    }

    [Fact]
    public void Cancel_is_seen_by_the_output_writer_too()
    {
        var (job, output) = Arrange();
        using var cancel = new CancellationTokenSource();
        var handler = new StepJob { Between = _ => cancel.Cancel() };

        Assert.ThrowsAny<OperationCanceledException>(() =>
            JobRunner.Run(job, _temp.Path, new JobRegistry().Register(handler), null, cancel.Token));

        Assert.False(Directory.Exists(_temp.File("out")));
    }

    [Fact]
    public void A_handler_that_never_reports_is_stopped_by_the_writer()
    {
        var (job, _) = Arrange();
        using var cancel = new CancellationTokenSource();
        var handler = new StepJob { Reports = false, Between = _ => cancel.Cancel() };

        Assert.ThrowsAny<OperationCanceledException>(() =>
            JobRunner.Run(job, _temp.Path, new JobRegistry().Register(handler), null, cancel.Token));

        Assert.False(Directory.Exists(_temp.File("out")));
    }

    [Fact]
    public void An_empty_output_folder_that_was_there_survives_a_cancelled_run()
    {
        var (job, output) = Arrange();
        Directory.CreateDirectory(output);
        using var cancel = new CancellationTokenSource();
        var handler = new StepJob { After = c => { cancel.Cancel(); c.Report("after"); } };

        Assert.ThrowsAny<OperationCanceledException>(() =>
            JobRunner.Run(job, _temp.Path, new JobRegistry().Register(handler), null, cancel.Token));

        Assert.True(Directory.Exists(output));
        Assert.Empty(Directory.GetFileSystemEntries(output));
    }

    [Fact]
    public void A_run_cancelled_before_it_starts_writes_nothing()
    {
        var (job, _) = Arrange();
        using var cancel = new CancellationTokenSource();
        cancel.Cancel();

        Assert.ThrowsAny<OperationCanceledException>(() =>
            JobRunner.Run(job, _temp.Path, new JobRegistry().Register(new StepJob()), null, cancel.Token));

        Assert.False(Directory.Exists(_temp.File("out")));
    }

    [Fact]
    public void A_failed_run_removes_what_it_wrote_and_keeps_its_error()
    {
        var (job, _) = Arrange();
        var handler = new StepJob { After = _ => throw new JobException("test-steps: broke after two files") };

        var error = Assert.Throws<JobException>(() => JobRunner.Run(job, _temp.Path, new JobRegistry().Register(handler)));

        Assert.Contains("broke after two files", error.Message);
        Assert.False(Directory.Exists(_temp.File("out")));
    }

    [Fact]
    public void A_failed_run_keeps_a_finished_runs_files_and_folders()
    {
        var (job, output) = Arrange();
        var registry = new JobRegistry();
        var handler = new StepJob();
        registry.Register(handler);
        var finished = JobRunner.Run(job, _temp.Path, registry);
        var before = Directory.GetFiles(output, "*", SearchOption.AllDirectories).Order().ToList();

        // Same first file (identical, not written again), a new second file, then a failure.
        handler.Second = "other";
        handler.After = _ => throw new InvalidOperationException("a bug in a handler");
        Assert.Throws<InvalidOperationException>(() => JobRunner.Run(job, _temp.Path, registry));

        Assert.Equal(before, Directory.GetFiles(output, "*", SearchOption.AllDirectories).Order().ToList());
        Assert.All(finished.Files, f => Assert.True(File.Exists(f.Path)));
    }

    [Fact]
    public void A_cancelled_run_into_an_existing_folder_leaves_the_folder()
    {
        var (job, output) = Arrange();
        Directory.CreateDirectory(output);
        File.WriteAllText(Path.Combine(output, "mine.txt"), "kept");
        using var cancel = new CancellationTokenSource();
        var handler = new StepJob { After = c => { cancel.Cancel(); c.Report("after"); } };

        Assert.ThrowsAny<OperationCanceledException>(() =>
            JobRunner.Run(job, _temp.Path, new JobRegistry().Register(handler), null, cancel.Token));

        Assert.Equal([Path.Combine(output, "mine.txt")], Directory.GetFileSystemEntries(output));
    }

    [Fact]
    public void Progress_names_each_step_in_order()
    {
        var (job, _) = Arrange();
        var steps = new List<JobProgress>();

        JobRunner.Run(job, _temp.Path, new JobRegistry().Register(new StepJob()), new Recorder(steps), CancellationToken.None);

        var texts = steps.Select(s => s.Step).ToList();
        Assert.Equal("Reading the inputs", texts[0]);
        Assert.Equal("Running test-steps", texts[1]);
        Assert.Equal("Step one", texts[2]);
        Assert.Equal(0.25, steps[2].Fraction);
        Assert.StartsWith("Writing first_", texts[3]);
        Assert.StartsWith("Writing second_", texts[4]);
        Assert.Equal("Step two", texts[5]);
        Assert.StartsWith("Writing job_", texts[6]);
    }

    [Fact]
    public void Progress_and_a_token_change_no_byte_of_the_outputs()
    {
        var input = _temp.File("inputs/torsoD.png");
        ImageIO.SavePng(JobTests.Gradient(33, 21, 3), input);
        var job = new JobFile { Type = ResaveJob.TypeName, Output = _temp.File("plain"), Inputs = [input], Seed = 7 };
        var plain = JobRunner.Run(job, _temp.Path);

        job.Output = _temp.File("watched");
        using var cancel = new CancellationTokenSource();
        var watched = JobRunner.Run(job, _temp.Path, null, new Recorder([]), cancel.Token);

        Assert.Equal(plain.Files.Count, watched.Files.Count);
        foreach (var (a, b) in plain.Files.Zip(watched.Files).Where(p => p.First.Path.EndsWith(".png", StringComparison.Ordinal)))
            Assert.Equal(File.ReadAllBytes(a.Path), File.ReadAllBytes(b.Path));
    }

    [Fact]
    public void The_output_roots_run_passes_progress_and_cancel_on()
    {
        var roots = new TextureOutputRoots(_temp.File("staging"));
        var (job, _) = Arrange();
        job.Output = Path.Combine(roots.Staging, "studio", "test", "abc");
        using var cancel = new CancellationTokenSource();
        var handler = new StepJob { After = c => { cancel.Cancel(); c.Report("after"); } };

        Assert.ThrowsAny<OperationCanceledException>(() => roots.Run(job, roots.Staging, new JobRegistry().Register(handler), null, cancel.Token));

        Assert.False(Directory.Exists(roots.Staging));
    }

    private sealed class Recorder(List<JobProgress> steps) : IProgress<JobProgress>
    {
        public void Report(JobProgress value) => steps.Add(value);
    }
}
