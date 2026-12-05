using System.Text;

namespace konstitech.DotNetDeck.Foundation.Tests;
internal sealed class ThrowingWriter : TextWriter
    {
        public override Encoding Encoding => Encoding.UTF8;
        public int Attempts { get; private set; }
        public override void WriteLine(string? value) { Attempts++; throw new IOException("sink failure"); }
    }
