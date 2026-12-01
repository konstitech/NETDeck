namespace konstitech.DotNetDeck.StyleCop.Tests;
internal sealed class StageObservation
{
    internal TaskCompletionSource<int> GroupReady { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    internal TaskCompletionSource ProbeReady { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    internal TaskCompletionSource OutputClosed { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    internal TaskCompletionSource<int> CommandExited { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
}
