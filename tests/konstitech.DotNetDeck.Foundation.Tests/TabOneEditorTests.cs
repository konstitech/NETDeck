using System.Diagnostics;
using System.Globalization;
using konstitech.DotNetDeck.Application.Features.Workspace;
using konstitech.DotNetDeck.Application.Features.Workspace.OpenFile;
using konstitech.DotNetDeck.Infrastructure.Features.Workspace.OpenFile;

namespace konstitech.DotNetDeck.Foundation.Tests;

public class TabOneEditorTests
{
    private static string Probe => Path.Combine(AppContext.BaseDirectory, "konstitech.DotNetDeck.EditorProbe" + (OperatingSystem.IsWindows() ? ".exe" : ""));

    // Serialized probe test must ensure child diagnostics never leak into managed terminal writers.
    #pragma warning disable TUnit0055
    [Test]
    public async Task RealLauncherDrainsBothPipesAndKeepsSingleArgumentAndStreamsPrivate()
    {
        using var fixture = new TabOneFixture();
        string file = fixture.Save("dir with space/Widget.cs", "zero");
        await Assert.That(File.Exists(Probe)).IsTrue();
        var starts = new List<ProcessStartInfo>();
        using var error = new StringWriter();
        var editor = new ZedEditor(() => Probe, () => new CancellationTokenSource(), info => { starts.Add(info); return Process.Start(info); });
        using var output = new StringWriter();
        TextWriter originalOut = Console.Out, originalError = Console.Error;
        try
        {
            Console.SetOut(output);
            Console.SetError(error);
            var success = await editor.Open(new(fixture.Root, file, 1), CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(10));
            await Assert.That(success.Error).IsEqualTo(ExplorerError.None);
            await Assert.That(success.Value).IsTrue();
            await Assert.That((await File.ReadAllTextAsync(file + ".ready")).TrimStart('\uFEFF')).IsEqualTo($"{ReadPid(file)}\n{file}:1");
            fixture.Save("dir with space/Widget.cs", "nonzero");
            File.Delete(file + ".ready");
            var failure = await editor.Open(new(fixture.Root, file, int.MaxValue), CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(10));
            await Assert.That(failure.Error).IsEqualTo(ExplorerError.EditorNonZeroExit);
            await Assert.That((await File.ReadAllTextAsync(file + ".ready")).TrimStart('\uFEFF').Split('\n')[1]).IsEqualTo(file + ":" + int.MaxValue.ToString(CultureInfo.InvariantCulture));
        }
        finally
        {
            Console.SetOut(originalOut);
            Console.SetError(originalError);
        }
        await Assert.That(output.ToString()).IsEmpty();
        await Assert.That(error.ToString()).IsEmpty();
        await Assert.That(starts.Count).IsEqualTo(2);
        foreach (ProcessStartInfo info in starts)
        {
            await Assert.That(info.FileName).IsEqualTo(Probe);
            await Assert.That(info.ArgumentList.Count).IsEqualTo(1);
            await Assert.That(info.UseShellExecute).IsFalse();
            await Assert.That(info.CreateNoWindow).IsTrue();
            await Assert.That(info.RedirectStandardInput && info.RedirectStandardOutput && info.RedirectStandardError).IsTrue();
        }
    }
    #pragma warning restore TUnit0055

    [Test]
    public async Task InvalidLineMissingFileAndMissingExecutableDoNotLaunch()
    {
        using var fixture = new TabOneFixture();
        string file = fixture.Save("Widget.cs", "zero");
        int starts = 0;
        var absent = new ZedEditor(() => null, () => new CancellationTokenSource(), info => { starts++; return Process.Start(info); });
        await Assert.That((await absent.Open(new(fixture.Root, file, 0), CancellationToken.None)).Error).IsEqualTo(ExplorerError.InvalidLine);
        await Assert.That((await absent.Open(new(fixture.Root, fixture.At("absent.cs"), 1), CancellationToken.None)).Error).IsEqualTo(ExplorerError.FileUnavailable);
        await Assert.That((await absent.Open(new(fixture.Root, file, 1), CancellationToken.None)).Error).IsEqualTo(ExplorerError.EditorNotFound);
        await Assert.That(starts).IsEqualTo(0);
        var unavailable = new ZedEditor(() => fixture.At("missing-native-host"), () => new CancellationTokenSource(), info => { starts++; return Process.Start(info); });
        await Assert.That((await unavailable.Open(new(fixture.Root, file, 1), CancellationToken.None)).Error).IsEqualTo(ExplorerError.EditorLaunchFailed);
        await Assert.That(starts).IsEqualTo(1);
    }

    [Test]
    [TUnit.Core.Arguments(false)]
    [TUnit.Core.Arguments(true)]
    public async Task BlockedLauncherIsKilledAndReapedOnDeadlineOrCancellation(bool sessionCancelled)
    {
        using var fixture = new TabOneFixture();
        string file = fixture.Save("Widget.cs", "block");
        using var deadline = new CancellationTokenSource();
        using var session = new CancellationTokenSource();
        var editor = new ZedEditor(() => Probe, () => deadline, Process.Start);
        Task<ExplorerResult<bool>> operation = editor.Open(new(fixture.Root, file, 1), session.Token);
        await AwaitMarker(file + ".ready");
        using var probeHandle = Process.GetProcessById(ReadPid(file));
        await Assert.That(probeHandle.HasExited).IsFalse();
        if (sessionCancelled) session.Cancel();
        else deadline.Cancel();
        var result = await operation.WaitAsync(TimeSpan.FromSeconds(10));
        await Assert.That(result.Error).IsEqualTo(sessionCancelled ? ExplorerError.Cancelled : ExplorerError.EditorTimedOut);
        await Assert.That(probeHandle.HasExited).IsTrue();
        await Assert.That(File.Exists(file + ".release")).IsFalse();
    }

    [Test]
    public async Task HandoffExitsBeforeInheritedPipeHolderReleases()
    {
        using var fixture = new TabOneFixture();
        string file = fixture.Save("Widget.cs", "handoff");
        var editor = new ZedEditor(() => Probe, () => new CancellationTokenSource(), Process.Start);
        Task<ExplorerResult<bool>> operation = editor.Open(new(fixture.Root, file, 1), CancellationToken.None);
        await AwaitMarker(file + ".holder");
        int pid = int.Parse((await File.ReadAllTextAsync(file + ".holder")).TrimStart('\uFEFF'), CultureInfo.InvariantCulture);
        using var holder = Process.GetProcessById(pid);
        try
        {
            await Assert.That(holder.HasExited).IsFalse();
            var result = await operation.WaitAsync(TimeSpan.FromSeconds(5));
            await Assert.That(result.Error).IsEqualTo(ExplorerError.None);
            await Assert.That(result.Value).IsTrue();
            await Assert.That(holder.HasExited).IsFalse();
        }
        finally
        {
            File.WriteAllText(file + ".release", "release");
            await holder.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(5));
        }
    }

    private static int ReadPid(string file) => int.Parse(File.ReadAllText(file + ".ready").TrimStart('\uFEFF').Split('\n')[0], CultureInfo.InvariantCulture);

    private static async Task AwaitMarker(string path)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(8));
        using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(20));
        while (!File.Exists(path) && await timer.WaitForNextTickAsync(timeout.Token)) { }
        if (!File.Exists(path)) throw new TimeoutException("EditorProbe did not publish its handshake marker.");
    }
}
