using Mediator;

namespace konstitech.DotNetDeck.Application.Features.Workspace.InspectSolution;

public sealed record InspectSolutionQuery(string WorkspaceRoot, string SolutionFile) : IQuery<ExplorerResult<WorkspaceNode>>;
