using System.Text;
using VarManager.App.TextureStudio;
using VarManager.App.TextureStudio.Layout;
using VarManager.App.Tests.TextureStudio.Layout;
using VarManager.Textures.Jobs;

namespace VarManager.App.Tests.TextureStudio.Tabs;

/// <summary>
/// U3-2: stands in for a job type (registered under the real type's name, so the tab's job runs it): writes a file, then
/// finishes, waits for a gate, waits to be cancelled or fails, as the test says. The tab layout tests need a run they control.
/// </summary>
internal sealed class FakeJob(string type) : IJobHandler
{
    public string Type => type;

    public ManualResetEventSlim Wrote { get; } = new();

    /// <summary>"finish", "gate" (until <see cref="Release"/>), "wait" (until cancelled), "fail".</summary>
    public string Then { get; set; } = "finish";

    public ManualResetEventSlim Release { get; } = new();

    public void Run(JobContext context)
    {
        context.Report("First step", 0.5);
        context.Output.Write("body-swap_torso_D", ".png", Encoding.UTF8.GetBytes("not a real png"));
        Wrote.Set();
        switch (Then)
        {
            case "wait":
                for (var i = 0; i < 3000; i++)
                {
                    context.Report("Working");
                    Thread.Sleep(10);
                }
                throw new InvalidOperationException("the test was never cancelled");
            case "gate":
                Release.Wait(TimeSpan.FromSeconds(30));
                break;
            case "fail":
                throw new JobException($"{type}: the second tile is damaged");
        }
        context.Output.Write("check_sheet", ".png", Encoding.UTF8.GetBytes("sheet"));
    }
}

internal static class TabTestExtensions
{
    public static readonly TimeSpan Limit = TimeSpan.FromSeconds(60);

    /// <summary>Waits for a flag while the dispatcher keeps running (the tab's UI updates are posted to it).</summary>
    public static void PumpUntil(Func<bool> condition)
    {
        var until = DateTime.UtcNow + Limit;
        while (!condition())
        {
            Assert.True(DateTime.UtcNow < until, "gave up waiting");
            StudioStage.Pump(Task.Delay(10));
        }
    }

    public static void Finish(this Task run)
    {
        StudioStage.Pump(run.WaitAsync(Limit));
        StudioStage.Pump();
    }
}
