using konstitech.DotNetDeck.Application.Features.Workspace;
using konstitech.DotNetDeck.Application.Features.Workspace.CreateCSharpType;
using konstitech.DotNetDeck.Application.Features.Workspace.InspectSolution;
using konstitech.DotNetDeck.Application.Features.Workspace.OpenFile;
using konstitech.DotNetDeck.Infrastructure.Features.Workspace.Browse;
using konstitech.DotNetDeck.Infrastructure.Features.Workspace.CreateCSharpType;
using konstitech.DotNetDeck.Tui.Features.Workspace;
using Microsoft.Extensions.DependencyInjection;
using NSubstitute;
using Terminal.Gui.App;
using Terminal.Gui.Input;
using Terminal.Gui.ViewBase;
using Terminal.Gui.Views;

namespace konstitech.DotNetDeck.Foundation.Tests;

public class TabOneUiTests
{
    [Test]
    public async Task SingleSolutionLoadsTreeAndSelectingProjectEnablesScaffolding()
    {
        using var fixture = new TabOneFixture();
        fixture.Project(TabOneFixture.StandardProjectPath, TabOneFixture.StandardProjectProperties);
        string existing = fixture.Save("App/Existing.cs", "class Existing { }");
        fixture.Solution("App/App.csproj");
        var app = Substitute.For<IApplication>();
        Func<bool>? timer = null;
        app.AddTimeout(Arg.Any<TimeSpan>(), Arg.Any<Func<bool>>()).Returns(call => { timer = call.Arg<Func<bool>>(); return new object(); });
        var editor = new CapturingEditor();
        using var services = WorkspaceServices.Create(collection => collection.AddSingleton<IEditor>(editor));
        using var window = new SolutionExplorerWindow(app, services.GetRequiredService<konstitech.DotNetDeck.Tui.Generated.Mediator>(), fixture.Root);
        try
        {
            window.Start();
            var tree = Find<SolutionTree>(window, "solution-tree");
            await PumpUntil(() => tree.Objects?.Any() == true, () => timer?.Invoke());
            var root = (TreeNode)tree.Objects!.Single();
            var project = (TreeNode)root.Children.Single();
            await Assert.That(root.Tag is WorkspaceNode { Kind: WorkspaceNodeKind.Solution }).IsTrue();
            await Assert.That(project.Text.ToString()).IsEqualTo("App (net10.0)");
            await Assert.That(((TreeNode)project.Children.Single(node => ((WorkspaceNode)((TreeNode)node).Tag!).Kind == WorkspaceNodeKind.File && ((WorkspaceNode)((TreeNode)node).Tag!).FullPath == existing)).Text.ToString()).IsEqualTo("Existing.cs");
            tree.SelectedObject = project;
            await Assert.That(Find<Button>(window, "new-type").Enabled).IsTrue();
            await Assert.That(Find<Button>(window, "quit").Text.ToString()).IsEqualTo("_Quit");
        }
        finally { await window.Stop(); }
    }

    [Test]
    public async Task ChooserWaitsForExplicitSelectionAndBadChoiceKeepsControls()
    {
        using var fixture = new TabOneFixture();
        fixture.Save("A.slnx", "<Solution>");
        fixture.Project(TabOneFixture.StandardProjectPath, TabOneFixture.StandardProjectProperties);
        fixture.Save("Z.slnx", "<Solution><Project Path=\"App/App.csproj\" /></Solution>");
        var app = Substitute.For<IApplication>();
        Func<bool>? timer = null;
        app.AddTimeout(Arg.Any<TimeSpan>(), Arg.Any<Func<bool>>()).Returns(call => { timer = call.Arg<Func<bool>>(); return new object(); });
        using var services = WorkspaceServices.Create(collection => collection.AddSingleton<IEditor>(new CapturingEditor()));
        using var window = new SolutionExplorerWindow(app, services.GetRequiredService<konstitech.DotNetDeck.Tui.Generated.Mediator>(), fixture.Root);
        try
        {
            window.Start();
            var choices = Find<ListView>(window, "solution-choices");
            await PumpUntil(() => choices.Source?.Count == 2, () => timer?.Invoke());
            var tree = Find<SolutionTree>(window, "solution-tree");
            await Assert.That(tree.Objects?.Count() ?? 0).IsEqualTo(0);
            choices.SelectedItem = 0;
            Find<Button>(window, "open-solution").InvokeCommand(Command.Accept);
            await PumpUntil(() => Find<Label>(window, "explorer-status").Text.ToString().Contains("Cannot read this solution", StringComparison.Ordinal), () => timer?.Invoke());
            await Assert.That(choices.Visible).IsTrue();
            await Assert.That(Find<Button>(window, "reload").Enabled).IsTrue();
            await Assert.That(Find<Button>(window, "quit").Enabled).IsTrue();
            choices.SelectedItem = 1;
            Find<Button>(window, "open-solution").InvokeCommand(Command.Accept);
            await PumpUntil(() => tree.Objects?.Count() == 1, () => timer?.Invoke());
            await Assert.That(((WorkspaceNode)((TreeNode)tree.Objects!.Single()).Tag!).FullPath).IsEqualTo(fixture.At("Z.slnx"));
        }
        finally { await window.Stop(); }
    }

