using Mediator;

namespace konstitech.DotNetDeck.Application.Features.Workspace.ListSolutions;

public readonly record struct ListSolutionsQuery(string WorkspaceRoot) : IQuery<ExplorerResult<IReadOnlyList<string>>>;
