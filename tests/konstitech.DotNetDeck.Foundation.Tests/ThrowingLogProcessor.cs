using OpenTelemetry;
using OpenTelemetry.Logs;

namespace konstitech.DotNetDeck.Foundation.Tests;

internal sealed class ThrowingLogProcessor : BaseProcessor<LogRecord>
{
    private int attempts;
    internal int Attempts => Volatile.Read(ref attempts);

    public override void OnEnd(LogRecord data)
    {
        Interlocked.Increment(ref attempts);
        throw new InvalidOperationException("Injected processor failure");
    }
}
