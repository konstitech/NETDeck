namespace konstitech.DotNetDeck.Tui;

internal readonly record struct TerminalSessionOptions(bool IsInputRedirected, bool IsOutputRedirected, TextWriter Error);
