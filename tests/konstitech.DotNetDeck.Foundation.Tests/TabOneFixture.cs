using System.Text;
using konstitech.DotNetDeck.Application.Features.Workspace;
using konstitech.DotNetDeck.Application.Features.Workspace.InspectSolution;
using konstitech.DotNetDeck.Application.Features.Workspace.OpenFile;
using konstitech.DotNetDeck.Infrastructure.Features.Workspace.Browse;
using konstitech.DotNetDeck.Infrastructure.Features.Workspace.CreateCSharpType;

namespace konstitech.DotNetDeck.Foundation.Tests;

internal sealed class TabOneFixture : IDisposable
{
    internal string Root { get; } = Path.Combine(Path.GetTempPath(), "ndk-" + Guid.NewGuid().ToString("N"));
    internal ExplorerDispatcher Explorer { get; } = new(new WorkspaceScanner(), new CSharpFileWriter(), new MissingEditor());

    internal TabOneFixture() => Directory.CreateDirectory(Root);

    internal string At(string relative) => Path.Combine(Root, relative.Replace('/', Path.DirectorySeparatorChar));

    internal string Save(string relative, string contents)
    {
        string path = At(relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, contents, new UTF8Encoding(false));
        return path;
    }

    internal string Project(string path = "App/App.csproj", string? properties = "<RootNamespace>App</RootNamespace><TargetFramework>net10.0</TargetFramework>") =>
        Save(path, "<Project Sdk=\"Microsoft.NET.Sdk\"><PropertyGroup>" + properties + "</PropertyGroup></Project>");

    internal string Solution(params string[] projects) =>
        Save("workspace.slnx", "<Solution>" + string.Concat(projects.Select(path => "<Project Path=\"" + path + "\" />")) + "</Solution>");

    internal ExplorerResult<WorkspaceNode> Inspect(string solution) => Explorer.Send(new InspectSolutionQuery(Root, solution), CancellationToken.None);

    internal ProjectMetadata Metadata(string solution, int index = 0) => Inspect(solution).Value!.Children[index].Project!;

    public void Dispose() => Directory.Delete(Root, true);

}
