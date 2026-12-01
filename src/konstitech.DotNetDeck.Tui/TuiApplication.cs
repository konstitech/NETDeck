using System.Diagnostics;
using konstitech.DotNetDeck.Application.Features.Workspace;
using konstitech.DotNetDeck.Infrastructure.Features.Workspace.Browse;
using konstitech.DotNetDeck.Infrastructure.Features.Workspace.CreateCSharpType;
using konstitech.DotNetDeck.Infrastructure.Features.Workspace.OpenFile;
using konstitech.DotNetDeck.Tui.Features.Workspace;
using Terminal.Gui.App;
using Terminal.Gui.Input;

namespace konstitech.DotNetDeck.Tui;


internal static class TuiApplication
{
    internal static readonly ActivitySource Activities = new("konstitech.DotNetDeck.Tui");

    internal static TerminalSessionOutcome Run(
        ReadOnlySpan<string> args,
        TerminalSessionOptions options,
        Func<IApplication> createApplication)
    {
        if (args.Length != 0)
            return Report(TerminalSessionStatus.UnsupportedArguments, options.Error);

        if (options.IsInputRedirected || options.IsOutputRedirected)
            return Report(TerminalSessionStatus.NonInteractiveTerminal, options.Error);

        using Activity? activity = Activities.StartActivity("dotnetdeck.tui.session", ActivityKind.Internal);
        try
        {
            RunSession(createApplication);
            activity?.SetStatus(ActivityStatusCode.Ok);
            return new TerminalSessionOutcome(TerminalSessionStatus.Completed);
        }
        catch (Exception)
        {
            activity?.SetStatus(ActivityStatusCode.Error, "terminal_failure");
        }

        return Report(TerminalSessionStatus.Failed, options.Error);
    }

    private static void RunSession(Func<IApplication> createApplication)
    {
        Task pending = Task.CompletedTask;
        try
        {
            using IApplication app = createApplication();
            app.Init();
            ExplorerDispatcher explorer = new(new WorkspaceScanner(), new CSharpFileWriter(), new ZedEditor());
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

    private static TerminalSessionOutcome Report(TerminalSessionStatus status, TextWriter error)
    {
        TerminalSessionOutcome outcome = new(status);
        error.WriteLine(outcome.Diagnostic);
        return outcome;
    }
}
