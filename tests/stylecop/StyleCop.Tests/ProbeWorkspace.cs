using System.Text;

namespace konstitech.DotNetDeck.StyleCop.Tests;

internal sealed class ProbeWorkspace : IDisposable
{
    private ProbeWorkspace(string path) => Path = path;

    internal string Path { get; }

    internal static ProbeWorkspace Create(string parentDirectory, string prefix)
    {
        var path = System.IO.Path.Combine(parentDirectory, prefix + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(path);
        return new ProbeWorkspace(path);
    }

    internal void WriteProbe(string repositoryRoot, string source, string fileName)
    {
        foreach (var name in new[] { "global.json", "Directory.Build.props", "Directory.Packages.props", ".editorconfig" })
        {
            File.Copy(System.IO.Path.Combine(repositoryRoot, name), System.IO.Path.Combine(Path, name));
        }

        File.WriteAllText(System.IO.Path.Combine(Path, "Probe.csproj"), "<Project Sdk=\"Microsoft.NET.Sdk\" />", Encoding.UTF8);
        File.WriteAllText(System.IO.Path.Combine(Path, fileName), source, Encoding.UTF8);
    }

    public void Dispose() => Directory.Delete(Path, recursive: true);
}
