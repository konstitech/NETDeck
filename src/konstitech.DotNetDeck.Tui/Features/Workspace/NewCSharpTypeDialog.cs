using konstitech.DotNetDeck.Domain.Workspace.CSharpTypes;
using Terminal.Gui.ViewBase;
using Terminal.Gui.Views;

namespace konstitech.DotNetDeck.Tui.Features.Workspace;

internal sealed class NewCSharpTypeDialog : Dialog
{
    private readonly OptionSelector _kind = new() { Id = "type-kind", X = 1, Y = 1, Labels = ["class", "record", "interface", "struct"], Value = 0 };
    private readonly TextField _name = new() { Id = "type-name", X = 12, Y = 6, Width = 28 };

    internal NewCSharpTypeDialog()
    {
        Title = "New C# Type";
        Width = 48;
        Height = 13;
        Add(_kind, new Label { X = 1, Y = 6, Text = "Type name" }, _name);
        AddButton(new Button { Id = "cancel-type", Text = "_Cancel" });
        AddButton(new Button { Id = "create-type", Text = "_Create", IsDefault = true });
    }

    internal CSharpTypeDraft? ReadDraft() => Result == 1
        ? new CSharpTypeDraft((CSharpTypeKind)(_kind.Value ?? 0), _name.Text)
        : null;
}
