using System.Text.RegularExpressions;
using System.Xml.Linq;
using konstitech.DotNetDeck.Application.Features.Workspace;
using konstitech.DotNetDeck.Application.Features.Workspace.InspectSolution;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace konstitech.DotNetDeck.Infrastructure.Features.Workspace.Browse;

public sealed partial class WorkspaceScanner : IWorkspaceExplorer
{
    private const int MaximumEntries = 10_000;
    private const int MaximumProjects = 256;
    private const int MaximumDepth = 64;
    private const string SolutionExtension = ".sln";
    private const string XmlSolutionExtension = ".slnx";
    private const string SolutionFolderGuid = "2150E333-8FDC-42A3-9474-1A3956D46DE8";
    private const string SolutionHeader = "Microsoft Visual Studio Solution File";
    private static readonly string[] ProjectExtensions = [".csproj", ".fsproj", ".vbproj"];
    private static readonly string[] ExcludedDirectories = [".git", ".vs", "bin", "obj"];
    private static readonly StringComparer NameComparer = StringComparer.OrdinalIgnoreCase;
    private static readonly StringComparer PathComparer = OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
    private const string InspectOperation = "inspect";
    private const string ProjectPathStage = "project_path";
    private const string ProjectMetadataStage = "project_metadata";
    private const string ProjectDirectoryStage = "project_directory";
    private const string NestedDirectoryStage = "nested_directory";
    private const string DirectoryLinkStage = "directory_link";
    private static readonly EventId WorkspaceFailureRecovered = new(1100, "WorkspaceFailureRecovered");
    private static readonly Action<ILogger, string, string, string, Exception?> RecoveredFailure =
        LoggerMessage.Define<string, string, string>(LogLevel.Warning, WorkspaceFailureRecovered, "Workspace {Operation} recovered from {ErrorCode} at {Stage}.");
    private readonly ILogger<WorkspaceScanner> logger;
    private readonly Func<string, IEnumerable<string>> enumerateEntries;

    public WorkspaceScanner() : this(NullLogger<WorkspaceScanner>.Instance) { }

    public WorkspaceScanner(ILogger<WorkspaceScanner> logger) : this(logger, Directory.EnumerateFileSystemEntries) { }

    internal WorkspaceScanner(ILogger<WorkspaceScanner> logger, Func<string, IEnumerable<string>> enumerateEntries)
    {
        this.logger = logger;
        this.enumerateEntries = enumerateEntries;
    }

    public ExplorerResult<IReadOnlyList<string>> ListSolutions(string workspaceRoot, CancellationToken cancellationToken)
    {
        if (cancellationToken.IsCancellationRequested) return ExplorerResult<IReadOnlyList<string>>.Failure(ExplorerError.Cancelled);
        try
        {
            List<string> solutions = [];
            int count = 0;
            foreach (string path in enumerateEntries(workspaceRoot))
            {
                if (cancellationToken.IsCancellationRequested) return ExplorerResult<IReadOnlyList<string>>.Failure(ExplorerError.Cancelled);
                if (++count > MaximumEntries) return ExplorerResult<IReadOnlyList<string>>.Failure(ExplorerError.WorkspaceLimitExceeded);
                if (!IsSolution(path) || WorkspacePaths.Check(workspaceRoot, path, false) != ExplorerError.None) continue;
                solutions.Add(path);
            }
            solutions.Sort(ComparePaths);
            return solutions.Count == 0 ? ExplorerResult<IReadOnlyList<string>>.Failure(ExplorerError.NoSolutions)
                : ExplorerResult<IReadOnlyList<string>>.Success(solutions);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return ExplorerResult<IReadOnlyList<string>>.Failure(ExplorerError.WorkspaceUnavailable);
        }
    }

