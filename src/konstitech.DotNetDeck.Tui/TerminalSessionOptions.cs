using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace konstitech.DotNetDeck.Tui;

internal readonly record struct TerminalSessionOptions(bool IsInputRedirected, bool IsOutputRedirected, TextWriter Error)
{
    internal ILoggerFactory LoggerFactory { get; init; } = NullLoggerFactory.Instance;
}
