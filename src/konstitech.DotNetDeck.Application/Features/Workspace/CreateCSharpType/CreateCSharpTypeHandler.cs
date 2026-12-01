using konstitech.DotNetDeck.Domain.Workspace.CSharpTypes;

namespace konstitech.DotNetDeck.Application.Features.Workspace.CreateCSharpType;

internal static class CreateCSharpTypeHandler
{
    private const string CSharpProjectExtension = ".csproj";
    private const string CSharpFileExtension = ".cs";

    internal static ExplorerResult<string> Handle(CreateCSharpTypeCommand command, ICSharpFileWriter writer, CancellationToken cancellationToken)
    {
        if (cancellationToken.IsCancellationRequested) return ExplorerResult<string>.Failure(ExplorerError.Cancelled);
        CSharpTypeTarget target = command.Target;
        if (!string.Equals(Path.GetExtension(target.Project.ProjectFile), CSharpProjectExtension, StringComparison.OrdinalIgnoreCase)
            || target.Project.RootNamespace is null) return ExplorerResult<string>.Failure(ExplorerError.UnsupportedProject);
        if (!ValidRelativeDirectory(target.RelativeDirectory)) return ExplorerResult<string>.Failure(ExplorerError.OutsideProject);
        string nameSpace = target.Project.RootNamespace;
        if (target.RelativeDirectory.Length != 0) nameSpace += "." + target.RelativeDirectory.Replace('/', '.');
        CSharpTypeIssue issue = CSharpType.Render(command.Draft, nameSpace, out string? source);
        if (issue != CSharpTypeIssue.None) return ExplorerResult<string>.Failure(MapIssue(issue));
        return writer.WriteNew(new NewCSharpFile(target, command.Draft.Name + CSharpFileExtension, source!), cancellationToken);
    }

    private static bool ValidRelativeDirectory(string value)
    {
        if (value.Length == 0) return true;
        if (value.IndexOfAny(['\\', ':']) >= 0 || Path.IsPathRooted(value)) return false;
        foreach (string part in value.Split('/'))
            if (part is "" or "." or "..") return false;
        return true;
    }

    private static ExplorerError MapIssue(CSharpTypeIssue issue) => issue switch
    {
        CSharpTypeIssue.InvalidKind => ExplorerError.InvalidTypeKind,
        CSharpTypeIssue.InvalidName => ExplorerError.InvalidTypeName,
        _ => ExplorerError.InvalidNamespace
    };
}