    public ExplorerResult<WorkspaceNode> Inspect(InspectSolutionQuery query, CancellationToken cancellationToken)
    {
        if (cancellationToken.IsCancellationRequested) return ExplorerResult<WorkspaceNode>.Failure(ExplorerError.Cancelled);
        if (!string.Equals(Path.GetDirectoryName(query.SolutionFile), query.WorkspaceRoot, StringComparison.Ordinal))
            return ExplorerResult<WorkspaceNode>.Failure(ExplorerError.PathOutsideWorkspace);
        ExplorerError pathError = WorkspacePaths.Check(query.WorkspaceRoot, query.SolutionFile, false);
        if (pathError != ExplorerError.None) return ExplorerResult<WorkspaceNode>.Failure(pathError);
        ExplorerResult<List<string>> references = ReadSolution(query.SolutionFile);
        if (!references.IsSuccess) return ExplorerResult<WorkspaceNode>.Failure(references.Error);
        return ProjectTree(query, references.Value!, cancellationToken);
    }

    private static ExplorerResult<List<string>> ReadSolution(string path)
    {
        try
        {
            using FileStream stream = File.OpenRead(path);
            if (stream.Length > WorkspaceDocuments.MaximumDocumentSize) return ExplorerResult<List<string>>.Failure(ExplorerError.WorkspaceLimitExceeded);
            using StreamReader reader = new(stream, detectEncodingFromByteOrderMarks: true);
            return string.Equals(Path.GetExtension(path), XmlSolutionExtension, StringComparison.OrdinalIgnoreCase)
                ? ReadXmlSolution(reader) : ReadTextSolution(reader);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return ExplorerResult<List<string>>.Failure(ExplorerError.InvalidSolution);
        }
    }

    private static ExplorerResult<List<string>> ReadXmlSolution(TextReader reader)
    {
        ExplorerResult<XDocument> document = WorkspaceDocuments.ReadXml(reader, ExplorerError.InvalidSolution, ExplorerError.WorkspaceLimitExceeded);
        if (!document.IsSuccess) return ExplorerResult<List<string>>.Failure(document.Error);
        XElement? root = document.Value!.Root;
        if (root is null || root.Name.LocalName != "Solution") return ExplorerResult<List<string>>.Failure(ExplorerError.InvalidSolution);
        List<string> references = [];
        if (!ReadXmlEntries(root, references)) return ExplorerResult<List<string>>.Failure(ExplorerError.InvalidSolution);
        return ExplorerResult<List<string>>.Success(references);
    }

    private static bool ReadXmlEntries(XElement parent, List<string> references)
    {
        Stack<XElement> pending = new();
        PushChildren(parent, pending);
        while (pending.TryPop(out XElement? element))
        {
            if (element.Name.LocalName == "Folder")
            {
                PushChildren(element, pending);
                continue;
            }
            if (element.Name.LocalName != "Project") continue;
            string? path = (string?)element.Attribute("Path");
            if (string.IsNullOrWhiteSpace(path)) return false;
            references.Add(path);
        }
        return true;
    }

    private static void PushChildren(XElement parent, Stack<XElement> pending)
    {
        for (XNode? node = parent.LastNode; node is not null; node = node.PreviousNode)
            if (node is XElement element) pending.Push(element);
    }

    private static ExplorerResult<List<string>> ReadTextSolution(TextReader reader)
    {
        string? line;
        do { line = reader.ReadLine(); } while (line is not null && string.IsNullOrWhiteSpace(line));
        if (line is null || !line.StartsWith(SolutionHeader, StringComparison.Ordinal))
            return ExplorerResult<List<string>>.Failure(ExplorerError.InvalidSolution);
        List<string> references = [];
        while ((line = reader.ReadLine()) is not null)
        {
            string trimmed = line.TrimStart();
            if (!trimmed.StartsWith("Project(", StringComparison.Ordinal)) continue;
            Match match = ProjectLine().Match(trimmed);
            if (!match.Success) return ExplorerResult<List<string>>.Failure(ExplorerError.InvalidSolution);
            if (!string.Equals(match.Groups[1].Value, SolutionFolderGuid, StringComparison.OrdinalIgnoreCase)) references.Add(match.Groups[2].Value);
        }
        return ExplorerResult<List<string>>.Success(references);
    }

    [GeneratedRegex("^Project\\s*\\(\\s*\"\\{([0-9A-Fa-f-]{36})\\}\"\\s*\\)\\s*=\\s*\"[^\"]*\"\\s*,\\s*\"([^\"]+)\"\\s*,\\s*\"\\{[0-9A-Fa-f-]{36}\\}\"\\s*$", RegexOptions.CultureInvariant)]
    private static partial Regex ProjectLine();

