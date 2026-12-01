using konstitech.DotNetDeck.Application.Features.Workspace;
using konstitech.DotNetDeck.Application.Features.Workspace.OpenFile;

namespace konstitech.DotNetDeck.Foundation.Tests;

internal sealed class CapturingEditor : IEditor
{
    internal List<OpenFileCommand> Calls { get; } = [];
    internal ExplorerError Error { get; init; }

    public Task<ExplorerResult<bool>> Open(OpenFileCommand command, CancellationToken token)
    {
        Calls.Add(command);
        return Task.FromResult(Error == ExplorerError.None ? ExplorerResult<bool>.Success(true) : ExplorerResult<bool>.Failure(Error));
    }
}
