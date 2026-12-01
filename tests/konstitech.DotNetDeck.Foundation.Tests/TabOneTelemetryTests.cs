using System.Diagnostics;
using System.Diagnostics.Metrics;
using konstitech.DotNetDeck.Application.Features.Workspace;
using konstitech.DotNetDeck.Application.Features.Workspace.CreateCSharpType;
using konstitech.DotNetDeck.Application.Features.Workspace.InspectSolution;
using konstitech.DotNetDeck.Application.Features.Workspace.ListSolutions;
using konstitech.DotNetDeck.Application.Features.Workspace.OpenFile;
using konstitech.DotNetDeck.Domain.Workspace.CSharpTypes;
using konstitech.DotNetDeck.Infrastructure.Features.Workspace.Browse;
using konstitech.DotNetDeck.Infrastructure.Features.Workspace.CreateCSharpType;
using konstitech.DotNetDeck.Tui.Features.Workspace;
using Microsoft.Extensions.DependencyInjection;
using NSubstitute;
using WorkspaceMediator = konstitech.DotNetDeck.Tui.Generated.Mediator;

namespace konstitech.DotNetDeck.Foundation.Tests;

public class TabOneTelemetryTests
{
    private const string SourceName = "konstitech.DotNetDeck.Application.Explorer";