    private ExplorerResult<WorkspaceNode> ProjectTree(InspectSolutionQuery query, List<string> references, CancellationToken token)
    {
        List<string> projects = [];
        HashSet<string> unique = new(PathComparer);
        foreach (string reference in references)
        {
            if (token.IsCancellationRequested) return ExplorerResult<WorkspaceNode>.Failure(ExplorerError.Cancelled);
            if (!ProjectExtensions.Contains(Path.GetExtension(reference), StringComparer.OrdinalIgnoreCase)) continue;
            string path = NormalizeReference(query.WorkspaceRoot, reference);
            if (unique.Add(path)) projects.Add(path);
            if (projects.Count > MaximumProjects) return ExplorerResult<WorkspaceNode>.Failure(ExplorerError.WorkspaceLimitExceeded);
        }
        if (projects.Count == 0) return ExplorerResult<WorkspaceNode>.Failure(ExplorerError.NoProjects);
        projects.Sort(ComparePaths);
        HashSet<string> roots = new(projects.Select(path => Path.GetDirectoryName(path)!), PathComparer);
        WorkspaceTraversal traversal = new(query.WorkspaceRoot, roots, token);
        List<WorkspaceNode> nodes = [];
        foreach (string project in projects)
        {
            ExplorerResult<WorkspaceNode> node = ReadProject(project, traversal);
            if (!node.IsSuccess) return ExplorerResult<WorkspaceNode>.Failure(node.Error);
            nodes.Add(node.Value!);
        }
        if (token.IsCancellationRequested) return ExplorerResult<WorkspaceNode>.Failure(ExplorerError.Cancelled);
        return ExplorerResult<WorkspaceNode>.Success(new WorkspaceNode(WorkspaceNodeKind.Solution, query.SolutionFile, nodes));
    }

    private static string NormalizeReference(string root, string reference)
    {
        string converted = reference.Replace('\\', Path.DirectorySeparatorChar).Replace('/', Path.DirectorySeparatorChar);
        if (Path.IsPathRooted(converted) || converted.Contains(':') || converted.Any(char.IsControl)) return Path.Combine(root, "..", Path.GetFileName(converted));
        return Path.GetFullPath(Path.Combine(root, converted));
    }

    private ExplorerResult<WorkspaceNode> ReadProject(string path, WorkspaceTraversal traversal)
    {
        ExplorerError safety = WorkspacePaths.Check(traversal.Root, path, false);
        if (safety != ExplorerError.None) return RecoverProject(path, safety is ExplorerError.FileUnavailable or ExplorerError.DirectoryUnavailable ? ExplorerError.InvalidProject : safety, ProjectPathStage);
        ExplorerResult<ProjectMetadata> metadata = ProjectMetadataReader.Read(path, traversal, logger);
        if (!metadata.IsSuccess)
        {
            if (metadata.Error == ExplorerError.Cancelled) return ExplorerResult<WorkspaceNode>.Failure(metadata.Error);
            return RecoverProject(path, metadata.Error, ProjectMetadataStage);
        }
        string directory = Path.GetDirectoryName(path)!;
        ExplorerResult<IReadOnlyList<WorkspaceNode>> children = Enumerate(directory, 0, traversal);
        if (!children.IsSuccess)
        {
            if (children.Error is ExplorerError.Cancelled or ExplorerError.WorkspaceLimitExceeded) return ExplorerResult<WorkspaceNode>.Failure(children.Error);
            return RecoverProject(path, children.Error, ProjectDirectoryStage);
        }
        ProjectMetadata project = metadata.Value!;
        return ExplorerResult<WorkspaceNode>.Success(new WorkspaceNode(WorkspaceNodeKind.Project, path, children.Value!)
        {
            Project = project,
            Issue = project.RootNamespace is null || project.TargetFrameworks.Count == 0 ? ExplorerError.MetadataUnsupported : ExplorerError.None
        });
    }

