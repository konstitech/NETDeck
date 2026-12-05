using konstitech.DotNetDeck.Application.Features.Workspace;
using konstitech.DotNetDeck.Application.Features.Workspace.OpenFile;

namespace konstitech.DotNetDeck.Foundation.Tests;

internal sealed class UnexpectedEditorCall : IEditor
{
    public Task<ExplorerResult<bool>> Open(OpenFileCommand command, CancellationToken token) =>
        throw new InvalidOperationException("Creation must not open the editor");
}
