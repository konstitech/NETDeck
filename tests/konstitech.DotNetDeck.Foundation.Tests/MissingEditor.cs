using konstitech.DotNetDeck.Application.Features.Workspace;
using konstitech.DotNetDeck.Application.Features.Workspace.OpenFile;

namespace konstitech.DotNetDeck.Foundation.Tests;

internal sealed class MissingEditor : IEditor
{
    public Task<ExplorerResult<bool>> Open(OpenFileCommand command, CancellationToken token) =>
        Task.FromResult(ExplorerResult<bool>.Failure(ExplorerError.EditorNotFound));
}
