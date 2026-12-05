using System.Collections.ObjectModel;
using System.Globalization;
using System.Text;
using konstitech.DotNetDeck.Application.Features.Workspace;
using konstitech.DotNetDeck.Application.Features.Workspace.CreateCSharpType;
using konstitech.DotNetDeck.Application.Features.Workspace.InspectSolution;
using konstitech.DotNetDeck.Application.Features.Workspace.ListSolutions;
using konstitech.DotNetDeck.Application.Features.Workspace.OpenFile;
using konstitech.DotNetDeck.Domain.Workspace.CSharpTypes;
using Terminal.Gui.App;
using Terminal.Gui.Input;
using Terminal.Gui.ViewBase;
using Terminal.Gui.Views;
using WorkspaceMediator = konstitech.DotNetDeck.Tui.Generated.Mediator;

namespace konstitech.DotNetDeck.Tui.Features.Workspace;

internal sealed class SolutionExplorerWindow : Window
{
    private static readonly TimeSpan PollInterval = TimeSpan.FromMilliseconds(25);
    private readonly IApplication _app;
    private readonly WorkspaceMediator _explorer;
    private readonly string _root;
    private readonly CancellationTokenSource _cancellation = new();
    private readonly ListView _choices = new() { Id = "solution-choices", X = 1, Y = 2, Width = Dim.Fill(2), Height = 4, Visible = false };
    private readonly Label _choiceLabel = new() { X = 1, Y = 1, Text = "Choose a solution", Visible = false };
    private readonly Button _openSolution = new() { Id = "open-solution", X = 1, Y = 6, Text = "_Open Solution", Visible = false };
    private readonly Label _status = new() { Id = "explorer-status", X = 1, Y = Pos.AnchorEnd(3), Width = Dim.Fill(2) };
    private readonly Button _newType = new() { Id = "new-type", X = 1, Y = Pos.AnchorEnd(2), Text = "_New C# Type", Enabled = false };
    private readonly Button _reload = new() { Id = "reload", X = 20, Y = Pos.AnchorEnd(2), Text = "_Reload" };
    private readonly SolutionTree _tree;
    private IReadOnlyList<string> _solutions = [];
    private string? _activeSolution;
    private Task? _pending;
    private object? _timer;
    private bool _stopped;

    internal SolutionExplorerWindow(IApplication app, WorkspaceMediator explorer, string workspaceRoot)
    {
        _app = app;
        _explorer = explorer;
        _root = workspaceRoot;
        Title = ".NETDeck";
        Width = Dim.Fill();
        Height = Dim.Fill();
        _tree = new SolutionTree(OpenFile) { Id = "solution-tree", X = 1, Y = 1, Width = Dim.Fill(2), Height = Dim.Fill(4) };
        _tree.SelectionChanged += (_, _) => UpdateControls();
        _newType.Accepting += (_, _) => NewType();
        _reload.Accepting += (_, _) => Discover();
        _openSolution.Accepting += (_, _) => OpenChoice();
        _choices.Accepting += (_, _) => OpenChoice();
        Button quit = new() { Id = "quit", X = Pos.AnchorEnd(12), Y = Pos.AnchorEnd(1), Text = "_Quit" };
        quit.Accepting += (_, _) => _app.RequestStop();
        View page = new() { Title = "Solution Explorer", Width = Dim.Fill(), Height = Dim.Fill() };
        page.Add(_choiceLabel, _choices, _openSolution, _tree, _status, _newType, _reload);
        Tabs tabs = new() { Width = Dim.Fill(), Height = Dim.Fill(2) };
        tabs.Add(page);
        Add(tabs, quit);
    }

    internal void Start() => Discover();

    internal async Task Stop()
    {
        _stopped = true;
        try { StopPolling(); }
        finally
        {
            try { _cancellation.Cancel(); }
            finally { await DisposeAfterWork().ConfigureAwait(false); }
        }
    }

