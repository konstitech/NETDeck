using konstitech.DotNetDeck.Application.Features.Workspace;
using konstitech.DotNetDeck.Application.Features.Workspace.OpenFile;

namespace konstitech.DotNetDeck.Foundation.Tests;

internal sealed class BlockingEditor : IEditor, IDisposable
{
    private readonly TaskCompletionSource<OpenFileCommand> _entered = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource _cancelled = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource _release = new(TaskCreationOptions.RunContinuationsAsynchronously);

    internal Task<OpenFileCommand> Entered => _entered.Task;
    internal Task CancellationObserved => _cancelled.Task;
    internal bool IsDisposed { get; private set; }
    internal int Calls { get; private set; }

    public async Task<ExplorerResult<bool>> Open(OpenFileCommand command, CancellationToken cancellationToken)
    {
        Calls++;
        using var registration = cancellationToken.Register(() => _cancelled.TrySetResult());
        _entered.TrySetResult(command);
        await _release.Task.ConfigureAwait(false);
        return cancellationToken.IsCancellationRequested
            ? ExplorerResult<bool>.Failure(ExplorerError.Cancelled)
            : ExplorerResult<bool>.Success(true);
    }

    internal void Complete() => _release.TrySetResult();

    public void Dispose() => IsDisposed = true;
}
