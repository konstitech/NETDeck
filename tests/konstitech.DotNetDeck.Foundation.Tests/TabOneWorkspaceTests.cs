using System.Text;
using konstitech.DotNetDeck.Application.Features.Workspace;
using konstitech.DotNetDeck.Application.Features.Workspace.InspectSolution;
using konstitech.DotNetDeck.Application.Features.Workspace.ListSolutions;
using konstitech.DotNetDeck.Infrastructure.Features.Workspace;
using konstitech.DotNetDeck.Infrastructure.Features.Workspace.Browse;

namespace konstitech.DotNetDeck.Foundation.Tests;

public class TabOneWorkspaceTests
{
    private const int Limit = 4_194_304;

    [Test]
    public async Task VirtualSolutionFoldersAndRealProjectTreeRemainDistinct()
    {
        using var fixture = new TabOneFixture();
        string project = fixture.Project("src/Demo App/Demo App.csproj", "<TargetFramework>net10.0</TargetFramework><Target Name=\"DoNotRun\"><Exec Command=\"touch marker\" /></Target>");
        string second = fixture.Project("src/Other/Other.csproj", "<RootNamespace>Other.Name</RootNamespace><TargetFrameworks>net10.0;net9.0;net10.0</TargetFrameworks>");
        string file = fixture.Save("src/Demo App/Models/Existing.cs", "class Existing { }");
        Directory.CreateDirectory(fixture.At("src/Demo App/Empty"));
        string solution = fixture.Save("workspace.slnx", "<Solution><Folder Name=\"/src/\"><Folder Name=\"/Nested/\"><Project Path=\"src/Demo App/Demo App.csproj\" /></Folder></Folder><Project Path=\"src/Other/Other.csproj\" /></Solution>");
        var result = await fixture.InspectAsync(solution);
        await Assert.That(result.Error).IsEqualTo(ExplorerError.None);
        await Assert.That(result.Value!.Children.Select(node => node.FullPath).SequenceEqual(new[] { project, second })).IsTrue();
        var first = result.Value.Children[0];
        await Assert.That(first.Project!.RootNamespace).IsEqualTo("Demo_App");
        await Assert.That(first.Project.TargetFrameworks.SequenceEqual(new[] { "net10.0" })).IsTrue();
        await Assert.That(first.Children.Select(node => (node.Kind, node.FullPath)).SequenceEqual(new[] { (WorkspaceNodeKind.Directory, fixture.At("src/Demo App/Empty")), (WorkspaceNodeKind.Directory, fixture.At("src/Demo App/Models")), (WorkspaceNodeKind.File, project) })).IsTrue();
        await Assert.That(first.Children[1].Children.Single().FullPath).IsEqualTo(file);
        await Assert.That(result.Value.Children[1].Project!.TargetFrameworks.SequenceEqual(new[] { "net10.0", "net9.0" })).IsTrue();
        await Assert.That(File.Exists(fixture.At("marker"))).IsFalse();
    }

    [Test]
    public async Task DeepVirtualFoldersAreTraversedWithoutCallStackRecursion()
    {
        using var fixture = new TabOneFixture();
        string project = fixture.Project(TabOneFixture.StandardProjectPath, TabOneFixture.StandardProjectProperties);
        var xml = new StringBuilder("<Solution>");
        for (int i = 0; i < 12_000; i++) xml.Append("<Folder Name=\"/F/\">");
        xml.Append("<Project Path=\"App/App.csproj\" />");
        for (int i = 0; i < 12_000; i++) xml.Append("</Folder>");
        string solution = fixture.Save("workspace.slnx", xml.Append("</Solution>").ToString());
        var result = await fixture.InspectAsync(solution);
        await Assert.That(result.Error).IsEqualTo(ExplorerError.None);
        await Assert.That(result.Value!.Children.Single().FullPath).IsEqualTo(project);
    }

    [Test]
    public async Task LegacySolutionQuotesWindowsPathsAndRejectsBadDeclaration()
    {
        using var fixture = new TabOneFixture();
        string project = fixture.Project("src/Demo App/Demo App.csproj", TabOneFixture.StandardProjectProperties);
        const string guid = "{2150E333-8FDC-42A3-9474-1A3956D46DE8}";
        string solution = fixture.Save("workspace.sln", "Microsoft Visual Studio Solution File, Format Version 12.00\nProject(\"" + guid + "\") = \"folder\", \"folder\", \"" + guid + "\"\nProject(\"{FAE04EC0-301F-11D3-BF4B-00C04F79EFBC}\") = \"Demo App\", \"src\\Demo App\\Demo App.csproj\", \"{12345678-1234-1234-1234-123456789012}\"\nEndProject\n");
        await Assert.That((await fixture.InspectAsync(solution)).Value!.Children.Single().FullPath).IsEqualTo(project);
        fixture.Save("workspace.sln", "Microsoft Visual Studio Solution File\nProject(garbled) = bad\n");
        await Assert.That((await fixture.InspectAsync(solution)).Error).IsEqualTo(ExplorerError.InvalidSolution);
    }

