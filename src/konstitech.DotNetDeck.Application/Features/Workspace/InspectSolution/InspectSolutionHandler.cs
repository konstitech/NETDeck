using Mediator;

namespace konstitech.DotNetDeck.Application.Features.Workspace.InspectSolution;

internal sealed class InspectSolutionHandler : IQueryHandler<InspectSolutionQuery, ExplorerResult<WorkspaceNode>>
{
    private readonly IWorkspaceExplorer _workspace;

    public InspectSolutionHandler(IWorkspaceExplorer workspace)
    {
        _workspace = workspace;
    }

    public ValueTask<ExplorerResult<WorkspaceNode>> Handle(InspectSolutionQuery query, CancellationToken cancellationToken) =>
        ValueTask.FromResult(_workspace.Inspect(query, cancellationToken));
}
