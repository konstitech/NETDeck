using System.Diagnostics;
using System.Text;
using konstitech.DotNetDeck.Tui;
using konstitech.DotNetDeck.Application.Features.Workspace;
using konstitech.DotNetDeck.Application.Features.Workspace.InspectSolution;
using konstitech.DotNetDeck.Application.Features.Workspace.OpenFile;
using konstitech.DotNetDeck.Tui.Features.Workspace;
using Microsoft.Extensions.DependencyInjection;
using NSubstitute;
using Terminal.Gui.App;
using Terminal.Gui.ViewBase;
using Terminal.Gui.Input;
using Terminal.Gui.Views;

[assembly: TUnit.Core.NotInParallel]

namespace konstitech.DotNetDeck.Foundation.Tests;

public class TuiApplicationTests
{
    private const string Arguments = "NDK001: This initialization build does not accept arguments.";
    private const string Redirected = "NDK002: An interactive input and output terminal is required.";
    private const string Failed = "NDK003: The terminal session failed; terminal cleanup was attempted.";

    [Test]
    public async Task InteractiveSessionRunsAndDisposes()
    {
        var app = CreateApp();
        var calls = new List<string>();
        bool windowDisposing = false;
        string? title = null;
        bool hasExplorer = false;
        bool hasQuit = false;
        app.Init(null).Returns(_ => { calls.Add("init"); return app; });
        app.Run(Arg.Any<IRunnable>(), null).Returns(info =>
        {
            calls.Add("run");
            var window = (Window)info[0];
            window.Disposing += (_, _) => windowDisposing = true;
            title = window.Title.ToString();
            hasExplorer = HasExplorer(window);
            hasQuit = FindQuit(window);
            return null;
        });
        app.When(x => x.Dispose()).Do(_ => calls.Add(windowDisposing ? "dispose-after-window" : "dispose-before-window"));
        int factories = 0;
        using var error = new StringWriter();
        var result = TuiApplication.Run([], new(false, false, error), () => { factories++; return app; });
        await AssertOutcomeAsync(result, TerminalSessionStatus.Completed, (0, null));
        await Assert.That(factories).IsEqualTo(1);
        await Assert.That(calls.SequenceEqual(new[] { "init", "run", "dispose-after-window" })).IsTrue();
        await Assert.That(title).IsEqualTo(".NETDeck");
        await Assert.That(hasExplorer).IsTrue();
        await Assert.That(hasQuit).IsTrue();
        await Assert.That(windowDisposing).IsTrue();
        await Assert.That(error.ToString()).IsEmpty();
        app.Received(1).Init(null);
        app.Received(1).Run(Arg.Any<IRunnable>(), null);
        app.Received(1).Dispose();
    }

    [Test]
    public async Task QuitButtonAndEscapeBindingTargetApplication()
    {
        var app = CreateApp();
        app.Run(Arg.Any<IRunnable>(), null).Returns(info =>
        {
            var window = (Window)info[0];
            var button = FindButton(window, "quit");
            button.InvokeCommand(Command.Accept);
            return null;
        });
        using var error = new StringWriter();
        var result = TuiApplication.Run([], new(false, false, error), () => app);
        await Assert.That(result.IsSuccess).IsTrue();
        app.Received(1).RequestStop();
        await Assert.That(app.Keyboard.KeyBindings.GetCommands(Key.Esc).SequenceEqual(new[] { Command.Quit })).IsTrue();
    }

    [Test]
    [TUnit.Core.Arguments("--help", null)]
    [TUnit.Core.Arguments("", null)]
    [TUnit.Core.Arguments("a", "b")]
    public async Task ArgumentsAreRejectedBeforeCreatingApplication(string first, string? second)
    {
        string[] args = second is null ? [first] : [first, second];
        using var listener = Listen(out var activities, null);
        using var error = new StringWriter();
        var result = TuiApplication.Run(args, new(false, false, error), () => throw new InvalidOperationException());
        await AssertOutcomeAsync(result, TerminalSessionStatus.UnsupportedArguments, (2, Arguments));
        await Assert.That(error.ToString()).IsEqualTo(Arguments + error.NewLine);
        await Assert.That(activities).IsEmpty();
    }

    [Test]
    [TUnit.Core.Arguments(true, false)]
    [TUnit.Core.Arguments(false, true)]
    [TUnit.Core.Arguments(true, true)]
    public async Task RedirectedTerminalIsRejectedBeforeCreatingApplication(bool input, bool output)
    {
        using var listener = Listen(out var activities, null);
        using var error = new StringWriter();
        var result = TuiApplication.Run([], new(input, output, error), () => throw new InvalidOperationException());
        await AssertOutcomeAsync(result, TerminalSessionStatus.NonInteractiveTerminal, (2, Redirected));
        await Assert.That(error.ToString()).IsEqualTo(Redirected + error.NewLine);
        await Assert.That(activities).IsEmpty();
    }

