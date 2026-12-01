namespace konstitech.DotNetDeck.Application.Features.Workspace.OpenFile;

internal static class OpenFileHandler
{
    internal static ValueTask<ExplorerResult<bool>> Handle(OpenFileCommand command, IEditor editor, CancellationToken cancellationToken)
    {
        if (cancellationToken.IsCancellationRequested) return ValueTask.FromResult(ExplorerResult<bool>.Failure(ExplorerError.Cancelled));
        if (command.Line < 1) return ValueTask.FromResult(ExplorerResult<bool>.Failure(ExplorerError.InvalidLine));
        return new ValueTask<ExplorerResult<bool>>(editor.Open(command, cancellationToken));
    }
}
