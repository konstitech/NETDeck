using System.Text;
using konstitech.DotNetDeck.Application.Features.Workspace;
using konstitech.DotNetDeck.Application.Features.Workspace.CreateCSharpType;
using konstitech.DotNetDeck.Application.Features.Workspace.OpenFile;
using konstitech.DotNetDeck.Domain.Workspace.CSharpTypes;
using konstitech.DotNetDeck.Infrastructure.Features.Workspace.Browse;
using konstitech.DotNetDeck.Infrastructure.Features.Workspace.CreateCSharpType;

namespace konstitech.DotNetDeck.Foundation.Tests;

public class TabOneScaffoldingTests
{
    [Test]
    public async Task FourKindsCreateExactUtf8SourceInNestedAndRootFolders()
    {
        using var fixture = new TabOneFixture();
        fixture.Project("Project With Spaces/Project With Spaces.csproj", "<RootNamespace>Company.App</RootNamespace><TargetFramework>net10.0</TargetFramework>");
        Directory.CreateDirectory(fixture.At("Project With Spaces/Models/Inputs"));
        string solution = fixture.Solution("Project With Spaces/Project With Spaces.csproj");
        var metadata = fixture.Metadata(solution);
        var cases = new[] { (CSharpTypeKind.Class, "Widget", "", "Company.App", "class"), (CSharpTypeKind.Record, "RecordA", "Models/Inputs", "Company.App.Models.Inputs", "record"), (CSharpTypeKind.Interface, "IRunner", "Models/Inputs", "Company.App.Models.Inputs", "interface"), (CSharpTypeKind.Struct, "Point", "", "Company.App", "struct") };
        foreach (var (kind, name, folder, ns, keyword) in cases)
        {
            var result = Create(fixture, new(fixture.Root, metadata, folder), new(kind, name));
            string expected = fixture.At("Project With Spaces/" + (folder.Length == 0 ? "" : folder + "/") + name + ".cs");
            await Assert.That(result.Error).IsEqualTo(ExplorerError.None);
            await Assert.That(result.Value).IsEqualTo(expected);
            await Assert.That(File.ReadAllBytes(expected).SequenceEqual(Encoding.UTF8.GetBytes($"namespace {ns};\n\npublic {keyword} {name}\n{{\n}}\n"))).IsTrue();
        }
        await Assert.That(Directory.GetFiles(fixture.At("Project With Spaces"), "*.cs", SearchOption.AllDirectories).Length).IsEqualTo(4);
    }

    [Test]
    public async Task TypeName128AcceptedAnd129RejectedWithoutChangingAcceptedFile()
    {
        using var fixture = new TabOneFixture();
        fixture.Project();
        var metadata = fixture.Metadata(fixture.Solution("App/App.csproj"));
        string name = "A" + new string('b', 127);
        var accepted = Create(fixture, new(fixture.Root, metadata, ""), new(CSharpTypeKind.Class, name));
        await Assert.That(accepted.Error).IsEqualTo(ExplorerError.None);
        byte[] before = File.ReadAllBytes(accepted.Value!);
        await Assert.That(Encoding.UTF8.GetString(before)).IsEqualTo($"namespace App;\n\npublic class {name}\n{{\n}}\n");
        var rejected = Create(fixture, new(fixture.Root, metadata, ""), new(CSharpTypeKind.Class, name + "b"));
        await Assert.That(rejected.Error).IsEqualTo(ExplorerError.InvalidTypeName);
        await Assert.That(rejected.Value).IsNull();
        await Assert.That(File.Exists(fixture.At("App/" + name + "b.cs"))).IsFalse();
        await Assert.That(File.ReadAllBytes(accepted.Value!).SequenceEqual(before)).IsTrue();
    }

