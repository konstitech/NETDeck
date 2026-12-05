namespace konstitech.DotNetDeck.Infrastructure.Features.Workspace.Browse;

internal sealed class WorkspaceTraversal(string root, HashSet<string> projectRoots, CancellationToken token)
{
    internal string Root { get; } = root;
    internal HashSet<string> ProjectRoots { get; } = projectRoots;
    internal CancellationToken Token { get; } = token;
    internal int Entries;
}
