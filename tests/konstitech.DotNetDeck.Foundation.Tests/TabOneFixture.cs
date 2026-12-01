using System.Text;
using konstitech.DotNetDeck.Application.Features.Workspace;
using konstitech.DotNetDeck.Application.Features.Workspace.InspectSolution;
using konstitech.DotNetDeck.Application.Features.Workspace.OpenFile;
using konstitech.DotNetDeck.Infrastructure.Features.Workspace.Browse;
using konstitech.DotNetDeck.Infrastructure.Features.Workspace.CreateCSharpType;
using konstitech.DotNetDeck.Tui.Features.Workspace;
using Microsoft.Extensions.DependencyInjection;
using WorkspaceMediator = konstitech.DotNetDeck.Tui.Generated.Mediator;

namespace konstitech.DotNetDeck.Foundation.Tests;

internal sealed class TabOneFixture : IDisposable
{
    internal const string StandardProjectPath = "App/App.csproj";
    internal const string StandardProjectProperties = "<RootNamespace>App</RootNamespace><TargetFramework>net10.0</TargetFramework>";

    private readonly ServiceProvider _services;
    internal string Root { get; } = Path.Combine(Path.GetTempPath(), "ndk-" + Guid.NewGuid().ToString("N"));
    internal WorkspaceMediator Explorer { get; }

    internal TabOneFixture()
    {
        Directory.CreateDirectory(Root);
        _services = WorkspaceServices.Create(services => services.AddSingleton<IEditor, MissingEditor>());
        Explorer = _services.GetRequiredService<WorkspaceMediator>();
    }

    internal string At(string relative) => Path.Combine(Root, relative.Replace('/', Path.DirectorySeparatorChar));

    internal string Save(string relative, string contents)
    {
        string path = At(relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, contents, new UTF8Encoding(false));
        return path;
    }

    internal string Project(string path, string? properties) =>
        Save(path, "<Project Sdk=\"Microsoft.NET.Sdk\"><PropertyGroup>" + properties + "</PropertyGroup></Project>");

    internal string Solution(params string[] projects) =>
        Save("workspace.slnx", "<Solution>" + string.Concat(projects.Select(path => "<Project Path=\"" + path + "\" />")) + "</Solution>");

    internal ValueTask<ExplorerResult<WorkspaceNode>> InspectAsync(string solution) =>
        Explorer.Send(new InspectSolutionQuery(Root, solution), CancellationToken.None);

    internal async ValueTask<ProjectMetadata> MetadataAsync(string solution, int index) =>
        (await InspectAsync(solution)).Value!.Children[index].Project!;

    public void Dispose()
    {
        _services.Dispose();
        Directory.Delete(Root, true);
    }

}
