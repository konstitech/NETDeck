namespace konstitech.DotNetDeck.Application.Features.Workspace.InspectSolution;

internal static class InspectSolutionHandler
{
    internal static ExplorerResult<WorkspaceNode> Handle(InspectSolutionQuery query, IWorkspaceExplorer workspace, CancellationToken cancellationToken) =>
        workspace.Inspect(query, cancellationToken);
}