    [Test]
    [TUnit.Core.Arguments(true, false)]
    [TUnit.Core.Arguments(false, true)]
    [TUnit.Core.Arguments(true, true)]
    public async Task ArgumentsTakePrecedenceOverRedirection(bool input, bool output)
    {
        using var listener = Listen(out var activities, null);
        using var error = new StringWriter();
        var result = TuiApplication.Run(["secret"], new(input, output, error), () => throw new InvalidOperationException());
        await AssertOutcomeAsync(result, TerminalSessionStatus.UnsupportedArguments, (2, Arguments));
        await Assert.That(error.ToString()).IsEqualTo(Arguments + error.NewLine);
        await Assert.That(activities).IsEmpty();
    }

    [Test]
    public async Task InitializationFailureStillDisposesApplication()
    {
        var app = CreateApp();
        bool disposed = false;
        app.Init(null).Returns(_ => throw new InvalidOperationException("secret"));
        app.When(x => x.Dispose()).Do(_ => disposed = true);
        using var error = new RecordingWriter(() => disposed);
        var result = TuiApplication.Run([], new(false, false, error), () => app);
        await AssertFailureAsync(result, error);
        await Assert.That(error.CleanupObserved).IsTrue();
        app.Received(1).Init(null);
        app.DidNotReceive().Run(Arg.Any<IRunnable>(), Arg.Any<Func<Exception, bool>?>());
        app.Received(1).Dispose();
    }

    [Test]
    public async Task RunFailureDisposesWindowAndApplicationBeforeDiagnostic()
    {
        var app = CreateApp();
        bool windowDisposing = false, disposed = false, windowDisposedAtAppDispose = false;
        app.Run(Arg.Any<IRunnable>(), null).Returns(info => { var window = (Window)info[0]; window.Disposing += (_, _) => windowDisposing = true; throw new InvalidOperationException("secret"); });
        app.When(x => x.Dispose()).Do(_ => { disposed = true; windowDisposedAtAppDispose = windowDisposing; });
        using var error = new RecordingWriter(() => disposed);
        var result = TuiApplication.Run([], new(false, false, error), () => app);
        await AssertFailureAsync(result, error);
        await Assert.That(windowDisposing).IsTrue();
        await Assert.That(windowDisposedAtAppDispose).IsTrue();
        await Assert.That(error.CleanupObserved).IsTrue();
        app.Received(1).Run(Arg.Any<IRunnable>(), null);
        app.Received(1).Dispose();
    }

    [Test]
    [TUnit.Core.Arguments(true)]
    [TUnit.Core.Arguments(false)]
    public async Task FactoryOrDisposalFailureReturnsFailure(bool factoryFails)
    {
        var app = CreateApp();
        int attempts = 0;
        app.When(x => x.Dispose()).Do(_ => { attempts++; throw new InvalidOperationException("secret"); });
        using var error = new StringWriter();
        var result = TuiApplication.Run([], new(false, false, error), () => factoryFails ? throw new InvalidOperationException("secret") : app);
        await AssertOutcomeAsync(result, TerminalSessionStatus.Failed, (1, Failed));
        await Assert.That(error.ToString()).IsEqualTo(Failed + error.NewLine);
        await Assert.That(attempts).IsEqualTo(factoryFails ? 0 : 1);
        if (factoryFails)
        {
            app.DidNotReceive().Init(null);
            app.DidNotReceive().Run(Arg.Any<IRunnable>(), Arg.Any<Func<Exception, bool>?>());
        }
    }

    [Test]
    [TUnit.Core.Arguments(0, 0, null)]
    [TUnit.Core.Arguments(1, 2, Arguments)]
    [TUnit.Core.Arguments(2, 2, Redirected)]
    [TUnit.Core.Arguments(3, 1, Failed)]
    [TUnit.Core.Arguments(999, 1, Failed)]
    public async Task OutcomeMapsEveryStatusWithoutThrowing(int value, int exitCode, string? diagnostic)
    {
        var status = (TerminalSessionStatus)value;
        await AssertOutcomeAsync(new(status), status, (exitCode, diagnostic));
        await AssertOutcomeAsync(default, TerminalSessionStatus.Completed, (0, null));
    }

