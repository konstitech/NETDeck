namespace konstitech.DotNetDeck.Foundation.Tests;
internal sealed class RecordingWriter(Func<bool> cleanup) : StringWriter
    {
        public bool CleanupObserved { get; private set; }
        public override void WriteLine(string? value) { CleanupObserved = cleanup(); base.WriteLine(value); }
    }