    [Test]
    public async Task FailureProjectionPreservesUsableSiblingAndRejectsDtd()
    {
        using var fixture = new TabOneFixture();
        string good = fixture.Project("Good/Good.csproj", TabOneFixture.StandardProjectProperties);
        fixture.Save("Bad/Bad.csproj", "<Project>");
        string solution = fixture.Solution("Good/Good.csproj", "Missing/Missing.csproj", "Bad/Bad.csproj");
        var result = await fixture.InspectAsync(solution);
        await Assert.That(result.Error).IsEqualTo(ExplorerError.None);
        await Assert.That(result.Value!.Children.Count(node => node.Kind == WorkspaceNodeKind.Issue && node.Issue == ExplorerError.InvalidProject)).IsEqualTo(2);
        await Assert.That(result.Value.Children.Single(node => node.Kind == WorkspaceNodeKind.Project).FullPath).IsEqualTo(good);
        fixture.Save("workspace.slnx", "<!DOCTYPE Solution [<!ENTITY x SYSTEM \"file:///etc/passwd\">]><Solution>&x;</Solution>");
        await Assert.That((await fixture.InspectAsync(solution)).Error).IsEqualTo(ExplorerError.InvalidSolution);
        await Assert.That((await fixture.Explorer.Send(new ListSolutionsQuery(fixture.At("absent")), CancellationToken.None)).Error).IsEqualTo(ExplorerError.WorkspaceUnavailable);
    }

    [Test]
    public async Task ProjectReferenceLimitIncludesMissingFilesAndDeduplicatesReferences()
    {
        using var fixture = new TabOneFixture();
        var references = Enumerable.Range(0, 257).Select(i => $"<Project Path=\"Missing/P{i:D3}.csproj\" />").ToArray();
        string solution = fixture.Save("workspace.slnx", "<Solution>" + string.Concat(references.Take(256)) + references[0] + "</Solution>");
        var accepted = await fixture.InspectAsync(solution);
        await Assert.That(accepted.Error).IsEqualTo(ExplorerError.None);
        await Assert.That(accepted.Value!.Children.Count).IsEqualTo(256);
        await Assert.That(accepted.Value.Children.All(node => node.Issue == ExplorerError.InvalidProject)).IsTrue();
        fixture.Save("workspace.slnx", "<Solution>" + string.Concat(references) + "</Solution>");
        var rejected = await fixture.InspectAsync(solution);
        await Assert.That(rejected.Error).IsEqualTo(ExplorerError.WorkspaceLimitExceeded);
        await Assert.That(rejected.Value).IsNull();
    }

    [Test]
    public async Task DocumentPhysicalBytesAcceptExactCapAndRejectNextByte()
    {
        using var fixture = new TabOneFixture();
        fixture.Project(TabOneFixture.StandardProjectPath, TabOneFixture.StandardProjectProperties);
        foreach (string extension in new[] { "slnx", "sln" })
        {
            string baseText = extension == "slnx" ? "<Solution><Project Path=\"App/App.csproj\" /></Solution>" : "Microsoft Visual Studio Solution File\nProject(\"{FAE04EC0-301F-11D3-BF4B-00C04F79EFBC}\") = \"App\", \"App/App.csproj\", \"{12345678-1234-1234-1234-123456789012}\"\n";
            string path = fixture.Save("cap." + extension, baseText + new string(' ', Limit - Encoding.UTF8.GetByteCount(baseText)));
            await Assert.That(new FileInfo(path).Length).IsEqualTo(Limit);
            await Assert.That((await fixture.InspectAsync(path)).Error).IsEqualTo(ExplorerError.None);
            using (var stream = new FileStream(path, FileMode.Append, FileAccess.Write)) stream.WriteByte((byte)' ');
            await Assert.That(new FileInfo(path).Length).IsEqualTo(Limit + 1L);
            var rejected = await fixture.InspectAsync(path);
            await Assert.That(rejected.Error).IsEqualTo(ExplorerError.WorkspaceLimitExceeded);
            await Assert.That(rejected.Value).IsNull();
        }
    }