    [Test]
    public async Task SessionActivitiesReportCleanupOutcome()
    {
        bool disposed = false, failedDisposed = false;
        var cleanupAtStop = new List<bool>();
        int activitiesCount = 0;
        using var listener = Listen(out var activities, () => cleanupAtStop.Add(activitiesCount++ == 0 ? disposed : failedDisposed));
        var app = CreateApp();
        app.When(x => x.Dispose()).Do(_ => disposed = true);
        using var error = new StringWriter();
        var success = TuiApplication.Run([], new(false, false, error), () => app);
        await Assert.That(disposed).IsTrue();
        await Assert.That(success.IsSuccess).IsTrue();
        var failedApp = CreateApp();
        failedApp.Run(Arg.Any<IRunnable>(), null).Returns(_ => throw new InvalidOperationException("secret"));
        failedApp.When(x => x.Dispose()).Do(_ => failedDisposed = true);
        var failure = TuiApplication.Run([], new(false, false, error), () => failedApp);
        await Assert.That(failedDisposed).IsTrue();
        await Assert.That(failure.IsSuccess).IsFalse();
        await Assert.That(activities.Count).IsEqualTo(2);
        await Assert.That(cleanupAtStop.SequenceEqual(new[] { true, true })).IsTrue();
        foreach (var activity in activities)
        {
            await Assert.That(activity.Source.Name).IsEqualTo("konstitech.DotNetDeck.Tui");
            await Assert.That(activity.OperationName).IsEqualTo("dotnetdeck.tui.session");
            await Assert.That(activity.Kind).IsEqualTo(ActivityKind.Internal);
            await Assert.That(activity.TagObjects).IsEmpty();
        }
        await Assert.That(activities[0].Status).IsEqualTo(ActivityStatusCode.Ok);
        await Assert.That(activities[1].Status).IsEqualTo(ActivityStatusCode.Error);
        await Assert.That(activities[1].StatusDescription).IsEqualTo("terminal_failure");
    }

    [Test]
    [TUnit.Core.Arguments(0)]
    [TUnit.Core.Arguments(1)]
    [TUnit.Core.Arguments(2)]
    public async Task DiagnosticWriterFailurePropagatesWithoutRetry(int path)
    {
        var app = CreateApp();
        bool disposed = false;
        app.When(x => x.Dispose()).Do(_ => disposed = true);
        app.Init(null).Returns(_ => throw new InvalidOperationException("secret"));
        using var error = new ThrowingWriter();
        await Assert.That(() => TuiApplication.Run(path == 0 ? ["arg"] : [], new(path == 1, false, error), () => app)).ThrowsExactly<IOException>();
        await Assert.That(error.Attempts).IsEqualTo(1);
        await Assert.That(disposed).IsEqualTo(path == 2);
    }

