using Mediator;

namespace konstitech.DotNetDeck.Application.Features.Workspace.OpenFile;

public sealed record OpenFileCommand(string WorkspaceRoot, string FilePath, int Line) : ICommand<ExplorerResult<bool>>;