    [Test]
    public async Task DiscoveryInspectionCreationAndEditorReportExactPrivateSafeOutcomes()
    {
        using var fixture = new TabOneFixture();
        fixture.Project(TabOneFixture.StandardProjectPath, TabOneFixture.StandardProjectProperties);
        string solution = fixture.Solution("App/App.csproj");
        ProjectMetadata metadata = await fixture.MetadataAsync(solution, 0);
        string original = fixture.Save("App/PrivateType.cs", "keep me\n");
        fixture.Save("PrivateSolution.slnx", "<Solution>");
        using var activityListener = new ActivityListener
        {
            ShouldListenTo = source => source.Name == SourceName,
            Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllDataAndRecorded
        };
        var spans = new List<Activity>();
        activityListener.ActivityStopped = spans.Add;
        ActivitySource.AddActivityListener(activityListener);
        var measurements = new List<(long Value, Dictionary<string, object?> Tags)>();
        using var meterListener = new MeterListener();
        meterListener.InstrumentPublished = (instrument, listener) =>
        {
            if (instrument.Meter.Name == SourceName && instrument.Name == "dotnetdeck.tab1.operations") listener.EnableMeasurementEvents(instrument);
        };
        meterListener.SetMeasurementEventCallback<long>((_, value, tags, _) => measurements.Add((value, tags.ToArray().ToDictionary(pair => pair.Key, pair => pair.Value))));
        meterListener.Start();
        var editor = new FakeEditor();
        using var services = WorkspaceServices.Create(collection => collection.AddSingleton<IEditor>(editor));
        WorkspaceMediator explorer = services.GetRequiredService<WorkspaceMediator>();

        int previous = 0;
        await Assert.That((await explorer.Send(new ListSolutionsQuery(fixture.At("NonexistentPrivateRoot")), CancellationToken.None)).Error).IsEqualTo(ExplorerError.WorkspaceUnavailable);
        await AssertSignal("discover", "WorkspaceUnavailable", ActivityStatusCode.Error);
        await Assert.That((await explorer.Send(new InspectSolutionQuery(fixture.Root, fixture.At("PrivateSolution.slnx")), CancellationToken.None)).Error).IsEqualTo(ExplorerError.InvalidSolution);
        await AssertSignal("inspect", "InvalidSolution", ActivityStatusCode.Error);
        fixture.Solution("App/App.csproj", "Missing/Missing.csproj");
        var partial = await explorer.Send(new InspectSolutionQuery(fixture.Root, solution), CancellationToken.None);
        await Assert.That(partial.Error).IsEqualTo(ExplorerError.None);
        await Assert.That(partial.Value!.Children.Single(node => node.FullPath == fixture.At("Missing/Missing.csproj")).Issue).IsEqualTo(ExplorerError.InvalidProject);
        await AssertSignal("inspect", "success", ActivityStatusCode.Ok);
        await Assert.That((await explorer.Send(new CreateCSharpTypeCommand(new(fixture.Root, metadata, ""), new(CSharpTypeKind.Class, "PrivateType")), CancellationToken.None)).Error).IsEqualTo(ExplorerError.DestinationExists);
        await Assert.That(File.ReadAllText(original)).IsEqualTo("keep me\n");
        await AssertSignal("create", "DestinationExists", ActivityStatusCode.Error);
        var opened = await explorer.Send(new OpenFileCommand(fixture.Root, original, 1), CancellationToken.None);
        await Assert.That(opened.Error).IsEqualTo(ExplorerError.None);
        await Assert.That(opened.Value).IsTrue();
        await AssertSignal("open", "success", ActivityStatusCode.Ok);
        await Assert.That((await explorer.Send(new OpenFileCommand(fixture.Root, original, 2), CancellationToken.None)).Error).IsEqualTo(ExplorerError.EditorNonZeroExit);
        await AssertSignal("open", "EditorNonZeroExit", ActivityStatusCode.Error);
        await Assert.That((await explorer.Send(new OpenFileCommand(fixture.Root, original, 0), CancellationToken.None)).Error).IsEqualTo(ExplorerError.InvalidLine);
        await AssertSignal("open", "InvalidLine", ActivityStatusCode.Error);
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        await Assert.That((await explorer.Send(new OpenFileCommand(fixture.Root, original, 0), cancelled.Token)).Error).IsEqualTo(ExplorerError.Cancelled);
        await AssertSignal("open", "cancelled", ActivityStatusCode.Unset);
        await Assert.That(editor.Calls).IsEqualTo(2);
        try
        {
            await explorer.Send(new OpenFileCommand(fixture.Root, original, 3), CancellationToken.None);
            Assert.Fail("Unexpected editor exception was swallowed.");
        }
        catch (InvalidOperationException failure)
        {
            await Assert.That(ReferenceEquals(failure, editor.UnexpectedFailure)).IsTrue();
        }
        await AssertSignal("open", "unexpected", ActivityStatusCode.Error);

        async Task AssertSignal(string operation, string outcome, ActivityStatusCode status)
        {
            await Assert.That(spans.Count).IsEqualTo(previous + 1);
            await Assert.That(measurements.Count).IsEqualTo(previous + 1);
            var span = spans[previous];
            var measurement = measurements[previous++];
            await Assert.That(span.Source.Name).IsEqualTo(SourceName);
            await Assert.That(span.OperationName).IsEqualTo("dotnetdeck.tab1." + operation);
            await Assert.That(span.Kind).IsEqualTo(ActivityKind.Internal);
            await Assert.That(span.Status).IsEqualTo(status);
            await Assert.That(span.StatusDescription).IsNull();
            await Assert.That(span.TagObjects.ToDictionary(pair => pair.Key, pair => pair.Value).OrderBy(pair => pair.Key).SequenceEqual(Expected(operation, outcome).OrderBy(pair => pair.Key))).IsTrue();
            await Assert.That(span.Events.Count()).IsEqualTo(status == ActivityStatusCode.Error ? 1 : 0);
            if (status == ActivityStatusCode.Error)
            {
                var evt = span.Events.Single();
                await Assert.That(evt.Name).IsEqualTo("dotnetdeck.tab1.failure");
                await Assert.That(evt.Tags.ToDictionary(pair => pair.Key, pair => pair.Value).OrderBy(pair => pair.Key).SequenceEqual(Expected(operation, outcome).OrderBy(pair => pair.Key))).IsTrue();
            }
            await Assert.That(measurement.Value).IsEqualTo(1);
            await Assert.That(measurement.Tags.OrderBy(pair => pair.Key).SequenceEqual(Expected(operation, outcome).OrderBy(pair => pair.Key))).IsTrue();
        }
    }

