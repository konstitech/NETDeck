using System.Text;
using konstitech.DotNetDeck.Application.Features.Workspace;
using konstitech.DotNetDeck.Application.Features.Workspace.CreateCSharpType;

namespace konstitech.DotNetDeck.Infrastructure.Features.Workspace.CreateCSharpType;

public sealed class CSharpFileWriter : ICSharpFileWriter
{
    private const string CSharpProjectExtension = ".csproj";
    private readonly Func<string, Stream> createNew;
    private readonly Action<string> deleteIncomplete;

    public CSharpFileWriter() : this(
        static path => new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None),
        File.Delete) { }

    internal CSharpFileWriter(Func<string, Stream> createNew, Action<string> deleteIncomplete)
    {
        this.createNew = createNew;
        this.deleteIncomplete = deleteIncomplete;
    }

    public ExplorerResult<string> WriteNew(NewCSharpFile file, CancellationToken cancellationToken)
    {
        if (cancellationToken.IsCancellationRequested) return Failure(ExplorerError.Cancelled);
        ExplorerError validation = Validate(file, out string? destination);
        if (validation != ExplorerError.None) return Failure(validation);
        if (cancellationToken.IsCancellationRequested) return Failure(ExplorerError.Cancelled);
        Stream stream;
        try { stream = createNew(destination!); }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return Failure(OpenError(destination!, exception));
        }
        return WriteOwned(stream, destination!, file.Content);
    }

    private static ExplorerError Validate(NewCSharpFile file, out string? destination)
    {
        destination = null;
        string project = file.Target.Project.ProjectFile;
        if (!string.Equals(Path.GetExtension(project), CSharpProjectExtension, StringComparison.OrdinalIgnoreCase))
            return ExplorerError.UnsupportedProject;
        ExplorerError projectError = WorkspacePaths.Check(file.Target.WorkspaceRoot, project, false);
        if (projectError == ExplorerError.PathOutsideWorkspace) return ExplorerError.OutsideProject;
        if (projectError != ExplorerError.None) return projectError;
        string projectDirectory = Path.GetDirectoryName(project)!;
        string relative = file.Target.RelativeDirectory;
        if (!SafeRelative(relative) || !SafeLeaf(file.FileName)) return ExplorerError.OutsideProject;
        string target = relative.Length == 0 ? projectDirectory : Path.Combine(projectDirectory, relative.Replace('/', Path.DirectorySeparatorChar));
        ExplorerError directoryError = WorkspacePaths.Check(projectDirectory, target, true);
        if (directoryError == ExplorerError.PathOutsideWorkspace) return ExplorerError.OutsideProject;
        if (directoryError != ExplorerError.None) return directoryError;
        destination = Path.Combine(target, file.FileName);
        return ExplorerError.None;
    }

    private static bool SafeRelative(string value)
    {
        if (value.Length == 0) return true;
        if (Path.IsPathRooted(value) || value.IndexOfAny(['\\', ':']) >= 0) return false;
        foreach (string part in value.Split('/'))
            if (part is "" or "." or "..") return false;
        return true;
    }

    private static bool SafeLeaf(string value) => value.Length > 0 && value is not "." and not ".."
        && value.IndexOfAny(['/', '\\', ':']) < 0 && !Path.IsPathRooted(value);

    private ExplorerResult<string> WriteOwned(Stream stream, string destination, string content)
    {
        try
        {
            using (stream)
            {
                byte[] bytes = Encoding.UTF8.GetBytes(content);
                stream.Write(bytes);
            }
            return ExplorerResult<string>.Success(destination);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            try { deleteIncomplete(destination); }
            catch (Exception cleanup) when (cleanup is IOException or UnauthorizedAccessException)
            {
                return Failure(ExplorerError.WriteCleanupFailed);
            }
            return Failure(ExplorerError.WriteFailed);
        }
    }

    private static ExplorerError OpenError(string path, Exception exception)
    {
        try { _ = File.GetAttributes(path); return ExplorerError.DestinationExists; }
        catch (Exception check) when (check is IOException or UnauthorizedAccessException) { }
        return exception is UnauthorizedAccessException ? ExplorerError.WriteDenied : ExplorerError.WriteFailed;
    }

    private static ExplorerResult<string> Failure(ExplorerError error) => ExplorerResult<string>.Failure(error);
}
