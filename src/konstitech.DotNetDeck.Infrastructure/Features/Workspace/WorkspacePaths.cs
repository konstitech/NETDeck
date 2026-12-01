using konstitech.DotNetDeck.Application.Features.Workspace;

namespace konstitech.DotNetDeck.Infrastructure.Features.Workspace;

internal static class WorkspacePaths
{
    internal static ExplorerError Check(string root, string candidate, bool directory)
    {
        try
        {
            if (!Canonical(root) || !Canonical(candidate) || !Contained(root, candidate, directory))
                return ExplorerError.PathOutsideWorkspace;
            string relative = Path.GetRelativePath(root, candidate);
            string current = root;
            if (relative != ".")
            {
                foreach (string part in relative.Split(Path.DirectorySeparatorChar))
                {
                    current = Path.Combine(current, part);
                    ExplorerError error = CheckAttributes(current, current != candidate || directory, allowLink: false);
                    if (error != ExplorerError.None) return error;
                }
                return ExplorerError.None;
            }
            return CheckAttributes(root, true, allowLink: true);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return directory ? ExplorerError.DirectoryUnavailable : ExplorerError.FileUnavailable;
        }
    }

    private static bool Canonical(string path) =>
        Path.IsPathFullyQualified(path) && string.Equals(Path.GetFullPath(path), path, StringComparison.Ordinal);

    private static bool Contained(string root, string candidate, bool directory)
    {
        if (directory && string.Equals(root, candidate, StringComparison.Ordinal)) return true;
        string prefix = Path.EndsInDirectorySeparator(root) ? root : root + Path.DirectorySeparatorChar;
        return candidate.StartsWith(prefix, StringComparison.Ordinal);
    }

    private static ExplorerError CheckAttributes(string path, bool directory, bool allowLink)
    {
        FileAttributes attributes;
        try { attributes = File.GetAttributes(path); }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return directory ? ExplorerError.DirectoryUnavailable : ExplorerError.FileUnavailable;
        }
        if (!allowLink && (attributes & FileAttributes.ReparsePoint) != 0) return ExplorerError.UnsafePath;
        bool isDirectory = (attributes & FileAttributes.Directory) != 0;
        if (isDirectory != directory) return directory ? ExplorerError.DirectoryUnavailable : ExplorerError.FileUnavailable;
        return ExplorerError.None;
    }
}