    [Test]
    public async Task InvalidNamesAndFoldersNeverCreateFiles()
    {
        using var fixture = new TabOneFixture();
        fixture.Project();
        var metadata = fixture.Metadata(fixture.Solution("App/App.csproj"));
        foreach (string? name in new string?[] { null, "", "class", "CON", "@Foo", "2Foo", "Foo.cs", "A/B" })
        {
            var rejected = Create(fixture, new(fixture.Root, metadata, ""), new(CSharpTypeKind.Class, name));
            await Assert.That(rejected.Error).IsEqualTo(ExplorerError.InvalidTypeName);
            await Assert.That(rejected.Value).IsNull();
        }
        foreach (string folder in new[] { "../App-Elsewhere", "Models/../Inputs", "Models\\Inputs", "/tmp", "Models//Inputs" })
        {
            var rejected = Create(fixture, new(fixture.Root, metadata, folder), new(CSharpTypeKind.Class, "Widget"));
            await Assert.That(rejected.Error).IsEqualTo(ExplorerError.OutsideProject);
        }
        Directory.CreateDirectory(fixture.At("App/Invalid-Folder"));
        await Assert.That(Create(fixture, new(fixture.Root, metadata, "Invalid-Folder"), new(CSharpTypeKind.Class, "Widget")).Error).IsEqualTo(ExplorerError.InvalidNamespace);
        await Assert.That(Create(fixture, new(fixture.Root, metadata with { RootNamespace = "App..Bad" }, ""), new(CSharpTypeKind.Class, "Widget")).Error).IsEqualTo(ExplorerError.InvalidNamespace);
        await Assert.That(Create(fixture, new(fixture.Root, metadata, ""), new((CSharpTypeKind)99, "Widget")).Error).IsEqualTo(ExplorerError.InvalidTypeKind);
        await Assert.That(Directory.GetFiles(fixture.At("App"), "*.cs", SearchOption.AllDirectories)).IsEmpty();
    }