    [Test]
    public async Task DecodedDocumentBoundaryAppliesAfterXmlRoot()
    {
        const string prefix = "<Solution><Project Path=\"App/App.csproj\" /></Solution>";
        string text = prefix + new string(' ', Limit - prefix.Length);
        await Assert.That(text.Length).IsEqualTo(Limit);
        var accepted = WorkspaceDocuments.ReadXml(new StringReader(text), ExplorerError.InvalidSolution, ExplorerError.WorkspaceLimitExceeded);
        await Assert.That(accepted.Value!.Root!.Name.LocalName).IsEqualTo("Solution");
        var exceeded = WorkspaceDocuments.ReadXml(new StringReader(text + " "), ExplorerError.InvalidSolution, ExplorerError.WorkspaceLimitExceeded);
        await Assert.That(exceeded.Error).IsEqualTo(ExplorerError.WorkspaceLimitExceeded);
        await Assert.That(exceeded.Value).IsNull();
    }

    [Test]
    public async Task Depth64AcceptsLeafAndDepth65RejectsEntireProjection()
    {
        using var fixture = new TabOneFixture();
        fixture.Project(TabOneFixture.StandardProjectPath, TabOneFixture.StandardProjectProperties);
        string solution = fixture.Solution("App/App.csproj");
        string directory = fixture.At("App");
        for (int depth = 1; depth <= 64; depth++) directory = Directory.CreateDirectory(Path.Combine(directory, "a")).FullName;
        string leaf = Path.Combine(directory, "Leaf.cs");
        File.WriteAllText(leaf, "class Leaf {}");
        var accepted = await fixture.InspectAsync(solution);
        await Assert.That(accepted.Error).IsEqualTo(ExplorerError.None);
        var node = accepted.Value!.Children.Single();
        for (int depth = 1; depth <= 64; depth++) node = node.Children.Single(child => child.Kind == WorkspaceNodeKind.Directory);
        await Assert.That(node.Children.Single().FullPath).IsEqualTo(leaf);
        Directory.CreateDirectory(Path.Combine(directory, "a"));
        var rejected = await fixture.InspectAsync(solution);
        await Assert.That(rejected.Error).IsEqualTo(ExplorerError.WorkspaceLimitExceeded);
        await Assert.That(rejected.Value).IsNull();
    }

    [Test]
    public async Task DiscoveryCountsFilteredEntriesAtExactTenThousand()
    {
        using var fixture = new TabOneFixture();
        string solution = fixture.Solution("App/App.csproj");
        for (int i = 0; i < 9_999; i++) fixture.Save($"ignored-{i:D4}.txt", "");
        var accepted = await fixture.Explorer.Send(new ListSolutionsQuery(fixture.Root), CancellationToken.None);
        await Assert.That(accepted.Error).IsEqualTo(ExplorerError.None);
        await Assert.That(accepted.Value!.SequenceEqual(new[] { solution })).IsTrue();
        fixture.Save("one-more.txt", "");
        var rejected = await fixture.Explorer.Send(new ListSolutionsQuery(fixture.Root), CancellationToken.None);
        await Assert.That(rejected.Error).IsEqualTo(ExplorerError.WorkspaceLimitExceeded);
        await Assert.That(rejected.Value).IsNull();
    }

    [Test]
    public async Task ProjectBytesOverCapYieldIssueWhileSiblingRemainsUsable()
    {
        using var fixture = new TabOneFixture();
        const string prefix = "<Project Sdk=\"Microsoft.NET.Sdk\"><PropertyGroup><RootNamespace>App</RootNamespace><TargetFramework>net10.0</TargetFramework></PropertyGroup></Project>";
        string subject = fixture.Save("App/App.csproj", prefix + new string(' ', Limit - prefix.Length));
        string sibling = fixture.Project("Other/Other.csproj", TabOneFixture.StandardProjectProperties);
        string solution = fixture.Solution("App/App.csproj", "Other/Other.csproj");
        await Assert.That(new FileInfo(subject).Length).IsEqualTo(Limit);
        var accepted = await fixture.InspectAsync(solution);
        await Assert.That(accepted.Value!.Children.Single(node => node.FullPath == subject).Project!.TargetFrameworks.Single()).IsEqualTo("net10.0");
        using (var stream = new FileStream(subject, FileMode.Append, FileAccess.Write)) stream.WriteByte((byte)' ');
        var rejected = await fixture.InspectAsync(solution);
        await Assert.That(rejected.Error).IsEqualTo(ExplorerError.None);
        await Assert.That(rejected.Value!.Children.Single(node => node.FullPath == subject).Issue).IsEqualTo(ExplorerError.WorkspaceLimitExceeded);
        await Assert.That(rejected.Value.Children.Single(node => node.FullPath == sibling).Kind).IsEqualTo(WorkspaceNodeKind.Project);
    }