    private ExplorerResult<IReadOnlyList<WorkspaceNode>> Enumerate(string directory, int depth, WorkspaceTraversal traversal)
    {
        if (depth > MaximumDepth) return ExplorerResult<IReadOnlyList<WorkspaceNode>>.Failure(ExplorerError.WorkspaceLimitExceeded);
        List<WorkspaceNode> nodes = [];
        try
        {
            foreach (string path in enumerateEntries(directory))
            {
                if (traversal.Token.IsCancellationRequested) return ExplorerResult<IReadOnlyList<WorkspaceNode>>.Failure(ExplorerError.Cancelled);
                if (++traversal.Entries > MaximumEntries) return ExplorerResult<IReadOnlyList<WorkspaceNode>>.Failure(ExplorerError.WorkspaceLimitExceeded);
                (ExplorerError error, WorkspaceNode? node) = ReadEntry(path, depth, traversal);
                if (error != ExplorerError.None) return ExplorerResult<IReadOnlyList<WorkspaceNode>>.Failure(error);
                if (node is not null) nodes.Add(node);
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return ExplorerResult<IReadOnlyList<WorkspaceNode>>.Failure(ExplorerError.DirectoryUnavailable);
        }
        nodes.Sort(CompareNodes);
        return ExplorerResult<IReadOnlyList<WorkspaceNode>>.Success(nodes);
    }

    private (ExplorerError Error, WorkspaceNode? Node) ReadEntry(string path, int depth, WorkspaceTraversal traversal)
    {
        FileAttributes attributes = File.GetAttributes(path);
        bool directory = (attributes & FileAttributes.Directory) != 0;
        if ((attributes & FileAttributes.ReparsePoint) != 0)
            return directory ? RecoverDirectory(path, ExplorerError.UnsafePath, DirectoryLinkStage) : (ExplorerError.None, null);
        if (!directory) return (ExplorerError.None, new WorkspaceNode(WorkspaceNodeKind.File, path, []));
        if (ExcludedDirectories.Contains(Path.GetFileName(path), StringComparer.OrdinalIgnoreCase) || traversal.ProjectRoots.Contains(path))
            return (ExplorerError.None, null);
        ExplorerResult<IReadOnlyList<WorkspaceNode>> children = Enumerate(path, depth + 1, traversal);
        if (children.Error == ExplorerError.DirectoryUnavailable)
            return RecoverDirectory(path, children.Error, NestedDirectoryStage);
        if (!children.IsSuccess) return (children.Error, null);
        return (ExplorerError.None, new WorkspaceNode(WorkspaceNodeKind.Directory, path, children.Value!));
    }

    private ExplorerResult<WorkspaceNode> RecoverProject(string path, ExplorerError error, string stage)
    {
        LogRecoveredFailure(logger, stage, error);
        return ExplorerResult<WorkspaceNode>.Success(new WorkspaceNode(WorkspaceNodeKind.Issue, path, []) { Issue = error });
    }

    private (ExplorerError Error, WorkspaceNode? Node) RecoverDirectory(string path, ExplorerError error, string stage)
    {
        LogRecoveredFailure(logger, stage, error);
        return (ExplorerError.None, new WorkspaceNode(WorkspaceNodeKind.Issue, path, []) { Issue = error });
    }

    internal static void LogRecoveredFailure(ILogger<WorkspaceScanner> logger, string stage, ExplorerError error)
    {
        try { RecoveredFailure(logger, InspectOperation, error.ToString(), stage, null); }
        catch (AggregateException) { }
    }
    private static bool IsSolution(string path) => string.Equals(Path.GetExtension(path), SolutionExtension, StringComparison.OrdinalIgnoreCase)
        || string.Equals(Path.GetExtension(path), XmlSolutionExtension, StringComparison.OrdinalIgnoreCase);
    private static int ComparePaths(string left, string right)
    {
        int result = NameComparer.Compare(Path.GetFileName(left), Path.GetFileName(right));
        return result != 0 ? result : StringComparer.Ordinal.Compare(left, right);
    }
    private static int CompareNodes(WorkspaceNode left, WorkspaceNode right)
    {
        int rank = NodeRank(left.Kind).CompareTo(NodeRank(right.Kind));
        return rank != 0 ? rank : ComparePaths(left.FullPath, right.FullPath);
    }
    private static int NodeRank(WorkspaceNodeKind kind) => kind switch { WorkspaceNodeKind.Directory => 0, WorkspaceNodeKind.File => 1, _ => 2 };
}
