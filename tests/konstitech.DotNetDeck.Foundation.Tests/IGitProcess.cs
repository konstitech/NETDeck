namespace konstitech.DotNetDeck.Foundation.Tests;
internal interface IGitProcess : IDisposable
    {
        void Start();
        Task<byte[]> ReadStandardOutputAsync();
        Task<string> ReadStandardErrorAsync();
        Task<bool> WaitForCompletionAsync(TimeSpan timeout);
        int ExitCode { get; }
        void Kill(bool entireProcessTree);
    }
