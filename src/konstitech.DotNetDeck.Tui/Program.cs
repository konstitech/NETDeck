namespace konstitech.DotNetDeck.Tui;

internal static class Program
{
    private static int Main(string[] args)
    {
        using TuiLogging logging = TuiLogging.Create(Environment.GetEnvironmentVariable(TuiLogging.EndpointVariable), null, null);
        return TuiApplication.Run(
            args,
            new TerminalSessionOptions(Console.IsInputRedirected, Console.IsOutputRedirected, Console.Error) { LoggerFactory = logging.LoggerFactory },
            static () => Terminal.Gui.App.Application.Create()).ExitCode;
    }
}
