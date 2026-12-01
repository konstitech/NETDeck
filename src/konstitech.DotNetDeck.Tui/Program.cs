namespace konstitech.DotNetDeck.Tui;

internal static class Program
{
    private static int Main(string[] args) => TuiApplication.Run(
        args,
        new TerminalSessionOptions(Console.IsInputRedirected, Console.IsOutputRedirected, Console.Error),
        static () => Terminal.Gui.App.Application.Create()).ExitCode;
}
