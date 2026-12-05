using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using konstitech.DotNetDeck.Application.Features.Workspace;
using konstitech.DotNetDeck.Application.Features.Workspace.OpenFile;

namespace konstitech.DotNetDeck.Infrastructure.Features.Workspace.OpenFile;

public sealed class ZedEditor : IEditor
{
    private const string ExecutableName = "zed";
    private const string WindowsExecutableName = "zed.exe";
    private const string PathVariable = "PATH";
    private const int TimeoutSeconds = 5;
    private const int ReapSeconds = 1;
    private readonly Func<string?> findZed;
    private readonly Func<CancellationTokenSource> startDeadline;
    private readonly Func<ProcessStartInfo, Process?> startProcess;

    public ZedEditor() : this(FindZed, static () => new CancellationTokenSource(TimeSpan.FromSeconds(TimeoutSeconds)), Process.Start) { }
    internal ZedEditor(Func<string?> findZed, Func<CancellationTokenSource> startDeadline, Func<ProcessStartInfo, Process?> startProcess)
    {
        this.findZed = findZed;
        this.startDeadline = startDeadline;
        this.startProcess = startProcess;
    }

    public async Task<ExplorerResult<bool>> Open(OpenFileCommand command, CancellationToken cancellationToken)
    {
        if (cancellationToken.IsCancellationRequested) return Failure(ExplorerError.Cancelled);
        if (command.Line < 1) return Failure(ExplorerError.InvalidLine);
        ExplorerError error = WorkspacePaths.Check(command.WorkspaceRoot, command.FilePath, false);
        if (error != ExplorerError.None) return Failure(error);
        if (UnsafeArgument(command.FilePath)) return Failure(ExplorerError.UnsafePath);
        string? executable = findZed();
        if (executable is null) return Failure(ExplorerError.EditorNotFound);
        ProcessStartInfo info = new(executable)
        {
            UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true
        };
        info.ArgumentList.Add(command.FilePath + ":" + command.Line.ToString(CultureInfo.InvariantCulture));
        return await Launch(info, cancellationToken).ConfigureAwait(false);
    }

    private async Task<ExplorerResult<bool>> Launch(ProcessStartInfo info, CancellationToken cancellationToken)
    {
        Process? process = null;
        try
        {
            process = startProcess(info);
            if (process is null) return Failure(ExplorerError.EditorLaunchFailed);
            return await Supervise(process, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or InvalidOperationException or Win32Exception)
        {
            if (process is not null) await Terminate(process).ConfigureAwait(false);
            return Failure(ExplorerError.EditorLaunchFailed);
        }
        finally { process?.Dispose(); }
    }

    private async Task<ExplorerResult<bool>> Supervise(Process process, CancellationToken cancellationToken)
    {
        using CancellationTokenSource deadline = startDeadline();
        using CancellationTokenSource drainCancellation = new();
        using CancellationTokenSource waitCancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, deadline.Token);
        process.StandardInput.Close();
        Task stdout = process.StandardOutput.BaseStream.CopyToAsync(Stream.Null, drainCancellation.Token);
        Task stderr = process.StandardError.BaseStream.CopyToAsync(Stream.Null, drainCancellation.Token);
        try
        {
            await process.WaitForExitAsync(waitCancellation.Token).ConfigureAwait(false);
            return process.ExitCode == 0 ? ExplorerResult<bool>.Success(true) : Failure(ExplorerError.EditorNonZeroExit);
        }
        catch (OperationCanceledException)
        {
            await Terminate(process).ConfigureAwait(false);
            return Failure(cancellationToken.IsCancellationRequested ? ExplorerError.Cancelled : ExplorerError.EditorTimedOut);
        }
        finally
        {
            drainCancellation.Cancel();
            process.StandardOutput.Close();
            process.StandardError.Close();
            ObserveDrain(stdout);
            ObserveDrain(stderr);
        }
    }

    private static async Task Terminate(Process process)
    {
        try
        {
            if (!process.HasExited) process.Kill(entireProcessTree: true);
            using CancellationTokenSource reap = new(TimeSpan.FromSeconds(ReapSeconds));
            await process.WaitForExitAsync(reap.Token).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is InvalidOperationException or Win32Exception or OperationCanceledException) { }
    }

    private static void ObserveDrain(Task drain) => _ = drain.ContinueWith(
        static task => _ = task.Exception, CancellationToken.None,
        TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);

    private static bool UnsafeArgument(string path)
    {
        int driveColon = OperatingSystem.IsWindows() ? 1 : -1;
        for (int index = 0; index < path.Length; index++)
            if (char.IsControl(path[index]) || (path[index] == ':' && index != driveColon)) return true;
        return false;
    }

    private static string? FindZed()
    {
        string? path = Environment.GetEnvironmentVariable(PathVariable);
        if (path is null) return null;
        foreach (string directory in path.Split(Path.PathSeparator))
        {
            if (!Path.IsPathFullyQualified(directory)) continue;
            string candidate = Path.Combine(directory, OperatingSystem.IsWindows() ? WindowsExecutableName : ExecutableName);
            if (File.Exists(candidate)) return candidate;
        }
        return null;
    }

    private static ExplorerResult<bool> Failure(ExplorerError error) => ExplorerResult<bool>.Failure(error);
}
