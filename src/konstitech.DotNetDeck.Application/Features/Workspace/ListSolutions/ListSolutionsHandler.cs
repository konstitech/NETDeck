using Mediator;

namespace konstitech.DotNetDeck.Application.Features.Workspace.ListSolutions;

internal sealed class ListSolutionsHandler : IQueryHandler<ListSolutionsQuery, ExplorerResult<IReadOnlyList<string>>>
{
    private readonly IWorkspaceExplorer _workspace;

    public ListSolutionsHandler(IWorkspaceExplorer workspace)
    {
        _workspace = workspace;
    }

    public ValueTask<ExplorerResult<IReadOnlyList<string>>> Handle(ListSolutionsQuery query, CancellationToken cancellationToken) =>
        ValueTask.FromResult(_workspace.ListSolutions(query.WorkspaceRoot, cancellationToken));
}
