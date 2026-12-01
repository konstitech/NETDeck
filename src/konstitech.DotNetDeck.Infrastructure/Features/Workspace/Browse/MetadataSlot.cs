namespace konstitech.DotNetDeck.Infrastructure.Features.Workspace.Browse;

internal sealed record MetadataSlot(bool Known, string? Value)
{
    internal static readonly MetadataSlot Unknown = new(false, null);
}
