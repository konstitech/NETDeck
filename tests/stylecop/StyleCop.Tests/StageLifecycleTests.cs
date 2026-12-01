using System.Diagnostics;
using konstitech.DotNetDeck.StyleCop.StageHost;

namespace konstitech.DotNetDeck.StyleCop.Tests;

public class StageLifecycleTests
{
    [Test]
    [Arguments("blocking", false)]
    [Arguments("blocking", true)]
    [Arguments("closed-output", false)]
    [Arguments("closed-output", true)]
    [Arguments("inherited-pipe", false)]
    [Arguments("inherited-pipe", true)]
    public async Task InterruptionReapsStage(string scenario, bool cancel, CancellationToken cancellationToken)
    {
        using var workspace = ProbeWorkspace.Create(Path.GetTempPath(), "stylecop-lifecycle-");
        var directory = workspace.Path;
        using var caller = new CancellationTokenSource();
        using var deadline = new CancellationTokenSource();
        using var watchdog = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        watchdog.CancelAfter(TimeSpan.FromSeconds(10));
        var observation = new StageObservation();
        var script = scenario switch
        {
            "blocking" => "printf 'READY\\n'; IFS= read -r line; : > followed",
            "closed-output" => "printf 'READY\\n'; exec 1>&- 2>&-; IFS= read -r line; : > followed",
            "inherited-pipe" => "exec 3<&0; (IFS= read -r line <&3) & echo $! > descendant.pid; printf 'READY\\n'",
            _ => throw new ArgumentOutOfRangeException(nameof(scenario)),
        };
        var command = Shell(directory, script);
        var running = StageRunner.Run(command, new StageInterruption(caller.Token, deadline.Token), observation);
        try
        {
            await observation.ProbeReady.Task.WaitAsync(watchdog.Token);
            var group = await observation.GroupReady.Task.WaitAsync(watchdog.Token);
            if (scenario == "closed-output")
            {
                await observation.OutputClosed.Task.WaitAsync(watchdog.Token);
                await Assert.That(observation.CommandExited.Task.IsCompleted).IsFalse();
            }
            else if (scenario == "inherited-pipe")
            {
                await observation.CommandExited.Task.WaitAsync(watchdog.Token);
                await Assert.That(observation.OutputClosed.Task.IsCompleted).IsFalse();
                var descendant = int.Parse(File.ReadAllText(Path.Combine(directory, "descendant.pid")));
                await Assert.That(PosixProcessGroup.IsGroupMember(descendant, group)).IsTrue();
            }

            await Assert.That(running.IsCompleted).IsFalse();
            if (cancel) caller.Cancel(); else deadline.Cancel();
            var result = await running.WaitAsync(watchdog.Token);
            await Assert.That(result.Outcome).IsEqualTo(cancel ? StageOutcome.Cancelled : StageOutcome.TimedOut);
            await Assert.That(result.ExitCode).IsNull();
            await Assert.That(result.Output.StandardOutput).IsEqualTo("READY\n");
            await Assert.That(result.Output.StandardError).IsEmpty();
            await Assert.That(observation.OutputClosed.Task.IsCompletedSuccessfully).IsTrue();
            await Assert.That(File.Exists(Path.Combine(directory, "followed"))).IsFalse();
            await Assert.That(PosixProcessGroup.IsGroupMember(group, group)).IsFalse();
            Console.WriteLine($"{scenario}: {(cancel ? "cancelled" : "timed_out")} exit=none");
        }
        finally
        {
            caller.Cancel();
            deadline.Cancel();
            await running.WaitAsync(TimeSpan.FromSeconds(6));
        }
    }

    [Test]
    public async Task ReportsExitAndCapturesBothStreams(CancellationToken cancellationToken)
    {
        using var workspace = ProbeWorkspace.Create(Path.GetTempPath(), "stylecop-exit-");
        var result = await StageRunner.Run(Shell(workspace.Path, "printf 'out\\n'; printf 'err\\n' >&2; exit 7"), new StageInterruption(cancellationToken, CancellationToken.None), null);
        await Assert.That(result.Outcome).IsEqualTo(StageOutcome.Exited);
        await Assert.That(result.ExitCode).IsEqualTo(7);
        await Assert.That(result.Output.StandardOutput).IsEqualTo("out\n");
        await Assert.That(result.Output.StandardError).IsEqualTo("err\n");
        Console.WriteLine("exit-streams: exited exit=7");
    }

    [Test]
    public async Task PreCancelledStageDoesNotStart(CancellationToken cancellationToken)
    {
        using var workspace = ProbeWorkspace.Create(Path.GetTempPath(), "stylecop-precancel-");
        using var caller = new CancellationTokenSource();
        using var deadline = new CancellationTokenSource();
        caller.Cancel();
        deadline.Cancel();
        var observation = new StageObservation();
        var result = await StageRunner.Run(Shell(workspace.Path, ": > followed"), new StageInterruption(caller.Token, deadline.Token), observation);
        await Assert.That(result.Outcome).IsEqualTo(StageOutcome.Cancelled);
        await Assert.That(result.ExitCode).IsNull();
        await Assert.That(result.Output.StandardOutput).IsEmpty();
        await Assert.That(observation.GroupReady.Task.IsCompleted).IsFalse();
        await Assert.That(File.Exists(Path.Combine(workspace.Path, "followed"))).IsFalse();
    }

    [Test]
    public async Task StartFailureDoesNotCountAsCommandExit(CancellationToken cancellationToken)
    {
        using var workspace = ProbeWorkspace.Create(Path.GetTempPath(), "stylecop-launch-");
        var command = new ProcessStartInfo(Path.Combine(workspace.Path, "absent")) { WorkingDirectory = workspace.Path };
        try
        {
            _ = await StageRunner.Run(command, new StageInterruption(cancellationToken, CancellationToken.None), null);
            throw new InvalidOperationException("Launch failure was accepted as command completion.");
        }
        catch (IOException exception)
        {
            await Assert.That(exception.Message).Contains("launch failed");
        }
    }

    private static ProcessStartInfo Shell(string directory, string script)
    {
        var info = new ProcessStartInfo("/bin/sh") { WorkingDirectory = directory };
        info.ArgumentList.Add("-c");
        info.ArgumentList.Add(script);
        return info;
    }
}
