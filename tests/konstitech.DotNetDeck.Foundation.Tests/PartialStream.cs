namespace konstitech.DotNetDeck.Foundation.Tests;

internal sealed class PartialStream(Stream owned) : Stream
{
    public override bool CanRead => false;
    public override bool CanSeek => false;
    public override bool CanWrite => true;
    public override long Length => throw new NotSupportedException();
    public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
    public override void Flush() => owned.Flush();
    public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();
    public override void Write(byte[] buffer, int offset, int count) => Fail();
    public override void Write(ReadOnlySpan<byte> buffer) => Fail();
    private void Fail() { owned.Write("partial\n"u8); owned.Flush(); throw new IOException("injected write failure"); }
    protected override void Dispose(bool disposing) { if (disposing) owned.Dispose(); base.Dispose(disposing); }
}