    [Test]
    public async Task PropsByteCapMarksMetadataUnsupportedButKeepsFilesNavigable()
    {
        using var fixture = new TabOneFixture();
        fixture.Project("App/App.csproj", "");
        string file = fixture.Save("App/Existing.cs", "class Existing {}");
        string solution = fixture.Solution("App/App.csproj");
        const string prefix = "<Project><PropertyGroup><RootNamespace>Shared</RootNamespace><TargetFramework>net10.0</TargetFramework></PropertyGroup></Project>";
        string props = fixture.Save("Directory.Build.props", prefix + new string(' ', Limit - prefix.Length));
        await Assert.That(new FileInfo(props).Length).IsEqualTo(Limit);
        await Assert.That((await fixture.InspectAsync(solution)).Value!.Children.Single().Project!.RootNamespace).IsEqualTo("Shared");
        using (var stream = new FileStream(props, FileMode.Append, FileAccess.Write)) stream.WriteByte((byte)' ');
        var project = (await fixture.InspectAsync(solution)).Value!.Children.Single();
        await Assert.That(project.Kind).IsEqualTo(WorkspaceNodeKind.Project);
        await Assert.That(project.Issue).IsEqualTo(ExplorerError.MetadataUnsupported);
        await Assert.That(project.Project!.RootNamespace).IsNull();
        await Assert.That(project.Project.TargetFrameworks).IsEmpty();
        await Assert.That(project.Children.Any(node => node.FullPath == file)).IsTrue();
    }

    [Test]
    public async Task PreCancelledDiscoveryAndInspectReturnNoProjection()
    {
        using var fixture = new TabOneFixture();
        fixture.Project(TabOneFixture.StandardProjectPath, TabOneFixture.StandardProjectProperties);
        string solution = fixture.Solution("App/App.csproj");
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        var list = await fixture.Explorer.Send(new ListSolutionsQuery(fixture.Root), cancelled.Token);
        var inspected = await fixture.Explorer.Send(new InspectSolutionQuery(fixture.Root, solution), cancelled.Token);
        await Assert.That(list.Error).IsEqualTo(ExplorerError.Cancelled);
        await Assert.That(list.Value).IsNull();
        await Assert.That(inspected.Error).IsEqualTo(ExplorerError.Cancelled);
        await Assert.That(inspected.Value).IsNull();
    }

    [Test]
    public async Task QueriesPreserveWorkspaceContentsAndRejectOutsideSolution()
    {
        using var first = new TabOneFixture();
        using var second = new TabOneFixture();
        first.Project(TabOneFixture.StandardProjectPath, TabOneFixture.StandardProjectProperties);
        second.Project(TabOneFixture.StandardProjectPath, TabOneFixture.StandardProjectProperties);
        first.Save("App/sentinel.bin", "first sentinel");
        second.Save("App/sentinel.bin", "second sentinel");
        string own = first.Solution("App/App.csproj");
        string foreign = second.Solution("App/App.csproj");
        var firstBefore = SnapshotWorkspace(first.Root);
        var secondBefore = SnapshotWorkspace(second.Root);

        var listed = await first.Explorer.Send(new ListSolutionsQuery(first.Root), CancellationToken.None);
        var inspected = await first.Explorer.Send(new InspectSolutionQuery(first.Root, own), CancellationToken.None);
        var outside = await first.Explorer.Send(new InspectSolutionQuery(first.Root, foreign), CancellationToken.None);
        var missing = await first.Explorer.Send(default(ListSolutionsQuery), CancellationToken.None);

        await Assert.That(listed.Error).IsEqualTo(ExplorerError.None);
        await Assert.That(inspected.Error).IsEqualTo(ExplorerError.None);
        await Assert.That(outside.Error).IsEqualTo(ExplorerError.PathOutsideWorkspace);
        await Assert.That(outside.Value).IsNull();
        await Assert.That(missing.Error).IsEqualTo(ExplorerError.WorkspaceUnavailable);
        await Assert.That(missing.Value).IsNull();
        await Assert.That(SnapshotWorkspace(first.Root).OrderBy(pair => pair.Key).SequenceEqual(firstBefore.OrderBy(pair => pair.Key))).IsTrue();
        await Assert.That(SnapshotWorkspace(second.Root).OrderBy(pair => pair.Key).SequenceEqual(secondBefore.OrderBy(pair => pair.Key))).IsTrue();
    }

