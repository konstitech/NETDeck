namespace konstitech.DotNetDeck.Infrastructure.Features.Workspace.Browse;

internal sealed class BoundedReader : TextReader
{
    private readonly TextReader _source;
    private int count;

    public BoundedReader(TextReader source)
    {
        _source = source;
    }

    public override int Read(char[] buffer, int index, int count) => Read(buffer.AsSpan(index, count));

    public override int Read(Span<char> buffer)
    {
        int available = Math.Min(buffer.Length, WorkspaceDocuments.MaximumDocumentSize - count + 1);
        int read = _source.Read(buffer[..available]);
        count += read;
        if (count > WorkspaceDocuments.MaximumDocumentSize) throw new DocumentLimitException();
        return read;
    }
}