    [Test]
    public async Task OriginalTokenReachesAllBoundariesAndSynchronousFailurePropagates()
    {
        using var fixture = new TabOneFixture();
        fixture.Project(TabOneFixture.StandardProjectPath, TabOneFixture.StandardProjectProperties);
        string solution = fixture.Solution("App/App.csproj");
        ProjectMetadata metadata = await fixture.MetadataAsync(solution, 0);
        var tree = (await fixture.InspectAsync(solution)).Value!;
        string file = fixture.Save("App/Existing.cs", "class Existing {}");
        var workspace = Substitute.For<IWorkspaceExplorer>();
        var writer = Substitute.For<ICSharpFileWriter>();
        var editor = Substitute.For<IEditor>();
        using var cancellation = new CancellationTokenSource();
        CancellationToken token = cancellation.Token;
        var failure = new InvalidOperationException("sentinel workspace failure");
        int listCalls = 0;
        workspace.ListSolutions(fixture.Root, token).Returns(_ => ++listCalls == 1
            ? ExplorerResult<IReadOnlyList<string>>.Success([solution])
            : throw failure);
        workspace.Inspect(Arg.Any<InspectSolutionQuery>(), token).Returns(ExplorerResult<WorkspaceNode>.Success(tree));
        writer.WriteNew(Arg.Any<NewCSharpFile>(), token).Returns(ExplorerResult<string>.Success(fixture.At("App/Widget.cs")));
        editor.Open(Arg.Any<OpenFileCommand>(), token).Returns(Task.FromResult(ExplorerResult<bool>.Success(true)));
        using var services = WorkspaceServices.Create(collection =>
        {
            collection.AddSingleton(workspace);
            collection.AddSingleton(writer);
            collection.AddSingleton(editor);
        });
        var explorer = services.GetRequiredService<WorkspaceMediator>();
        await Assert.That((await explorer.Send(new ListSolutionsQuery(fixture.Root), token)).Value!.Single()).IsEqualTo(solution);
        await Assert.That((await explorer.Send(new InspectSolutionQuery(fixture.Root, solution), token)).Value).IsEqualTo(tree);
        await Assert.That((await explorer.Send(new CreateCSharpTypeCommand(new(fixture.Root, metadata, ""), new(CSharpTypeKind.Class, "Widget")), token)).Value).IsEqualTo(fixture.At("App/Widget.cs"));
        await Assert.That((await explorer.Send(new OpenFileCommand(fixture.Root, file, 1), token)).Value).IsTrue();
        workspace.Received(1).ListSolutions(fixture.Root, token);
        workspace.Received(1).Inspect(Arg.Is<InspectSolutionQuery>(query => query.WorkspaceRoot == fixture.Root && query.SolutionFile == solution), token);
        writer.Received(1).WriteNew(Arg.Is<NewCSharpFile>(request => request.FileName == "Widget.cs"), token);
        await editor.Received(1).Open(Arg.Is<OpenFileCommand>(command => command.WorkspaceRoot == fixture.Root && command.FilePath == file && command.Line == 1), token);

        using var activityListener = new ActivityListener
        {
            ShouldListenTo = source => source.Name == SourceName,
            Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllDataAndRecorded
        };
        var spans = new List<Activity>();
        activityListener.ActivityStopped = spans.Add;
        ActivitySource.AddActivityListener(activityListener);
        var measurements = new List<(long Value, Dictionary<string, object?> Tags)>();
        using var meterListener = new MeterListener();
        meterListener.InstrumentPublished = (instrument, listener) =>
        {
            if (instrument.Meter.Name == SourceName && instrument.Name == "dotnetdeck.tab1.operations") listener.EnableMeasurementEvents(instrument);
        };
        meterListener.SetMeasurementEventCallback<long>((_, value, tags, _) => measurements.Add((value, tags.ToArray().ToDictionary(pair => pair.Key, pair => pair.Value))));
        meterListener.Start();
        try
        {
            await explorer.Send(new ListSolutionsQuery(fixture.Root), token);
            Assert.Fail("Synchronous workspace exception was swallowed.");
        }
        catch (InvalidOperationException thrown)
        {
            await Assert.That(ReferenceEquals(thrown, failure)).IsTrue();
        }
        workspace.Received(2).ListSolutions(fixture.Root, token);
        await Assert.That(spans.Count).IsEqualTo(1);
        await Assert.That(spans[0].Source.Name).IsEqualTo(SourceName);
        await Assert.That(spans[0].OperationName).IsEqualTo("dotnetdeck.tab1.discover");
        await Assert.That(spans[0].Kind).IsEqualTo(ActivityKind.Internal);
        await Assert.That(spans[0].Status).IsEqualTo(ActivityStatusCode.Error);
        await Assert.That(spans[0].StatusDescription).IsNull();
        await Assert.That(spans[0].TagObjects.ToDictionary(pair => pair.Key, pair => pair.Value).OrderBy(pair => pair.Key).SequenceEqual(Expected("discover", "unexpected").OrderBy(pair => pair.Key))).IsTrue();
        await Assert.That(spans[0].Events.Count()).IsEqualTo(1);
        var evt = spans[0].Events.Single();
        await Assert.That(evt.Name).IsEqualTo("dotnetdeck.tab1.failure");
        await Assert.That(evt.Tags.ToDictionary(pair => pair.Key, pair => pair.Value).OrderBy(pair => pair.Key).SequenceEqual(Expected("discover", "unexpected").OrderBy(pair => pair.Key))).IsTrue();
        await Assert.That(measurements.Count).IsEqualTo(1);
        await Assert.That(measurements[0].Value).IsEqualTo(1);
        await Assert.That(measurements[0].Tags.OrderBy(pair => pair.Key).SequenceEqual(Expected("discover", "unexpected").OrderBy(pair => pair.Key))).IsTrue();
    }

