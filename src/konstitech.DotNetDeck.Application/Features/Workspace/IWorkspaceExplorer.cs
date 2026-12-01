using konstitech.DotNetDeck.Application.Features.Workspace.InspectSolution;

namespace konstitech.DotNetDeck.Application.Features.Workspace;

public interface IWorkspaceExplorer
{
    ExplorerResult<IReadOnlyList<string>> ListSolutions(string workspaceRoot, CancellationToken cancellationToken);
    ExplorerResult<WorkspaceNode> Inspect(InspectSolutionQuery query, CancellationToken cancellationToken);
}
