using System.Xml.Linq;
using konstitech.DotNetDeck.Application.Features.Workspace;

namespace konstitech.DotNetDeck.Infrastructure.Features.Workspace.Browse;

internal static class ProjectMetadataReader
{
    private const string PropsName = "Directory.Build.props";
    private const string TargetsName = "Directory.Build.targets";
    private const string ProjectElement = "Project";
    private const string LegacyNamespace = "http://schemas.microsoft.com/developer/msbuild/2003";
    private const string RootNamespaceProperty = "RootNamespace";
    private const string FrameworkProperty = "TargetFramework";
    private const string FrameworksProperty = "TargetFrameworks";
    private static readonly string[] SupportedSdks = ["Microsoft.NET.Sdk", "Microsoft.NET.Sdk.Web", "Microsoft.NET.Sdk.Worker", "Microsoft.NET.Sdk.Razor", "Microsoft.NET.Sdk.WindowsDesktop"];

    internal static ExplorerResult<ProjectMetadata> Read(string workspaceRoot, string projectFile, CancellationToken cancellationToken)
    {
        if (cancellationToken.IsCancellationRequested) return ExplorerResult<ProjectMetadata>.Failure(ExplorerError.Cancelled);
        ExplorerResult<XDocument> project = ReadDocument(projectFile, ExplorerError.InvalidProject, ExplorerError.WorkspaceLimitExceeded);
        if (!project.IsSuccess) return ExplorerResult<ProjectMetadata>.Failure(project.Error);
        XElement? root = project.Value!.Root;
        if (!ValidRoot(root)) return ExplorerResult<ProjectMetadata>.Failure(ExplorerError.InvalidProject);
        MetadataState state = new();
        string? directory = Path.GetDirectoryName(projectFile);
        ReadNearestBuildFiles(workspaceRoot, directory!, state);
        ApplyDocument(root!, state, true);
        bool sdk = SupportedSdk(root!);
        if (!sdk) state.Namespace = MetadataSlot.Unknown;
        if (root!.Attribute("Sdk") is not null && !sdk) state.Unsupported = true;
        string? nameSpace = ResolveNamespace(state, projectFile, sdk);
        IReadOnlyList<string> frameworks = ResolveFrameworks(state);
        return ExplorerResult<ProjectMetadata>.Success(new ProjectMetadata(projectFile, nameSpace, frameworks));
    }

    private static ExplorerResult<XDocument> ReadDocument(string path, ExplorerError invalid, ExplorerError limit)
    {
        try
        {
            using FileStream stream = File.OpenRead(path);
            if (stream.Length > WorkspaceDocuments.MaximumDocumentSize) return ExplorerResult<XDocument>.Failure(limit);
            using StreamReader reader = new(stream, detectEncodingFromByteOrderMarks: true);
            return WorkspaceDocuments.ReadXml(reader, invalid, limit);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return ExplorerResult<XDocument>.Failure(invalid);
        }
    }

    private static void ReadNearestBuildFiles(string root, string directory, MetadataState state)
    {
        for (string? current = directory; current is not null; current = Path.GetDirectoryName(current))
        {
            if (HasUnsafeOrExisting(Path.Combine(current, TargetsName))) state.Unsupported = true;
            string props = Path.Combine(current, PropsName);
            if (HasUnsafeOrExisting(props))
            {
                if (WorkspacePaths.Check(root, props, false) != ExplorerError.None) { state.Unsupported = true; return; }
                ExplorerResult<XDocument> result = ReadDocument(props, ExplorerError.MetadataUnsupported, ExplorerError.MetadataUnsupported);
                if (!result.IsSuccess || !ValidRoot(result.Value!.Root)) { state.Unsupported = true; return; }
                ApplyDocument(result.Value.Root!, state, false);
                return;
            }
            if (string.Equals(current, root, StringComparison.Ordinal)) return;
        }
        state.Unsupported = true;
    }

