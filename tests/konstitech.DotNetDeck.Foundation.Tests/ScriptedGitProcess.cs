namespace konstitech.DotNetDeck.Foundation.Tests;
internal sealed class ScriptedGitProcess : IGitProcess
    {
        internal List<string> Calls { get; } = [];
        internal Exception? StartFailure { get; init; }
        internal Exception? KillFailure { get; init; }
        internal Exception? StandardOutputFailure { get; init; }
        internal Exception? StandardErrorFailure { get; init; }
        internal bool ReadFailuresAreSynchronous { get; init; }
        internal Exception? WaitFailure { get; init; }
        internal Exception? ExitCodeFailure { get; init; }
        internal Exception? DisposeFailure { get; init; }
        internal byte[] Output { get; init; } = [];
        internal string Error { get; init; } = "";
        internal int ConfiguredExitCode { get; init; }
        internal bool Completes { get; init; } = true;
        internal TimeSpan? ObservedTimeout { get; private set; }
        private Task<byte[]>? stdout;
        private Task<string>? stderr;
        public void Start() { Calls.Add("start"); if (StartFailure is not null) throw StartFailure; }
        public Task<byte[]> ReadStandardOutputAsync()
        {
            Calls.Add("stdout");
            if (StandardOutputFailure is not null && ReadFailuresAreSynchronous) throw StandardOutputFailure;
            return stdout ??= StandardOutputFailure is not null ? Task.FromException<byte[]>(StandardOutputFailure) : Completes ? Task.FromResult(Output) : new TaskCompletionSource<byte[]>(TaskCreationOptions.RunContinuationsAsynchronously).Task;
        }
        public Task<string> ReadStandardErrorAsync()
        {
            Calls.Add("stderr");
            if (StandardErrorFailure is not null && ReadFailuresAreSynchronous) throw StandardErrorFailure;
            return stderr ??= StandardErrorFailure is not null ? Task.FromException<string>(StandardErrorFailure) : Completes ? Task.FromResult(Error) : new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously).Task;
        }
        public async Task<bool> WaitForCompletionAsync(TimeSpan timeout)
        {
            Calls.Add("wait");
            ObservedTimeout = timeout;
            if (WaitFailure is not null) throw WaitFailure;
            if (!Completes) return false;
            await Task.WhenAll(stdout!, stderr!).ConfigureAwait(false);
            return true;
        }
        public int ExitCode { get { Calls.Add("exit-code"); if (ExitCodeFailure is not null) throw ExitCodeFailure; return ConfiguredExitCode; } }
        public void Kill(bool entireProcessTree) { Calls.Add($"kill:{entireProcessTree.ToString().ToLowerInvariant()}"); if (KillFailure is not null) throw KillFailure; }
        public void Dispose() { Calls.Add("dispose"); if (DisposeFailure is not null) throw DisposeFailure; }
    }