    private void StopPolling()
    {
        object? timer = _timer;
        _timer = null;
        if (timer is not null) _app.RemoveTimeout(timer);
    }

    private async Task DisposeAfterWork()
    {
        try { if (_pending is not null) await _pending.ConfigureAwait(false); }
        finally { _cancellation.Dispose(); }
    }

    protected override bool OnKeyDown(Key key)
    {
        if (key == Key.F2 && _newType.Enabled) { NewType(); return true; }
        return base.OnKeyDown(key);
    }

    private void RunWork<T>(Func<CancellationToken, ValueTask<ExplorerResult<T>>> work, Action<ExplorerResult<T>> completed)
    {
        if (_stopped || _pending is not null) return;
        CancellationToken token = _cancellation.Token;
        Task<ExplorerResult<T>> task = Task.Run(() => work(token).AsTask());
        _pending = task;
        UpdateControls();
        _timer = _app.AddTimeout(PollInterval, () =>
        {
            if (!task.IsCompleted) return true;
            _timer = null;
            _pending = null;
            ExplorerResult<T> result = task.GetAwaiter().GetResult();
            if (!_stopped) completed(result);
            UpdateControls();
            return false;
        });
    }

    private void Discover() => RunWork(token => _explorer.Send(new ListSolutionsQuery(_root), token), Discovered);

    private void Discovered(ExplorerResult<IReadOnlyList<string>> result)
    {
        if (!result.IsSuccess) { _tree.ClearObjects(); _solutions = []; ShowError(result.Error); ShowChooser(false); return; }
        _solutions = result.Value!;
        ShowChooser(_solutions.Count > 1);
        _choices.SetSource(new ObservableCollection<string>(_solutions.Select(static path => DisplayText(Path.GetFileName(path)))));
        if (_activeSolution is not null && _solutions.Contains(_activeSolution, StringComparer.Ordinal)) { Inspect(_activeSolution); return; }
        _activeSolution = null;
        _tree.ClearObjects();
        if (_solutions.Count == 1) Inspect(_solutions[0]);
        else _status.Text = "Choose a solution and select Open Solution.";
    }

    private void ShowChooser(bool visible)
    {
        _choiceLabel.Visible = _choices.Visible = _openSolution.Visible = visible;
        _tree.Y = visible ? 8 : 1;
        _tree.Height = visible ? Dim.Fill(11) : Dim.Fill(4);
    }

    private void OpenChoice()
    {
        if (_pending is not null || _choices.SelectedItem is not int index || index < 0 || index >= _solutions.Count) return;
        Inspect(_solutions[index]);
    }

    private void Inspect(string path)
    {
        _activeSolution = path;
        _tree.ClearObjects();
        _status.Text = "Inspecting solution...";
        InspectSolutionQuery query = new(_root, path);
        RunWork(token => _explorer.Send(query, token), Inspected);
    }

    private void Inspected(ExplorerResult<WorkspaceNode> result)
    {
        if (!result.IsSuccess) { ShowError(result.Error); return; }
        TreeNode root = MakeNode(result.Value!);
        _tree.AddObject(root);
        _tree.Expand(root);
        _tree.SelectedObject = root;
        _status.Text = "Select a file to open, or a project or folder to create a type.";
    }

    private static TreeNode MakeNode(WorkspaceNode node)
    {
        TreeNode treeNode = new() { Text = DisplayText(NodeText(node)), Tag = node };
        foreach (WorkspaceNode child in node.Children) treeNode.Children.Add(MakeNode(child));
        return treeNode;
    }

    private static string NodeText(WorkspaceNode node)
    {
        string name = Path.GetFileName(node.FullPath);
        if (node.Kind == WorkspaceNodeKind.Issue) return $"{name}: {Message(node.Issue)}";
        if (node.Kind != WorkspaceNodeKind.Project || node.Project is null) return name;
        string frameworks = node.Project.TargetFrameworks.Count == 0 ? "frameworks unavailable" : string.Join("; ", node.Project.TargetFrameworks);
        string title = $"{Path.GetFileNameWithoutExtension(name)} ({frameworks})";
        return node.Issue == ExplorerError.None ? title : $"{title}: {Message(node.Issue)}";
    }

