namespace konstitech.DotNetDeck.Application.Features.Workspace.InspectSolution;

public sealed record WorkspaceNode(WorkspaceNodeKind Kind, string FullPath, IReadOnlyList<WorkspaceNode> Children)
{
    public ProjectMetadata? Project { get; init; }
    public ExplorerError Issue { get; init; }
}