    [Test]
    public async Task ExistingFileAndDirectoryNeverOverwriteAndParallelCreateHasOneWinner()
    {
        using var fixture = new TabOneFixture();
        fixture.Project();
        var metadata = fixture.Metadata(fixture.Solution("App/App.csproj"));
        string existing = fixture.Save("App/Existing.cs", "original\n");
        Directory.CreateDirectory(fixture.At("App/Directory.cs"));
        await Assert.That(Create(fixture, new(fixture.Root, metadata, ""), new(CSharpTypeKind.Class, "Existing")).Error).IsEqualTo(ExplorerError.DestinationExists);
        await Assert.That(Create(fixture, new(fixture.Root, metadata, ""), new(CSharpTypeKind.Class, "Directory")).Error).IsEqualTo(ExplorerError.DestinationExists);
        await Assert.That(File.ReadAllText(existing)).IsEqualTo("original\n");
        using var barrier = new Barrier(2);
        var writer = new CSharpFileWriter(
            path =>
            {
                if (!barrier.SignalAndWait(TimeSpan.FromSeconds(5))) throw new TimeoutException("Concurrent writers did not reach acquisition together.");
                return new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
            },
            File.Delete);
        var explorer = new ExplorerDispatcher(new WorkspaceScanner(), writer, new UnexpectedEditorCall());
        var target = new CSharpTypeTarget(fixture.Root, metadata, "");
        var first = Task.Factory.StartNew(() => explorer.Send(new CreateCSharpTypeCommand(target, new(CSharpTypeKind.Class, "Concurrent")), CancellationToken.None), CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
        var second = Task.Factory.StartNew(() => explorer.Send(new CreateCSharpTypeCommand(target, new(CSharpTypeKind.Struct, "Concurrent")), CancellationToken.None), CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
        var results = await Task.WhenAll(first, second);
        await Assert.That(results.Count(result => result.IsSuccess)).IsEqualTo(1);
        await Assert.That(results.Count(result => result.Error == ExplorerError.DestinationExists)).IsEqualTo(1);
        string expected = results[0].IsSuccess ? "class" : "struct";
        string destination = fixture.At("App/Concurrent.cs");
        string contents = $"namespace App;\n\npublic {expected} Concurrent\n{{\n}}\n";
        await Assert.That(File.ReadAllText(destination)).IsEqualTo(contents);
        var replay = Create(fixture, target, new(results[0].IsSuccess ? CSharpTypeKind.Class : CSharpTypeKind.Struct, "Concurrent"));
        await Assert.That(replay.Error).IsEqualTo(ExplorerError.DestinationExists);
        await Assert.That(replay.Value).IsNull();
        await Assert.That(File.ReadAllText(destination)).IsEqualTo(contents);
    }

    [Test]
    public async Task IncompleteOwnedWriteDeletesFileOrReportsCleanupFailure()
    {
        using var fixture = new TabOneFixture();
        fixture.Project();
        var metadata = fixture.Metadata(fixture.Solution("App/App.csproj"));
        var target = new CSharpTypeTarget(fixture.Root, metadata, "");
        var command = new CreateCSharpTypeCommand(target, new(CSharpTypeKind.Class, "Widget"));
        var deletes = new List<string>();
        var failing = new ExplorerDispatcher(new WorkspaceScanner(), new CSharpFileWriter(OpenPartialFile, path => { deletes.Add(path); throw new UnauthorizedAccessException(); }), new UnexpectedEditorCall());
        var result = failing.Send(command, CancellationToken.None);
        string destination = fixture.At("App/Widget.cs");
        await Assert.That(result.Error).IsEqualTo(ExplorerError.WriteCleanupFailed);
        await Assert.That(result.Value).IsNull();
        await Assert.That(deletes.SequenceEqual(new[] { destination })).IsTrue();
        await Assert.That(File.ReadAllText(destination)).IsEqualTo("partial\n");
        File.Delete(destination);
        var compensating = new ExplorerDispatcher(new WorkspaceScanner(), new CSharpFileWriter(OpenPartialFile, File.Delete), new UnexpectedEditorCall());
        await Assert.That(compensating.Send(command, CancellationToken.None).Error).IsEqualTo(ExplorerError.WriteFailed);
        await Assert.That(File.Exists(destination)).IsFalse();
    }

    [Test]
    public async Task CancellationAfterExclusiveCreateDoesNotDiscardCommittedFile()
    {
        using var fixture = new TabOneFixture();
        fixture.Project();
        var metadata = fixture.Metadata(fixture.Solution("App/App.csproj"));
        using var cancellation = new CancellationTokenSource();
        var writer = new CSharpFileWriter(path => { var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None); cancellation.Cancel(); return stream; }, File.Delete);
        var explorer = new ExplorerDispatcher(new WorkspaceScanner(), writer, new UnexpectedEditorCall());
        var command = new CreateCSharpTypeCommand(new(fixture.Root, metadata, ""), new(CSharpTypeKind.Class, "Committed"));
        var result = explorer.Send(command, cancellation.Token);
        await Assert.That(result.Error).IsEqualTo(ExplorerError.None);
        await Assert.That(File.ReadAllText(result.Value!)).IsEqualTo("namespace App;\n\npublic class Committed\n{\n}\n");
        var cancelled = explorer.Send(new CreateCSharpTypeCommand(new(fixture.Root, metadata, ""), new(CSharpTypeKind.Class, "NotCreated")), cancellation.Token);
        await Assert.That(cancelled.Error).IsEqualTo(ExplorerError.Cancelled);
        await Assert.That(File.Exists(fixture.At("App/NotCreated.cs"))).IsFalse();
    }

    internal static Stream OpenPartialFile(string path) => new PartialStream(new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None));

    private static ExplorerResult<string> Create(TabOneFixture fixture, CSharpTypeTarget target, CSharpTypeDraft draft) =>
        fixture.Explorer.Send(new CreateCSharpTypeCommand(target, draft), CancellationToken.None);


}
