namespace konstitech.DotNetDeck.Application.Features.Workspace.ListSolutions;

internal static class ListSolutionsHandler
{
    internal static ExplorerResult<IReadOnlyList<string>> Handle(ListSolutionsQuery query, IWorkspaceExplorer workspace, CancellationToken cancellationToken) =>
        workspace.ListSolutions(query.WorkspaceRoot, cancellationToken);
}
