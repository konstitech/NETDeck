namespace konstitech.DotNetDeck.Application.Features.Workspace.OpenFile;

public interface IEditor
{
    Task<ExplorerResult<bool>> Open(OpenFileCommand command, CancellationToken cancellationToken);
}
