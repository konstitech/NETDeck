using System.Diagnostics;

namespace konstitech.DotNetDeck.Foundation.Tests;
internal sealed class RealGitProcess(ProcessStartInfo startInfo) : IGitProcess
    {
        private readonly Process process = new() { StartInfo = startInfo };
        private Task<byte[]>? stdout;
        private Task<string>? stderr;
        private Task? completion;
        public void Start() { if (!process.Start()) throw new InvalidOperationException(); }
        public Task<byte[]> ReadStandardOutputAsync() => stdout ??= Observe(ReadBytesAsync());
        private async Task<byte[]> ReadBytesAsync()
        {
            using var buffer = new MemoryStream();
            await process.StandardOutput.BaseStream.CopyToAsync(buffer).ConfigureAwait(false);
            return buffer.ToArray();
        }
        public Task<string> ReadStandardErrorAsync() => stderr ??= Observe(process.StandardError.ReadToEndAsync());
        private static Task<T> Observe<T>(Task<T> task)
        {
            _ = task.ContinueWith(static t => _ = t.Exception, CancellationToken.None, TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
            return task;
        }
        public async Task<bool> WaitForCompletionAsync(TimeSpan timeout)
        {
            completion = Task.WhenAll(process.WaitForExitAsync(), stdout!, stderr!);
            _ = completion.ContinueWith(static t => _ = t.Exception, CancellationToken.None, TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
            try { await completion.WaitAsync(timeout).ConfigureAwait(false); return true; }
            catch (TimeoutException) { return false; }
        }
        public int ExitCode => process.ExitCode;
        public void Kill(bool entireProcessTree) => process.Kill(entireProcessTree);
        public void Dispose() => process.Dispose();
    }
