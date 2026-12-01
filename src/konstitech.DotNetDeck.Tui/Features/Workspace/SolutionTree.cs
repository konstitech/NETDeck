using konstitech.DotNetDeck.Application.Features.Workspace.InspectSolution;
using Terminal.Gui.Input;
using Terminal.Gui.Views;

namespace konstitech.DotNetDeck.Tui.Features.Workspace;

internal sealed class SolutionTree(Action<ITreeNode> activateFile) : TreeView
{
    protected override bool OnKeyDown(Key key)
    {
        if (key == Key.Enter && SelectedObject is TreeNode { Tag: WorkspaceNode { Kind: WorkspaceNodeKind.File } } file)
        {
            activateFile(file);
            return true;
        }
        return base.OnKeyDown(key);
    }

    protected override bool OnMouseEvent(Mouse mouse)
    {
        const MouseFlags clicks = MouseFlags.LeftButtonClicked | MouseFlags.LeftButtonDoubleClicked | MouseFlags.LeftButtonTripleClicked;
        if ((mouse.Flags & clicks) != 0 && mouse.Position is { } position && GetObjectOnRow(position.Y) is TreeNode { Tag: WorkspaceNode { Kind: WorkspaceNodeKind.File } } file)
        {
            SelectedObject = file;
            if ((mouse.Flags & MouseFlags.LeftButtonClicked) != 0)
                activateFile(file);
            return true;
        }
        return base.OnMouseEvent(mouse);
    }
}
