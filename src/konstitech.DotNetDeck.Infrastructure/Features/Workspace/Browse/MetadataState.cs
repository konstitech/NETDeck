namespace konstitech.DotNetDeck.Infrastructure.Features.Workspace.Browse;

internal sealed class MetadataState
{
    internal MetadataSlot? Namespace;
    internal MetadataSlot? ProjectNamespace;
    internal MetadataSlot? Framework;
    internal MetadataSlot? Frameworks;
    internal bool Unsupported;
}