    [Test]
    [TUnit.Core.Arguments(ExplorerError.None)]
    [TUnit.Core.Arguments(ExplorerError.EditorLaunchFailed)]
    public async Task ModalCancellationDoesNotWriteOrOpenAndConfirmationSelectsCommittedFile(ExplorerError editorError)
    {
        using var fixture = new TabOneFixture();
        fixture.Project(TabOneFixture.StandardProjectPath, TabOneFixture.StandardProjectProperties);
        fixture.Solution("App/App.csproj");
        var editor = new CapturingEditor { Error = editorError };
        var app = Substitute.For<IApplication>();
        Func<bool>? timer = null;
        app.AddTimeout(Arg.Any<TimeSpan>(), Arg.Any<Func<bool>>()).Returns(call => { timer = call.Arg<Func<bool>>(); return new object(); });
        bool confirm = false;
        app.Run(Arg.Any<IRunnable>(), null).Returns(call =>
        {
            var dialog = (NewCSharpTypeDialog)call[0];
            if (confirm)
            {
                Find<TextField>(dialog, "type-name").Text = "Widget";
                dialog.Buttons.Single(button => button.Id == "create-type").InvokeCommand(Command.Accept);
            }
            else dialog.Buttons.Single(button => button.Id == "cancel-type").InvokeCommand(Command.Accept);
            return null;
        });
        using var services = WorkspaceServices.Create(collection => collection.AddSingleton<IEditor>(editor));
        using var window = new SolutionExplorerWindow(app, services.GetRequiredService<konstitech.DotNetDeck.Tui.Generated.Mediator>(), fixture.Root);
        try
        {
            window.Start();
            var tree = Find<SolutionTree>(window, "solution-tree");
            await PumpUntil(() => tree.Objects?.Count() == 1, () => timer?.Invoke());
            var project = (TreeNode)((TreeNode)tree.Objects!.Single()).Children.Single();
            tree.SelectedObject = project;
            var button = Find<Button>(window, "new-type");
            button.InvokeCommand(Command.Accept);
            await Assert.That(File.Exists(fixture.At("App/Widget.cs"))).IsFalse();
            await Assert.That(editor.Calls).IsEmpty();
            confirm = true;
            tree.SelectedObject = project;
            button.InvokeCommand(Command.Accept);
            await PumpUntil(() => editor.Calls.Count == 1, () => timer?.Invoke());
            await Assert.That(File.ReadAllText(fixture.At("App/Widget.cs"))).IsEqualTo("namespace App;\n\npublic class Widget\n{\n}\n");
            await Assert.That(((WorkspaceNode)((TreeNode)tree.SelectedObject!).Tag!).FullPath).IsEqualTo(fixture.At("App/Widget.cs"));
            await Assert.That(editor.Calls.Single().Line).IsEqualTo(1);
            await PumpUntil(() => Find<Button>(window, "reload").Enabled, () => timer?.Invoke());
            string expectedStatus = editorError == ExplorerError.None
                ? "Created Widget.cs."
                : "Created Widget.cs; Cannot launch the Zed CLI. Check the installation and try again.";
            await Assert.That(Find<Label>(window, "explorer-status").Text.ToString()).IsEqualTo(expectedStatus);
        }
        finally { await window.Stop(); }
    }