    private static bool HasUnsafeOrExisting(string path)
    {
        try { _ = File.GetAttributes(path); return true; }
        catch (FileNotFoundException) { return false; }
        catch (DirectoryNotFoundException) { return false; }
        catch (UnauthorizedAccessException) { return true; }
        catch (IOException) { return true; }
    }

    private static bool ValidRoot(XElement? root) => root is not null && root.Name.LocalName == ProjectElement
        && (root.Name.NamespaceName.Length == 0 || root.Name.NamespaceName == LegacyNamespace);

    private static bool SupportedSdk(XElement root)
    {
        string? sdk = (string?)root.Attribute("Sdk");
        return sdk is not null && SupportedSdks.Contains(sdk, StringComparer.Ordinal);
    }

    private static void ApplyDocument(XElement root, MetadataState state, bool project)
    {
        foreach (XElement element in root.Elements())
        {
            string name = element.Name.LocalName;
            if (name is "Import" or "ImportGroup" or "Choose" or "Sdk") state.Unsupported = true;
            if (name != "PropertyGroup") continue;
            bool conditional = element.Attribute("Condition") is not null;
            foreach (XElement property in element.Elements()) ApplyProperty(property, state, (conditional, project));
        }
    }

    private static void ApplyProperty(XElement property, MetadataState state, (bool Conditional, bool Project) mode)
    {
        string name = property.Name.LocalName;
        if (name is "ImportDirectoryBuildProps" or "ImportDirectoryBuildTargets" or "DirectoryBuildPropsPath" or "DirectoryBuildTargetsPath")
        {
            state.Unsupported = true;
            return;
        }
        if (name is not RootNamespaceProperty and not FrameworkProperty and not FrameworksProperty) return;
        bool unknown = mode.Conditional || property.Attribute("Condition") is not null || property.HasElements || HasExpression(property.Value);
        MetadataSlot slot = unknown ? MetadataSlot.Unknown : new MetadataSlot(true, property.Value.Trim());
        if (name == RootNamespaceProperty) { state.Namespace = slot; if (mode.Project) state.ProjectNamespace = slot; }
        else if (name == FrameworkProperty) state.Framework = slot;
        else state.Frameworks = slot;
    }

    private static bool HasExpression(string value) => value.Contains("$(", StringComparison.Ordinal)
        || value.Contains("@(", StringComparison.Ordinal) || value.Contains("%(", StringComparison.Ordinal);

    private static string? ResolveNamespace(MetadataState state, string path, bool sdk)
    {
        if (state.Unsupported || !sdk) return null;
        if (state.ProjectNamespace is { Known: false }) return null;
        if (state.ProjectNamespace is { Known: true, Value.Length: 0 }) return null;
        if (state.Namespace is { Known: false }) return null;
        if (state.Namespace is { Value.Length: > 0 } slot) return slot.Value;
        return Path.GetFileNameWithoutExtension(path).Replace(' ', '_');
    }

    private static IReadOnlyList<string> ResolveFrameworks(MetadataState state)
    {
        if (state.Unsupported || state.Frameworks is { Known: false }) return [];
        string? plural = state.Frameworks?.Value;
        string? value = string.IsNullOrEmpty(plural) ? state.Framework?.Value : plural;
        if (string.IsNullOrEmpty(value) || state.Frameworks is not { Value.Length: > 0 } && state.Framework is { Known: false }) return [];
        List<string> frameworks = [];
        foreach (string part in value.Split(';'))
        {
            string token = part.Trim();
            if (token.Length == 0) continue;
            if (!ValidFramework(token)) return [];
            if (!frameworks.Contains(token, StringComparer.Ordinal)) frameworks.Add(token);
        }
        return frameworks;
    }

    private static bool ValidFramework(string value)
    {
        bool alphanumeric = false;
        foreach (char character in value)
        {
            if (char.IsAsciiLetterOrDigit(character)) alphanumeric = true;
            else if (character is not '.' and not '-') return false;
        }
        return alphanumeric;
    }

}