    private static string DisplayText(string text)
    {
        const char replacement = '\uFFFD';
        StringBuilder result = new(text.Length);
        foreach (Rune rune in text.EnumerateRunes())
        {
            UnicodeCategory category = Rune.GetUnicodeCategory(rune);
            if (category is UnicodeCategory.Control or UnicodeCategory.Format)
                result.Append(replacement);
            else
                result.Append(rune.ToString());
        }
        return result.ToString();
    }

    private void OpenFile(ITreeNode item)
    {
        if (_pending is not null || item is not TreeNode { Tag: WorkspaceNode node }) return;
        OpenFileCommand command = new(_root, node.FullPath, 1);
        RunWork(token => _explorer.Send(command, token), result => ShowError(result.Error));
    }

    private CSharpTypeTarget? SelectedTarget()
    {
        if (_tree.SelectedObject is not TreeNode { Tag: WorkspaceNode selected } selectedTree) return null;
        if (selected.Kind is not (WorkspaceNodeKind.Project or WorkspaceNodeKind.Directory)) return null;
        ITreeNode? current = selectedTree;
        while (current is not null)
        {
            if (current is TreeNode { Tag: WorkspaceNode { Project: { } project } } && Path.GetExtension(project.ProjectFile).Equals(".csproj", StringComparison.OrdinalIgnoreCase) && !string.IsNullOrEmpty(project.RootNamespace))
            {
                string projectRoot = Path.GetDirectoryName(project.ProjectFile)!;
                string relative = Path.GetRelativePath(projectRoot, selected.Kind == WorkspaceNodeKind.Project ? projectRoot : selected.FullPath);
                return new CSharpTypeTarget(_root, project, relative == "." ? "" : relative.Replace(Path.DirectorySeparatorChar, '/'));
            }
            current = _tree.GetParent(current);
        }
        return null;
    }

    private void NewType()
    {
        CSharpTypeTarget? target = SelectedTarget();
        if (_pending is not null || target is null || _tree.SelectedObject is not TreeNode branch) return;
        using NewCSharpTypeDialog dialog = new();
        _app.Run(dialog);
        CSharpTypeDraft? draft = dialog.ReadDraft();
        _tree.SetFocus();
        if (draft is null) return;
        CreateCSharpTypeCommand command = new(target, draft);
        RunWork(token => _explorer.Send(command, token), result => Created(result, branch));
    }

    private void Created(ExplorerResult<string> result, TreeNode branch)
    {
        if (!result.IsSuccess) { ShowError(result.Error); return; }
        string path = result.Value!;
        for (int i = branch.Children.Count - 1; i >= 0; i--)
            if (branch.Children[i] is TreeNode { Tag: WorkspaceNode node } && node.FullPath == path) branch.Children.RemoveAt(i);
        TreeNode file = MakeNode(new WorkspaceNode(WorkspaceNodeKind.File, path, []));
        int index = 0;
        while (index < branch.Children.Count && CompareNodes(branch.Children[index], file) < 0) index++;
        branch.Children.Insert(index, file);
        _tree.RefreshObject(branch, true);
        _tree.Expand(branch);
        _tree.SelectedObject = file;
        _status.Text = $"Created {DisplayText(Path.GetFileName(path))}.";
        if (_cancellation.IsCancellationRequested) return;
        OpenFileCommand command = new(_root, path, 1);
        RunWork(token => _explorer.Send(command, token), opened =>
        {
            if (!opened.IsSuccess && opened.Error != ExplorerError.Cancelled)
                _status.Text = $"Created {DisplayText(Path.GetFileName(path))}; {Message(opened.Error)}";
        });
    }