    [Test]
    public async Task FailedCleanupShowsErrorWithoutPublishingPartialFileInTree()
    {
        using var fixture = new TabOneFixture();
        fixture.Project(TabOneFixture.StandardProjectPath, TabOneFixture.StandardProjectProperties);
        fixture.Solution("App/App.csproj");
        var editor = new CapturingEditor();
        var app = Substitute.For<IApplication>();
        Func<bool>? timer = null;
        app.AddTimeout(Arg.Any<TimeSpan>(), Arg.Any<Func<bool>>()).Returns(call => { timer = call.Arg<Func<bool>>(); return new object(); });
        app.Run(Arg.Any<IRunnable>(), null).Returns(call =>
        {
            var dialog = (NewCSharpTypeDialog)call[0];
            Find<TextField>(dialog, "type-name").Text = "Widget";
            dialog.Buttons.Single(button => button.Id == "create-type").InvokeCommand(Command.Accept);
            return null;
        });
        int deletes = 0;
        var writer = new CSharpFileWriter(TabOneScaffoldingTests.OpenPartialFile, _ => { deletes++; throw new UnauthorizedAccessException(); });
        using var services = WorkspaceServices.Create(collection =>
        {
            collection.AddSingleton<ICSharpFileWriter>(writer);
            collection.AddSingleton<IEditor>(editor);
        });
        using var window = new SolutionExplorerWindow(app, services.GetRequiredService<konstitech.DotNetDeck.Tui.Generated.Mediator>(), fixture.Root);
        try
        {
            window.Start();
            var tree = Find<SolutionTree>(window, "solution-tree");
            await PumpUntil(() => tree.Objects?.Count() == 1, () => timer?.Invoke());
            var project = (TreeNode)((TreeNode)tree.Objects!.Single()).Children.Single();
            tree.SelectedObject = project;
            Find<Button>(window, "new-type").InvokeCommand(Command.Accept);
            await PumpUntil(() => Find<Label>(window, "explorer-status").Text.ToString().Contains("Cannot complete creation or remove the incomplete file", StringComparison.Ordinal), () => timer?.Invoke());
            await Assert.That(deletes).IsEqualTo(1);
            await Assert.That(File.ReadAllText(fixture.At("App/Widget.cs"))).IsEqualTo("partial\n");
            await Assert.That(project.Children.Any(node => ((WorkspaceNode)((TreeNode)node).Tag!).FullPath == fixture.At("App/Widget.cs"))).IsFalse();
            await Assert.That(editor.Calls).IsEmpty();
        }
        finally { await window.Stop(); }
    }

    [Test]
    public async Task ExplicitFileOpenDoesNotBlockAndStopAwaitsEditor()
    {
        using var fixture = new TabOneFixture();
        fixture.Project(TabOneFixture.StandardProjectPath, TabOneFixture.StandardProjectProperties);
        string file = fixture.Save("App/Existing.cs", "class Existing {}");
        fixture.Solution("App/App.csproj");
        var editor = new BlockingEditor();
        var app = Substitute.For<IApplication>();
        Func<bool>? timer = null;
        object timeout = new();
        app.AddTimeout(Arg.Any<TimeSpan>(), Arg.Any<Func<bool>>()).Returns(call => { timer = call.Arg<Func<bool>>(); return timeout; });
        using var services = WorkspaceServices.Create(collection => collection.AddSingleton<IEditor>(editor));
        using var window = new SolutionExplorerWindow(app, services.GetRequiredService<konstitech.DotNetDeck.Tui.Generated.Mediator>(), fixture.Root);
        Task? stopping = null;
        try
        {
            window.Start();
            var tree = Find<SolutionTree>(window, "solution-tree");
            await PumpUntil(() => tree.Objects?.Count() == 1, () => timer?.Invoke());
            var project = (TreeNode)((TreeNode)tree.Objects!.Single()).Children.Single();
            tree.SelectedObject = (TreeNode)project.Children.Single(node => ((WorkspaceNode)((TreeNode)node).Tag!).FullPath == file);
            await Assert.That(tree.NewKeyDownEvent(Key.Enter)).IsTrue();
            var entered = await editor.Entered.WaitAsync(TimeSpan.FromSeconds(5));
            await Assert.That(entered.WorkspaceRoot).IsEqualTo(fixture.Root);
            await Assert.That(entered.FilePath).IsEqualTo(file);
            await Assert.That(entered.Line).IsEqualTo(1);
            await Assert.That(editor.Calls).IsEqualTo(1);
            await Assert.That(Find<Button>(window, "reload").Enabled).IsFalse();
            await Assert.That(timer!()).IsTrue();
            await Assert.That(Find<Button>(window, "reload").Enabled).IsFalse();
            string status = Find<Label>(window, "explorer-status").Text.ToString();
            stopping = window.Stop();
            await editor.CancellationObserved.WaitAsync(TimeSpan.FromSeconds(5));
            app.Received(1).RemoveTimeout(timeout);
            await Assert.That(stopping.IsCompleted).IsFalse();
            editor.Complete();
            await stopping.WaitAsync(TimeSpan.FromSeconds(5));
            await Assert.That(Find<Label>(window, "explorer-status").Text.ToString()).IsEqualTo(status);
        }
        finally
        {
            editor.Complete();
            if (stopping is null) await window.Stop();
            else await stopping;
        }
    }

    private static async Task PumpUntil(Func<bool> complete, Action poll)
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        using var ticker = new PeriodicTimer(TimeSpan.FromMilliseconds(10));
        while (!complete())
        {
            poll();
            if (!complete()) await ticker.WaitForNextTickAsync(deadline.Token);
        }
    }

    private static T Find<T>(View view, string id) where T : View
    {
        if (view is T match && view.Id == id) return match;
        foreach (var child in view.SubViews)
        {
            try { return Find<T>(child, id); }
            catch (InvalidOperationException) { }
        }
        throw new InvalidOperationException($"Missing control: {id}");
    }

}
