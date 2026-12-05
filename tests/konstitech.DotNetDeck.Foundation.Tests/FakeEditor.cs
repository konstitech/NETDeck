using konstitech.DotNetDeck.Application.Features.Workspace;
using konstitech.DotNetDeck.Application.Features.Workspace.OpenFile;

namespace konstitech.DotNetDeck.Foundation.Tests;

internal sealed class FakeEditor : IEditor
{
    internal InvalidOperationException UnexpectedFailure { get; } = new("injected editor failure");
    internal int Calls { get; private set; }

    public Task<ExplorerResult<bool>> Open(OpenFileCommand command, CancellationToken token)
    {
        Calls++;
        if (command.Line == 3) return Task.FromException<ExplorerResult<bool>>(UnexpectedFailure);
        return Task.FromResult(command.Line == 1 ? ExplorerResult<bool>.Success(true) : ExplorerResult<bool>.Failure(ExplorerError.EditorNonZeroExit));
    }
}
