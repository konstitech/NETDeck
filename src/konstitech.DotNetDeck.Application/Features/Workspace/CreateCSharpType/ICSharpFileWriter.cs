namespace konstitech.DotNetDeck.Application.Features.Workspace.CreateCSharpType;

public interface ICSharpFileWriter
{
    ExplorerResult<string> WriteNew(NewCSharpFile file, CancellationToken cancellationToken);
}