    [Test]
    public async Task EmptyDiscoveryAndInspectionHaveDistinctFailures()
    {
        using var fixture = new TabOneFixture();
        var empty = await fixture.Explorer.Send(new ListSolutionsQuery(fixture.Root), CancellationToken.None);
        await Assert.That(empty.Error).IsEqualTo(ExplorerError.NoSolutions);
        await Assert.That(empty.Value).IsNull();
        string solution = fixture.Save("workspace.slnx", "<Solution />");
        var listed = await fixture.Explorer.Send(new ListSolutionsQuery(fixture.Root), CancellationToken.None);
        await Assert.That(listed.Error).IsEqualTo(ExplorerError.None);
        await Assert.That(listed.Value!.SequenceEqual(new[] { solution })).IsTrue();
        var inspected = await fixture.InspectAsync(solution);
        await Assert.That(inspected.Error).IsEqualTo(ExplorerError.NoProjects);
        await Assert.That(inspected.Value).IsNull();
    }

    [Test]
    public async Task ListedProjectPathErrorsStayLocalAndPreserveBaselineClassification()
    {
        using var fixture = new TabOneFixture();
        string good = fixture.Project(TabOneFixture.StandardProjectPath, TabOneFixture.StandardProjectProperties);
        fixture.Save("Blocked", "not a directory");
        string solution = fixture.Solution("App/App.csproj", "Missing/Missing.csproj", "Blocked/Child.csproj", "../Outside.csproj");
        var inspected = await fixture.InspectAsync(solution);
        await Assert.That(inspected.Error).IsEqualTo(ExplorerError.None);
        await Assert.That(inspected.Value!.Children.Count).IsEqualTo(4);
        await Assert.That(inspected.Value.Children.Single(node => node.FullPath == good).Kind).IsEqualTo(WorkspaceNodeKind.Project);
        foreach (var (relative, error) in new[]
        {
            ("Missing/Missing.csproj", ExplorerError.InvalidProject),
            ("Blocked/Child.csproj", ExplorerError.InvalidProject),
            ("../Outside.csproj", ExplorerError.PathOutsideWorkspace)
        })
        {
            var issue = inspected.Value.Children.Single(node => node.FullPath == Path.GetFullPath(fixture.At(relative)));
            await Assert.That(issue.Kind).IsEqualTo(WorkspaceNodeKind.Issue);
            await Assert.That(issue.Issue).IsEqualTo(error);
            await Assert.That(issue.Project).IsNull();
            await Assert.That(issue.Children).IsEmpty();
        }
    }

    [Test]
    public async Task WorkspacePathCheckRejectsDescendantLinksButPermitsLinkedRoot()
    {
        if (OperatingSystem.IsWindows()) TUnit.Core.Skip.Test("Directory symbolic links require privileges on Windows.");
        using var fixture = new TabOneFixture();
        string target = fixture.At("Target");
        Directory.CreateDirectory(target);
        string normal = fixture.Save("Target/Widget.cs", "class Widget {}");
        string linked = fixture.At("Linked");
        Directory.CreateSymbolicLink(linked, target);
        try
        {
            await Assert.That(WorkspacePaths.Check(fixture.Root, normal, false)).IsEqualTo(ExplorerError.None);
            await Assert.That(WorkspacePaths.Check(fixture.Root, linked, true)).IsEqualTo(ExplorerError.UnsafePath);
            await Assert.That(WorkspacePaths.Check(fixture.Root, Path.Combine(linked, "Widget.cs"), false)).IsEqualTo(ExplorerError.UnsafePath);
            await Assert.That(WorkspacePaths.Check(linked, linked, true)).IsEqualTo(ExplorerError.None);
        }
        finally
        {
            Directory.Delete(linked);
        }
    }

    private static IReadOnlyDictionary<string, string> SnapshotWorkspace(string root)
    {
        var snapshot = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (string directory in Directory.EnumerateDirectories(root, "*", SearchOption.AllDirectories))
            snapshot.Add(Path.GetRelativePath(root, directory), "directory");
        foreach (string file in Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories))
            snapshot.Add(Path.GetRelativePath(root, file), "file:" + Convert.ToHexString(File.ReadAllBytes(file)));
        return snapshot;
    }
}
