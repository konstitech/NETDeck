namespace konstitech.DotNetDeck.Application.Features.Workspace;

public sealed class ExplorerResult<T>
{
    private ExplorerResult(T? value, ExplorerError error) { Value = value; Error = error; }
    public T? Value { get; }
    public ExplorerError Error { get; }
    public bool IsSuccess => Error == ExplorerError.None;
    public static ExplorerResult<T> Success(T value) => new(value, ExplorerError.None);
    public static ExplorerResult<T> Failure(ExplorerError error) => new(default, error);
}
