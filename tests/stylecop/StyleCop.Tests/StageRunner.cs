using System.ComponentModel;
using System.Diagnostics;
using System.IO.Pipes;
using System.Text;
using konstitech.DotNetDeck.StyleCop.StageHost;

namespace konstitech.DotNetDeck.StyleCop.Tests;



internal static class StageRunner
{
    internal static async Task<StageResult> Run(ProcessStartInfo command, StageInterruption interruption, StageObservation? observation = null)
    {
        if (!OperatingSystem.IsLinux() && !OperatingSystem.IsMacOS())
        {
            throw new PlatformNotSupportedException("StyleCop stage isolation requires Linux or macOS.");
        }

        observation ??= new StageObservation();
        if (Interrupted(interruption) is { } initial)
        {
            return new StageResult(initial, null, new StageOutput(string.Empty, string.Empty));
        }

        var pipeName = "stylecop-" + Guid.NewGuid().ToString("N");
        await using var control = new NamedPipeServerStream(pipeName, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        using var host = new Process { StartInfo = HostStart(command, pipeName) };
        host.Start();
        var stdout = new StringBuilder();
        var stderr = new StringBuilder();
        var stdoutTask = Drain(host.StandardOutput, stdout, observation.ProbeReady);
        var stderrTask = Drain(host.StandardError, stderr, null);
        var drains = Task.WhenAll(stdoutTask, stderrTask);
        _ = drains.ContinueWith(task => { if (task.IsCompletedSuccessfully) observation.OutputClosed.TrySetResult(); }, TaskScheduler.Default);
        var acknowledged = false;
        StageOutcome outcome = StageOutcome.Exited;
        int? exitCode = null;
        try
        {
            await AwaitOrInterrupt(control.WaitForConnectionAsync(), host, interruption);
            if (Interrupted(interruption) is null)
            {
                var greeting = await AwaitOrInterrupt(ReadByte(control), host, interruption);
                if (Interrupted(interruption) is null)
                {
                    if (greeting != 'G' || host.HasExited)
                    {
                        throw new IOException($"Stage host failed group setup: {greeting}");
                    }

                    acknowledged = true;
                    observation.GroupReady.TrySetResult(host.Id);
                    if (Interrupted(interruption) is null)
                    {
                        control.WriteByte((byte)'S');
                        await control.FlushAsync();
                        var exitTask = ReceiveExit(control, observation);
                        var completion = Task.WhenAll(exitTask, drains);
                        var signal = await Task.WhenAny(completion, interruption.Caller.AsTask(), interruption.Deadline.AsTask());
                        if (Interrupted(interruption) is null && signal == completion)
                        {
                            await completion;
                            exitCode = exitTask.Result;
                        }
                    }
                }
            }

            outcome = Interrupted(interruption) ?? StageOutcome.Exited;
        }
        finally
        {
            try
            {
                if (acknowledged)
                {
                    PosixProcessGroup.KillGroup(host.Id);
                }
                else if (!host.HasExited)
                {
                    host.Kill();
                }

                using var cleanup = new CancellationTokenSource(TimeSpan.FromSeconds(5));
                await host.WaitForExitAsync(cleanup.Token);
                await drains.WaitAsync(cleanup.Token);
            }
            catch (OperationCanceledException exception)
            {
                host.StandardOutput.Close();
                host.StandardError.Close();
                throw new TimeoutException("Stage group cleanup exceeded five seconds.", exception);
            }
            finally
            {
                control.Dispose();
            }
        }
        return new StageResult(outcome, exitCode, new StageOutput(stdout.ToString(), stderr.ToString()));
    }

    private static ProcessStartInfo HostStart(ProcessStartInfo command, string pipeName)
    {
        var hostAssembly = typeof(PosixProcessGroup).Assembly.Location;
        var runtimeConfig = Path.Combine(AppContext.BaseDirectory, "konstitech.DotNetDeck.StyleCop.Tests.runtimeconfig.json");
        var host = new ProcessStartInfo
        {
            FileName = Environment.GetEnvironmentVariable("DOTNET_HOST_PATH") is { Length: > 0 } path ? path : "dotnet",
            WorkingDirectory = command.WorkingDirectory,
            UseShellExecute = false,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        foreach (System.Collections.DictionaryEntry entry in Environment.GetEnvironmentVariables())
        {
            host.Environment[(string)entry.Key] = (string)entry.Value!;
        }

        foreach (var pair in command.Environment)
        {
            host.Environment[pair.Key] = pair.Value;
        }

        foreach (var argument in new[] { "exec", "--runtimeconfig", runtimeConfig, hostAssembly, pipeName, command.FileName })
        {
            host.ArgumentList.Add(argument);
        }

        foreach (var argument in command.ArgumentList)
        {
            host.ArgumentList.Add(argument);
        }

        return host;
    }

    private static async Task Drain(StreamReader reader, StringBuilder output, TaskCompletionSource? ready)
    {
        var buffer = new char[4096];
        var marker = 0;
        while (await reader.ReadAsync(buffer) is var length && length > 0)
        {
            output.Append(buffer, 0, length);
            for (var index = 0; index < length; index++)
            {
                marker = buffer[index] == "READY\n"[marker] ? marker + 1 : buffer[index] == 'R' ? 1 : 0;
                if (marker == 6)
                {
                    ready?.TrySetResult();
                    marker = 0;
                }
            }
        }
    }

    private static async Task<int> ReceiveExit(Stream control, StageObservation observation)
    {
        var code = await ReadByte(control);
        if (code == 'F')
        {
            throw new IOException("Stage command launch failed; see stage stderr.");
        }

        if (code != 'E')
        {
            throw new IOException("Stage host control protocol ended before command exit.");
        }

        var bytes = new byte[4];
        await control.ReadExactlyAsync(bytes);
        var result = BitConverter.ToInt32(bytes);
        observation.CommandExited.TrySetResult(result);
        return result;
    }

    private static async Task<int> ReadByte(Stream stream)
    {
        var buffer = new byte[1];
        return await stream.ReadAsync(buffer) == 1 ? buffer[0] : -1;
    }

    private static async Task AwaitOrInterrupt(Task task, Process host, StageInterruption interruption)
    {
        var winner = await Task.WhenAny(task, host.WaitForExitAsync(), interruption.Caller.AsTask(), interruption.Deadline.AsTask());
        if (winner == task)
        {
            await task;
        }
        else if (Interrupted(interruption) is null)
        {
            throw new IOException("Stage host exited before control handshake.");
        }
    }

    private static async Task<int> AwaitOrInterrupt(Task<int> task, Process host, StageInterruption interruption)
    {
        var winner = await Task.WhenAny(task, host.WaitForExitAsync(), interruption.Caller.AsTask(), interruption.Deadline.AsTask());
        if (winner == task)
        {
            return await task;
        }

        if (Interrupted(interruption) is null)
        {
            throw new IOException("Stage host exited before control handshake.");
        }

        return -1;
    }

    private static StageOutcome? Interrupted(StageInterruption interruption) =>
        interruption.Caller.IsCancellationRequested ? StageOutcome.Cancelled :
        interruption.Deadline.IsCancellationRequested ? StageOutcome.TimedOut : null;

    private static StageResult InterruptedResult(StageInterruption interruption, StringBuilder stdout, StringBuilder stderr) =>
        new(Interrupted(interruption) ?? throw new IOException("Stage interruption signal missing."), null, new StageOutput(stdout.ToString(), stderr.ToString()));

    private static Task AsTask(this CancellationToken token) => Task.Delay(Timeout.InfiniteTimeSpan, token);
}
