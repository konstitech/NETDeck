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

namespace konstitech.DotNetDeck.Foundation.Tests;

public class TabOneTelemetryTests
{
    private const string SourceName = "konstitech.DotNetDeck.Application.Explorer";

    [Test]
    public async Task DiscoveryInspectionCreationAndEditorReportExactPrivateSafeOutcomes()
    {
        using var fixture = new TabOneFixture();
        fixture.Project();
        string solution = fixture.Solution("App/App.csproj");
        ProjectMetadata metadata = fixture.Metadata(solution);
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
        var explorer = new ExplorerDispatcher(new WorkspaceScanner(), new CSharpFileWriter(), editor);

        int previous = 0;
        await Assert.That(explorer.Send(new ListSolutionsQuery(fixture.At("NonexistentPrivateRoot")), CancellationToken.None).Error).IsEqualTo(ExplorerError.WorkspaceUnavailable);
        await AssertSignal("discover", "WorkspaceUnavailable", ActivityStatusCode.Error);
        await Assert.That(explorer.Send(new InspectSolutionQuery(fixture.Root, fixture.At("PrivateSolution.slnx")), CancellationToken.None).Error).IsEqualTo(ExplorerError.InvalidSolution);
        await AssertSignal("inspect", "InvalidSolution", ActivityStatusCode.Error);
        fixture.Solution("App/App.csproj", "Missing/Missing.csproj");
        var partial = explorer.Send(new InspectSolutionQuery(fixture.Root, solution), CancellationToken.None);
        await Assert.That(partial.Error).IsEqualTo(ExplorerError.None);
        await Assert.That(partial.Value!.Children.Single(node => node.FullPath == fixture.At("Missing/Missing.csproj")).Issue).IsEqualTo(ExplorerError.InvalidProject);
        await AssertSignal("inspect", "success", ActivityStatusCode.Ok);
        await Assert.That(explorer.Send(new CreateCSharpTypeCommand(new(fixture.Root, metadata, ""), new(CSharpTypeKind.Class, "PrivateType")), CancellationToken.None).Error).IsEqualTo(ExplorerError.DestinationExists);
        await Assert.That(File.ReadAllText(original)).IsEqualTo("keep me\n");
        await AssertSignal("create", "DestinationExists", ActivityStatusCode.Error);
        await Assert.That((await explorer.Send(new OpenFileCommand(fixture.Root, original), CancellationToken.None)).Error).IsEqualTo(ExplorerError.None);
        await AssertSignal("open", "success", ActivityStatusCode.Ok);
        await Assert.That((await explorer.Send(new OpenFileCommand(fixture.Root, original, 2), CancellationToken.None)).Error).IsEqualTo(ExplorerError.EditorNonZeroExit);
        await AssertSignal("open", "EditorNonZeroExit", ActivityStatusCode.Error);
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

    private static Dictionary<string, object?> Expected(string operation, string outcome) => new() { ["operation"] = operation, ["outcome"] = outcome };

}