    private static int CompareNodes(ITreeNode left, ITreeNode right)
    {
        WorkspaceNode a = (WorkspaceNode)((TreeNode)left).Tag!;
        WorkspaceNode b = (WorkspaceNode)((TreeNode)right).Tag!;
        int kind = (a.Kind == WorkspaceNodeKind.Directory ? 0 : a.Kind == WorkspaceNodeKind.Issue ? 2 : 1).CompareTo(b.Kind == WorkspaceNodeKind.Directory ? 0 : b.Kind == WorkspaceNodeKind.Issue ? 2 : 1);
        if (kind != 0) return kind;
        int name = StringComparer.OrdinalIgnoreCase.Compare(a.FullPath, b.FullPath);
        return name != 0 ? name : StringComparer.Ordinal.Compare(a.FullPath, b.FullPath);
    }

    private void UpdateControls()
    {
        bool idle = !_stopped && _pending is null;
        _reload.Enabled = _openSolution.Enabled = _choices.Enabled = _tree.Enabled = idle;
        _newType.Enabled = idle && SelectedTarget() is not null;
    }

    private void ShowError(ExplorerError error)
    {
        if (error == ExplorerError.Cancelled) return;
        _status.Text = error == ExplorerError.None ? "File opened in Zed." : Message(error);
    }

    private static string Message(ExplorerError error) => error switch
    {
        ExplorerError.WorkspaceUnavailable => "Cannot read the workspace directory. Check permissions and reload.",
        ExplorerError.NoSolutions => "No .slnx or .sln files found. Start .NETDeck in the solution directory or add a solution and reload.",
        ExplorerError.WorkspaceLimitExceeded => "Workspace exceeds the explorer limits. Open a smaller solution.",
        ExplorerError.InvalidSolution => "Cannot read this solution. Fix its file or choose another.",
        ExplorerError.NoProjects => "No supported .NET projects are listed in this solution.",
        ExplorerError.InvalidProject => "Cannot read this project. Check its path and project XML.",
        ExplorerError.MetadataUnsupported => "Project metadata is incomplete or unsupported; check the project and Directory.Build files.",
        ExplorerError.PathOutsideWorkspace => "This path is outside the workspace.",
        ExplorerError.UnsafePath => "This path is linked or cannot be used safely.",
        ExplorerError.DirectoryUnavailable => "This directory is missing or inaccessible. Reload and select an existing directory.",
        ExplorerError.FileUnavailable => "This file is missing or inaccessible. Reload and select an existing file.",
        ExplorerError.UnsupportedProject => "New C# Type requires a C# project with a resolved root namespace.",
        ExplorerError.OutsideProject => "Choose a directory inside the selected project.",
        ExplorerError.InvalidTypeKind => "Choose class, record, interface, or struct.",
        ExplorerError.InvalidTypeName => "Enter a valid C# identifier (1–128 characters) that is also a portable filename.",
        ExplorerError.InvalidNamespace => "The root namespace or a project-relative folder is not a supported C# identifier.",
        ExplorerError.DestinationExists => "A file or directory already has that name. Choose a different type name.",
        ExplorerError.WriteDenied => "Permission denied creating this file. Check directory permissions.",
        ExplorerError.WriteFailed => "Cannot create this file. Check the directory and available disk space.",
        ExplorerError.WriteCleanupFailed => "Cannot complete creation or remove the incomplete file. Inspect the destination before retrying.",
        ExplorerError.InvalidLine => "The editor line must be at least 1.",
        ExplorerError.EditorNotFound => "Zed CLI was not found on PATH. Install it and try again.",
        ExplorerError.EditorLaunchFailed => "Cannot launch the Zed CLI. Check the installation and try again.",
        ExplorerError.EditorNonZeroExit => "Zed did not open the file. Check the Zed installation and try again.",
        ExplorerError.EditorTimedOut => "Zed did not respond in time. Try again.",
        _ => ""
    };
}
