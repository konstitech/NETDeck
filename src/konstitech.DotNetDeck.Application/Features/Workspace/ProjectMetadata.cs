namespace konstitech.DotNetDeck.Application.Features.Workspace;

public sealed record ProjectMetadata(string ProjectFile, string? RootNamespace, IReadOnlyList<string> TargetFrameworks);
