using System.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using konstitech.DotNetDeck.Tui.Features.Workspace;
using Terminal.Gui.App;
using Terminal.Gui.Input;
using WorkspaceMediator = konstitech.DotNetDeck.Tui.Generated.Mediator;

namespace konstitech.DotNetDeck.Tui;


internal static class TuiApplication
{
    internal static readonly ActivitySource Activities = new("konstitech.DotNetDeck.Tui");
    private const string SessionOperation = "session";
    private const string StartupRejection = "startup_rejection";
    private const string UnexpectedException = "unexpected_exception";
    private static readonly EventId TerminalSessionFailed = new(1200, "TerminalSessionFailed");
    private static readonly Action<ILogger, string, string, string, Exception?> Rejection =
        LoggerMessage.Define<string, string, string>(LogLevel.Warning, TerminalSessionFailed, "Terminal {Operation} returned {Status} ({FailureKind}).");
    private static readonly Action<ILogger, string, string, string, Exception?> Failure =
        LoggerMessage.Define<string, string, string>(LogLevel.Error, TerminalSessionFailed, "Terminal {Operation} returned {Status} ({FailureKind}).");

    internal static TerminalSessionOutcome Run(
        ReadOnlySpan<string> args,
        TerminalSessionOptions options,
        Func<IApplication> createApplication)
    {
        ILogger logger = options.LoggerFactory.CreateLogger(typeof(TuiApplication).FullName!);
        if (args.Length != 0)
            return Report(TerminalSessionStatus.UnsupportedArguments, options.Error, logger);

        if (options.IsInputRedirected || options.IsOutputRedirected)
            return Report(TerminalSessionStatus.NonInteractiveTerminal, options.Error, logger);

        using Activity? activity = Activities.StartActivity("dotnetdeck.tui.session", ActivityKind.Internal);
        try
        {
            RunSession(createApplication, () => WorkspaceServices.Create(collection => collection.AddSingleton(options.LoggerFactory)));
            activity?.SetStatus(ActivityStatusCode.Ok);
            return new TerminalSessionOutcome(TerminalSessionStatus.Completed);
        }
        catch (Exception)
        {
            activity?.SetStatus(ActivityStatusCode.Error, "terminal_failure");
        }

        return Report(TerminalSessionStatus.Failed, options.Error, logger);
    }

    internal static void RunSession(Func<IApplication> createApplication, Func<ServiceProvider> createServices)
    {
        using ServiceProvider services = createServices();
        Task pending = Task.CompletedTask;
        try
        {
            using IApplication app = createApplication();
            app.Init();
            WorkspaceMediator explorer = services.GetRequiredService<WorkspaceMediator>();
            using SolutionExplorerWindow window = new(app, explorer, Directory.GetCurrentDirectory());
            app.Keyboard.KeyBindings.AddApp(Key.Esc, null, Command.Quit);
            try
            {
                window.Start();
                app.Run(window);
            }
            finally
            {
                pending = window.Stop();
            }
        }
        finally
        {
            pending.GetAwaiter().GetResult();
        }
    }

    private static TerminalSessionOutcome Report(TerminalSessionStatus status, TextWriter error, ILogger logger)
    {
        TerminalSessionOutcome outcome = new(status);
        LogFailure(logger, status);
        error.WriteLine(outcome.Diagnostic);
        return outcome;
    }

    private static void LogFailure(ILogger logger, TerminalSessionStatus status)
    {
        bool failed = status == TerminalSessionStatus.Failed;
        Action<ILogger, string, string, string, Exception?> write = failed ? Failure : Rejection;
        try { write(logger, SessionOperation, status.ToString(), failed ? UnexpectedException : StartupRejection, null); }
        catch (AggregateException) { }
    }
}