    [Test]
    public async Task OpenAtMaximumLineForwardsUnchangedThroughGeneratedMediator()
    {
        using var fixture = new TabOneFixture();
        string file = fixture.Save("App/Existing.cs", "class Existing {}");
        var editor = Substitute.For<IEditor>();
        using var cancellation = new CancellationTokenSource();
        CancellationToken token = cancellation.Token;
        editor.Open(Arg.Any<OpenFileCommand>(), token).Returns(Task.FromResult(ExplorerResult<bool>.Success(true)));
        using var services = WorkspaceServices.Create(collection => collection.AddSingleton(editor));
        var explorer = services.GetRequiredService<WorkspaceMediator>();
        using var activityListener = new ActivityListener
        {
            ShouldListenTo = source => source.Name == SourceName,
            Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllDataAndRecorded
        };
        var spans = new List<Activity>();
        activityListener.ActivityStopped = spans.Add;
        ActivitySource.AddActivityListener(activityListener);
        var measurements = new List<(long Value, Dictionary<string, object?> Tags)>();
        using var meterListener = new MeterListener();
        meterListener.InstrumentPublished = (instrument, listener) =>
        {
            if (instrument.Meter.Name == SourceName && instrument.Name == "dotnetdeck.tab1.operations") listener.EnableMeasurementEvents(instrument);
        };
        meterListener.SetMeasurementEventCallback<long>((_, value, tags, _) => measurements.Add((value, tags.ToArray().ToDictionary(pair => pair.Key, pair => pair.Value))));
        meterListener.Start();
        var result = await explorer.Send(new OpenFileCommand(fixture.Root, file, int.MaxValue), token);
        await Assert.That(result.Error).IsEqualTo(ExplorerError.None);
        await Assert.That(result.Value).IsTrue();
        await editor.Received(1).Open(Arg.Is<OpenFileCommand>(command => command.WorkspaceRoot == fixture.Root && command.FilePath == file && command.Line == int.MaxValue), token);
        await Assert.That(spans.Count).IsEqualTo(1);
        await Assert.That(spans[0].Source.Name).IsEqualTo(SourceName);
        await Assert.That(spans[0].OperationName).IsEqualTo("dotnetdeck.tab1.open");
        await Assert.That(spans[0].Kind).IsEqualTo(ActivityKind.Internal);
        await Assert.That(spans[0].Status).IsEqualTo(ActivityStatusCode.Ok);
        await Assert.That(spans[0].StatusDescription).IsNull();
        await Assert.That(spans[0].Events).IsEmpty();
        await Assert.That(spans[0].TagObjects.ToDictionary(pair => pair.Key, pair => pair.Value).OrderBy(pair => pair.Key).SequenceEqual(Expected("open", "success").OrderBy(pair => pair.Key))).IsTrue();
        await Assert.That(measurements.Count).IsEqualTo(1);
        await Assert.That(measurements[0].Value).IsEqualTo(1);
        await Assert.That(measurements[0].Tags.OrderBy(pair => pair.Key).SequenceEqual(Expected("open", "success").OrderBy(pair => pair.Key))).IsTrue();
    }

    private static Dictionary<string, object?> Expected(string operation, string outcome) => new() { ["operation"] = operation, ["outcome"] = outcome };

}
