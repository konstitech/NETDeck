using Mediator;

namespace konstitech.DotNetDeck.Application.Features.Workspace.OpenFile;

internal sealed class OpenFileHandler : ICommandHandler<OpenFileCommand, ExplorerResult<bool>>
{
    private readonly IEditor _editor;

    public OpenFileHandler(IEditor editor)
    {
        _editor = editor;
    }

    public ValueTask<ExplorerResult<bool>> Handle(OpenFileCommand command, CancellationToken cancellationToken)
    {
        if (cancellationToken.IsCancellationRequested) return ValueTask.FromResult(ExplorerResult<bool>.Failure(ExplorerError.Cancelled));
        if (command.Line < 1) return ValueTask.FromResult(ExplorerResult<bool>.Failure(ExplorerError.InvalidLine));
        return new ValueTask<ExplorerResult<bool>>(_editor.Open(command, cancellationToken));
    }
}