    [Test]
    [TUnit.Core.Arguments(0)]
    [TUnit.Core.Arguments(1)]
    [TUnit.Core.Arguments(2)]
    public async Task ProviderOutlivesPendingRequestOnShutdown(int failureMode)
    {
        using var fixture = new TabOneFixture();
        fixture.Project(TabOneFixture.StandardProjectPath, TabOneFixture.StandardProjectProperties);
        string file = fixture.Save("App/Existing.cs", "class Existing {}");
        string solution = fixture.Solution("App/App.csproj");
        WorkspaceNode tree = (await fixture.InspectAsync(solution)).Value!;
        var scanner = Substitute.For<IWorkspaceExplorer>();
        scanner.ListSolutions(Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(_ => ExplorerResult<IReadOnlyList<string>>.Success([solution]));
        scanner.Inspect(Arg.Any<InspectSolutionQuery>(), Arg.Any<CancellationToken>())
            .Returns(_ => ExplorerResult<WorkspaceNode>.Success(tree));
        var editor = new BlockingEditor();
        var app = CreateApp();
        var sentinel = new InvalidOperationException("terminal cleanup sentinel");
        var disposed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Func<bool>? timer = null;
        object timeout = new();
        app.AddTimeout(Arg.Any<TimeSpan>(), Arg.Any<Func<bool>>())
            .Returns(call => { timer = call.Arg<Func<bool>>(); return timeout; });
        app.When(a => a.Dispose()).Do(_ => disposed.TrySetResult());
        if (failureMode == 2) app.When(a => a.RemoveTimeout(timeout)).Do(_ => throw sentinel);
        app.Run(Arg.Any<IRunnable>(), null).Returns(call =>
        {
            var window = (Window)call[0];
            var explorer = FindTree(window);
            bool loaded = SpinWait.SpinUntil(() =>
            {
                timer?.Invoke();
                return explorer.Objects?.Count() == 1;
            }, TimeSpan.FromSeconds(5));
            if (!loaded) throw new TimeoutException("Solution tree did not load.");
            var project = (TreeNode)((TreeNode)explorer.Objects!.Single()).Children.Single();
            explorer.SelectedObject = (TreeNode)project.Children.Single(node => ((WorkspaceNode)((TreeNode)node).Tag!).FullPath == file);
            if (!explorer.NewKeyDownEvent(Key.Enter)) throw new InvalidOperationException("File activation failed.");
            editor.Entered.WaitAsync(TimeSpan.FromSeconds(5)).GetAwaiter().GetResult();
            if (failureMode == 1) throw sentinel;
            return null;
        });
        Task session = Task.Factory.StartNew(() => TuiApplication.RunSession(() => app,
            () => WorkspaceServices.Create(collection =>
            {
                collection.AddSingleton(scanner);
                collection.AddSingleton<IEditor>(_ => editor);
            })), CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
        try
        {
            var opened = await editor.Entered.WaitAsync(TimeSpan.FromSeconds(5));
            await Assert.That(opened.FilePath).IsEqualTo(file);
            await Assert.That(opened.Line).IsEqualTo(1);
            await editor.CancellationObserved.WaitAsync(TimeSpan.FromSeconds(5));
            await disposed.Task.WaitAsync(TimeSpan.FromSeconds(5));
            await Assert.That(session.IsCompleted).IsFalse();
            await Assert.That(editor.IsDisposed).IsFalse();
            editor.Complete();
            if (failureMode == 0) await session.WaitAsync(TimeSpan.FromSeconds(5));
            else
            {
                try
                {
                    await session.WaitAsync(TimeSpan.FromSeconds(5));
                    Assert.Fail("Terminal failure was swallowed.");
                }
                catch (InvalidOperationException thrown)
                {
                    await Assert.That(ReferenceEquals(thrown, sentinel)).IsTrue();
                }
            }
            await Assert.That(editor.IsDisposed).IsTrue();
            app.Received(1).Dispose();
            if (failureMode == 2) app.Received(1).RemoveTimeout(timeout);
        }
        finally
        {
            editor.Complete();
            try { await session.WaitAsync(TimeSpan.FromSeconds(5)); }
            catch (InvalidOperationException) when (failureMode != 0) { }
        }
    }

    private static SolutionTree FindTree(View view)
    {
        if (view is SolutionTree tree) return tree;
        foreach (var child in view.SubViews)
        {
            try { return FindTree(child); }
            catch (InvalidOperationException) { }
        }
        throw new InvalidOperationException("Solution tree not found.");
    }

    private static bool HasExplorer(View view) =>
        view.Title.ToString().Contains("Solution Explorer", StringComparison.Ordinal)
        || view.SubViews.Any(HasExplorer);

    private static bool FindQuit(View view) => view.Id == "quit" || view.SubViews.Any(FindQuit);

    private static Button FindButton(View view, string id)
    {
        if (view is Button button && view.Id == id) return button;
        foreach (var child in view.SubViews)
        {
            if (ContainsButton(child, id)) return FindButton(child, id);
        }
        throw new InvalidOperationException($"Button {id} not found.");
    }

    private static bool ContainsButton(View view, string id) =>
        (view is Button && view.Id == id) || view.SubViews.Any(child => ContainsButton(child, id));


    private static IApplication CreateApp()
    {
        var app = Substitute.For<IApplication>();
        var keyboard = Substitute.For<IKeyboard>();
        keyboard.KeyBindings.Returns(new KeyBindings());
        app.Keyboard.Returns(keyboard);
        app.Init(null).Returns(app);
        return app;
    }

    private static ActivityListener Listen(out List<Activity> activities, Action? stopped)
    {
        var captured = new List<Activity>();
        activities = captured;
        var listener = new ActivityListener { ShouldListenTo = s => s.Name == "konstitech.DotNetDeck.Tui", Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllDataAndRecorded, ActivityStopped = activity => { captured.Add(activity); stopped?.Invoke(); } };
        ActivitySource.AddActivityListener(listener);
        return listener;
    }

    private static async Task AssertOutcomeAsync(TerminalSessionOutcome result, TerminalSessionStatus status, (int ExitCode, string? Diagnostic) expected)
    {
        await Assert.That(result.Status).IsEqualTo(status);
        await Assert.That(result.IsSuccess).IsEqualTo(expected.ExitCode == 0);
        await Assert.That(result.ExitCode).IsEqualTo(expected.ExitCode);
        await Assert.That(result.Diagnostic).IsEqualTo(expected.Diagnostic);
    }

    private static async Task AssertFailureAsync(TerminalSessionOutcome result, StringWriter writer)
    {
        await AssertOutcomeAsync(result, TerminalSessionStatus.Failed, (1, Failed));
        await Assert.That(writer.ToString()).IsEqualTo(Failed + writer.NewLine);
    }


}
