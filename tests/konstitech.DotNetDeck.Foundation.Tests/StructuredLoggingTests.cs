using System.Diagnostics;
using System.Net;
using konstitech.DotNetDeck.Application.Features.Workspace;
using konstitech.DotNetDeck.Application.Features.Workspace.CreateCSharpType;
using konstitech.DotNetDeck.Application.Features.Workspace.InspectSolution;
using konstitech.DotNetDeck.Application.Features.Workspace.ListSolutions;
using konstitech.DotNetDeck.Application.Features.Workspace.OpenFile;
using konstitech.DotNetDeck.Domain.Workspace.CSharpTypes;
using konstitech.DotNetDeck.Infrastructure.Features.Workspace.Browse;
using konstitech.DotNetDeck.Infrastructure.Features.Workspace.CreateCSharpType;
using konstitech.DotNetDeck.Tui;
using konstitech.DotNetDeck.Tui.Features.Workspace;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using NSubstitute;
using OpenTelemetry;
using OpenTelemetry.Logs;
using WorkspaceMediator = konstitech.DotNetDeck.Tui.Generated.Mediator;

namespace konstitech.DotNetDeck.Foundation.Tests;

public class StructuredLoggingTests
{
    private const string Endpoint = "https://collector.example/v1/logs";
    private const string WorkspaceCategory = "konstitech.DotNetDeck.Application.Features.Workspace.WorkspaceTelemetryBehavior";
    private const string ScannerCategory = "konstitech.DotNetDeck.Infrastructure.Features.Workspace.Browse.WorkspaceScanner";
    private const string TerminalCategory = "konstitech.DotNetDeck.Tui.TuiApplication";

    [Test]
    public async Task SuccessAndFailureRemainDistinct()
    {
        using var fixture = new TabOneFixture();
        fixture.Project(TabOneFixture.StandardProjectPath, TabOneFixture.StandardProjectProperties);
        string file = fixture.Save("App/Existing.cs", "class Existing { }");
        string solution = fixture.Solution("App/App.csproj");
        var capture = new LogRecordCapture();
        using var logging = Capture(capture);
        var editor = Substitute.For<IEditor>();
        editor.Open(Arg.Any<OpenFileCommand>(), Arg.Any<CancellationToken>()).Returns(Task.FromResult(ExplorerResult<bool>.Success(true)));
        using var services = Services(logging, collection => collection.AddSingleton(editor));
        var explorer = services.GetRequiredService<WorkspaceMediator>();
        await Assert.That((await explorer.Send(new ListSolutionsQuery(fixture.Root), CancellationToken.None)).Value!.Single()).IsEqualTo(solution);
        await Assert.That((await explorer.Send(new InspectSolutionQuery(fixture.Root, solution), CancellationToken.None)).IsSuccess).IsTrue();
        await Assert.That((await explorer.Send(new OpenFileCommand(fixture.Root, file, 1), CancellationToken.None)).Value).IsTrue();
        await Assert.That(capture.Snapshot()).IsEmpty();
        await Assert.That((await explorer.Send(new OpenFileCommand(fixture.Root, file, 0), CancellationToken.None)).Error).IsEqualTo(ExplorerError.InvalidLine);
        var record = capture.Snapshot().Single();
        await AssertResult(record, ("open", "InvalidLine", LogLevel.Warning));
        await Assert.That(File.ReadAllText(file)).IsEqualTo("class Existing { }");
        await editor.Received(1).Open(Arg.Any<OpenFileCommand>(), Arg.Any<CancellationToken>());
    }

    [Test]
    public async Task MediatorFailuresRetainCodesAndTokens()
    {
        using var fixture = new TabOneFixture();
        fixture.Project(TabOneFixture.StandardProjectPath, TabOneFixture.StandardProjectProperties);
        string solution = fixture.Solution("App/App.csproj");
        var metadata = await fixture.MetadataAsync(solution, 0);
        string existing = fixture.Save("App/Existing.cs", "private sentinel");
        string malformed = fixture.Save("malformed.slnx", "<Solution>");
        var capture = new LogRecordCapture();
        using var logging = Capture(capture);
        var editor = Substitute.For<IEditor>();
        var failure = ExplorerResult<bool>.Failure(ExplorerError.EditorNonZeroExit);
        using var cancellation = new CancellationTokenSource();
        CancellationToken token = cancellation.Token;
        editor.Open(Arg.Any<OpenFileCommand>(), token).Returns(Task.FromResult(failure));
        using var services = Services(logging, collection => collection.AddSingleton(editor));
        var explorer = services.GetRequiredService<WorkspaceMediator>();
        await Assert.That((await explorer.Send(new ListSolutionsQuery(fixture.At("missing-private")), token)).Error).IsEqualTo(ExplorerError.WorkspaceUnavailable);
        await Assert.That((await explorer.Send(new InspectSolutionQuery(fixture.Root, malformed), token)).Error).IsEqualTo(ExplorerError.InvalidSolution);
        await Assert.That((await explorer.Send(new CreateCSharpTypeCommand(new(fixture.Root, metadata, ""), new(CSharpTypeKind.Class, "Existing")), token)).Error).IsEqualTo(ExplorerError.DestinationExists);
        await Assert.That((await explorer.Send(new CreateCSharpTypeCommand(new(fixture.Root, metadata, ""), new(CSharpTypeKind.Class, "9Widget")), token)).Error).IsEqualTo(ExplorerError.InvalidTypeName);
        var opened = await explorer.Send(new OpenFileCommand(fixture.Root, existing, 1), token);
        await Assert.That(ReferenceEquals(opened, failure)).IsTrue();
        await editor.Received(1).Open(Arg.Is<OpenFileCommand>(command => command.FilePath == existing), token);
        await Assert.That(File.ReadAllText(existing)).IsEqualTo("private sentinel");
        await Assert.That(File.Exists(fixture.At("App/9Widget.cs"))).IsFalse();
        var records = capture.Snapshot();
        await Assert.That(records.Length).IsEqualTo(5);
        await AssertResult(records[0], ("discover", "WorkspaceUnavailable", LogLevel.Warning));
        await AssertResult(records[1], ("inspect", "InvalidSolution", LogLevel.Warning));
        await AssertResult(records[2], ("create", "DestinationExists", LogLevel.Warning));
        await AssertResult(records[3], ("create", "InvalidTypeName", LogLevel.Warning));
        await AssertResult(records[4], ("open", "EditorNonZeroExit", LogLevel.Warning));
    }

    [Test]
    public async Task CancellationAndReplayPreserveInvocationBoundaries()
    {
        using var fixture = new TabOneFixture();
        fixture.Project(TabOneFixture.StandardProjectPath, TabOneFixture.StandardProjectProperties);
        string solution = fixture.Solution("App/App.csproj");
        var metadata = await fixture.MetadataAsync(solution, 0);
        string file = fixture.Save("App/Existing.cs", "class Existing { }");
        var capture = new LogRecordCapture();
        using var logging = Capture(capture);
        var editor = Substitute.For<IEditor>();
        using var services = Services(logging, collection => collection.AddSingleton(editor));
        var explorer = services.GetRequiredService<WorkspaceMediator>();
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        await Assert.That((await explorer.Send(new ListSolutionsQuery(fixture.Root), cancelled.Token)).Error).IsEqualTo(ExplorerError.Cancelled);
        await Assert.That((await explorer.Send(new InspectSolutionQuery(fixture.Root, solution), cancelled.Token)).Error).IsEqualTo(ExplorerError.Cancelled);
        await Assert.That((await explorer.Send(new CreateCSharpTypeCommand(new(fixture.Root, metadata, ""), new(CSharpTypeKind.Class, "Widget")), cancelled.Token)).Error).IsEqualTo(ExplorerError.Cancelled);
        await Assert.That((await explorer.Send(new OpenFileCommand(fixture.Root, file, 1), cancelled.Token)).Error).IsEqualTo(ExplorerError.Cancelled);
        foreach (var record in capture.Snapshot()) await AssertResult(record, ((string)record.Attributes["Operation"]!, "Cancelled", LogLevel.Information));
        await Assert.That(capture.Snapshot().Select(record => record.Attributes["Operation"]).Order().SequenceEqual(new object[] { "create", "discover", "inspect", "open" })).IsTrue();
        await editor.DidNotReceive().Open(Arg.Any<OpenFileCommand>(), Arg.Any<CancellationToken>());

        using var live = new CancellationTokenSource();
        var first = new TaskCompletionSource<ExplorerResult<bool>>(TaskCreationOptions.RunContinuationsAsynchronously);
        var second = new TaskCompletionSource<ExplorerResult<bool>>(TaskCreationOptions.RunContinuationsAsynchronously);
        int calls = 0;
        editor.Open(Arg.Any<OpenFileCommand>(), live.Token).Returns(_ => Interlocked.Increment(ref calls) == 1 ? first.Task : second.Task);
        var one = explorer.Send(new OpenFileCommand(fixture.Root, file, 1), live.Token).AsTask();
        var two = explorer.Send(new OpenFileCommand(fixture.Root, file, 1), live.Token).AsTask();
        var failure = ExplorerResult<bool>.Failure(ExplorerError.EditorNonZeroExit);
        second.SetResult(failure);
        first.SetResult(failure);
        await Assert.That(ReferenceEquals(await one, failure)).IsTrue();
        await Assert.That(ReferenceEquals(await two, failure)).IsTrue();
        await Assert.That(calls).IsEqualTo(2);
        await editor.Received(2).Open(Arg.Any<OpenFileCommand>(), live.Token);
        await Assert.That(capture.Snapshot().Count(record => record.EventId.Id == 1000 && Equals(record.Attributes["ErrorCode"], "EditorNonZeroExit"))).IsEqualTo(2);
    }

    [Test]
    public async Task ScannerKeepsDistinctRecoveredFailures()
    {
        using var fixture = new TabOneFixture();
        fixture.Save("BrokenA/App.csproj", "<Project>");
        fixture.Save("BrokenB/App.csproj", "<Project>");
        fixture.Project("Good/App.csproj", TabOneFixture.StandardProjectProperties);
        fixture.Save("Good/Directory.Build.props", "<Project>");
        string solution = fixture.Solution("BrokenA/App.csproj", "BrokenB/App.csproj", "Missing/Missing.csproj", "Good/App.csproj");
        var capture = new LogRecordCapture();
        using var logging = Capture(capture);
        using var services = Services(logging, null);
        var result = await services.GetRequiredService<WorkspaceMediator>().Send(new InspectSolutionQuery(fixture.Root, solution), CancellationToken.None);
        await Assert.That(result.IsSuccess).IsTrue();
        var projects = result.Value!.Children;
        await Assert.That(projects.Count).IsEqualTo(4);
        await Assert.That(projects.Count(node => node.Issue == ExplorerError.InvalidProject)).IsEqualTo(3);
        await Assert.That(projects.Single(node => node.FullPath == fixture.At("Good/App.csproj")).Issue).IsEqualTo(ExplorerError.MetadataUnsupported);
        var records = capture.Snapshot();
        await Assert.That(records.Length).IsEqualTo(4);
        await Assert.That(records.All(record => record.EventId.Id == 1100 && record.Level == LogLevel.Warning && record.CategoryName == ScannerCategory)).IsTrue();
        await Assert.That(records.Count(record => Equals(record.Attributes["Stage"], "project_metadata") && Equals(record.Attributes["ErrorCode"], "InvalidProject"))).IsEqualTo(2);
        await Assert.That(records.Count(record => Equals(record.Attributes["Stage"], "project_path") && Equals(record.Attributes["ErrorCode"], "InvalidProject"))).IsEqualTo(1);
        await Assert.That(records.Count(record => Equals(record.Attributes["Stage"], "build_props") && Equals(record.Attributes["ErrorCode"], "MetadataUnsupported"))).IsEqualTo(1);
    }

    [Test]
    public async Task ScannerDistinguishesRecoveryFromLaterAbort()
    {
        using var fixture = new TabOneFixture();
        foreach (string project in new[] { "A", "B", "C" })
            fixture.Project(project + "/App.csproj", TabOneFixture.StandardProjectProperties);
        Directory.CreateDirectory(fixture.At("A/Nested"));
        string solution = fixture.Solution("A/App.csproj", "B/App.csproj");
        var capture = new LogRecordCapture();
        using var logging = Capture(capture);
        var scanner = new WorkspaceScanner(logging.LoggerFactory.CreateLogger<WorkspaceScanner>(), path =>
            path == fixture.At("A/Nested") || path == fixture.At("B")
                ? throw new UnauthorizedAccessException("private nested path " + path)
                : Directory.EnumerateFileSystemEntries(path));
        using var services = Services(logging, collection => collection.AddSingleton<IWorkspaceExplorer>(scanner));
        var mediator = services.GetRequiredService<WorkspaceMediator>();
        var first = await mediator.Send(new InspectSolutionQuery(fixture.Root, solution), CancellationToken.None);
        await Assert.That(first.IsSuccess).IsTrue();
        await Assert.That(first.Value!.Children.Count).IsEqualTo(2);
        await Assert.That(first.Value.Children.Single(node => node.FullPath == fixture.At("B/App.csproj")).Issue)
            .IsEqualTo(ExplorerError.DirectoryUnavailable);
        await Assert.That(first.Value.Children.Single(node => node.FullPath == fixture.At("A/App.csproj")).Children.Single(node => node.Issue != ExplorerError.None).Issue)
            .IsEqualTo(ExplorerError.DirectoryUnavailable);
        string nested = fixture.At("C");
        for (int depth = 0; depth < 65; depth++)
        {
            nested = Path.Combine(nested, "N" + depth);
            Directory.CreateDirectory(nested);
        }
        solution = fixture.Solution("A/App.csproj", "B/App.csproj", "C/App.csproj");
        var second = await mediator.Send(new InspectSolutionQuery(fixture.Root, solution), CancellationToken.None);
        await Assert.That(second.Error).IsEqualTo(ExplorerError.WorkspaceLimitExceeded);
        var records = capture.Snapshot();
        await Assert.That(records.Length).IsEqualTo(5);
        await Assert.That(records.Count(record => record.EventId.Id == 1100 && Equals(record.Attributes["Stage"], "nested_directory"))).IsEqualTo(2);
        await Assert.That(records.Count(record => record.EventId.Id == 1100 && Equals(record.Attributes["Stage"], "project_directory"))).IsEqualTo(2);
        await AssertResult(records.Single(record => record.EventId.Id == 1000), ("inspect", "WorkspaceLimitExceeded", LogLevel.Warning));
    }

    [Test]
    public async Task UnexpectedWorkspaceExceptionsRetainIdentity()
    {
        using var fixture = new TabOneFixture();
        string file = fixture.Save("App/Existing.cs", "class Existing { }");
        var capture = new LogRecordCapture();
        using var logging = Capture(capture);
        var explorerPort = Substitute.For<IWorkspaceExplorer>();
        var editor = Substitute.For<IEditor>();
        var syncFailure = new InvalidOperationException("private synchronous exception " + fixture.Root);
        var asyncFailure = new InvalidOperationException("private asynchronous exception " + file);
        var cancellation = new OperationCanceledException("private cancellation " + file);
        explorerPort.ListSolutions(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns(_ => throw syncFailure);
        editor.Open(Arg.Any<OpenFileCommand>(), Arg.Any<CancellationToken>())
            .Returns(call => call.Arg<OpenFileCommand>().Line == 1 ? Task.FromException<ExplorerResult<bool>>(asyncFailure) : Task.FromException<ExplorerResult<bool>>(cancellation));
        using var services = Services(logging, collection => { collection.AddSingleton(explorerPort); collection.AddSingleton(editor); });
        var mediator = services.GetRequiredService<WorkspaceMediator>();
        await AssertIdentity(mediator.Send(new ListSolutionsQuery(fixture.Root), CancellationToken.None).AsTask(), syncFailure);
        await AssertIdentity(mediator.Send(new OpenFileCommand(fixture.Root, file, 1), CancellationToken.None).AsTask(), asyncFailure);
        await AssertIdentity(mediator.Send(new OpenFileCommand(fixture.Root, file, 2), CancellationToken.None).AsTask(), cancellation);
        var records = capture.Snapshot();
        await Assert.That(records.Length).IsEqualTo(5);
        await AssertOperationException(records[0], "discover", "unexpected_exception");
        await AssertEpic(records[1], false);
        await AssertOperationException(records[2], "open", "unexpected_exception");
        await AssertEpic(records[3], false);
        await AssertOperationException(records[4], "open", "thrown_cancellation");
        await Assert.That(records.All(record => !record.Body!.Contains("private", StringComparison.Ordinal))).IsTrue();
        await Assert.That(File.ReadAllText(file)).IsEqualTo("class Existing { }");
    }

    [Test]
    [TUnit.Core.Arguments(LogLevel.Critical)]
    [TUnit.Core.Arguments(LogLevel.None)]
    public async Task EpicFailureRespectsMinimumLevel(LogLevel minimumLevel)
    {
        using var fixture = new TabOneFixture();
        var capture = new LogRecordCapture();
        using var logging = LoggerFactory.Create(builder =>
        {
            builder.SetMinimumLevel(minimumLevel);
            builder.AddOpenTelemetry(options =>
            {
                options.IncludeFormattedMessage = true;
                options.ParseStateValues = true;
                options.AddProcessor(new SimpleLogRecordExportProcessor(capture));
            });
        });
        var port = Substitute.For<IWorkspaceExplorer>();
        var sentinel = new InvalidOperationException("private filter sentinel");
        port.ListSolutions(fixture.Root, CancellationToken.None).Returns(_ => throw sentinel);
        using var services = WorkspaceServices.Create(collection =>
        {
            collection.AddSingleton<ILoggerFactory>(logging);
            collection.AddSingleton(port);
        });
        await AssertIdentity(services.GetRequiredService<WorkspaceMediator>().Send(new ListSolutionsQuery(fixture.Root), CancellationToken.None).AsTask(), sentinel);
        port.Received(1).ListSolutions(fixture.Root, CancellationToken.None);
        var records = capture.Snapshot();
        await Assert.That(records.Length).IsEqualTo(minimumLevel == LogLevel.Critical ? 1 : 0);
        if (minimumLevel == LogLevel.Critical) await AssertEpic(records[0], true);
    }

    [Test]
    public async Task EpicFailureCorrelatesThroughExistingProvider()
    {
        using var fixture = new TabOneFixture();
        string file = fixture.Save("App/Existing.cs", "class Existing { }");
        var capture = new LogRecordCapture();
        int transports = 0;
        using var logging = TuiLogging.Create(null, options => options.AddProcessor(new SimpleLogRecordExportProcessor(capture)),
            () => { transports++; throw new InvalidOperationException("Unexpected transport creation"); });
        using var listener = new ActivityListener
        {
            ShouldListenTo = source => source.Name == "konstitech.DotNetDeck.Application.Explorer",
            Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllDataAndRecorded
        };
        var stopped = new List<Activity>();
        listener.ActivityStopped = stopped.Add;
        ActivitySource.AddActivityListener(listener);
        var port = Substitute.For<IWorkspaceExplorer>();
        var editor = Substitute.For<IEditor>();
        var empty = ExplorerResult<IReadOnlyList<string>>.Success([]);
        var sentinel = new InvalidOperationException("private discovery sentinel " + fixture.Root);
        int calls = 0;
        port.ListSolutions(fixture.Root, CancellationToken.None).Returns(_ => Interlocked.Increment(ref calls) == 1 ? empty : throw sentinel);
        editor.Open(Arg.Any<OpenFileCommand>(), CancellationToken.None)
            .Returns(Task.FromResult(ExplorerResult<bool>.Failure(ExplorerError.EditorTimedOut)));
        using (var services = Services(logging, collection =>
        {
            collection.AddSingleton(port);
            collection.AddSingleton(editor);
        }))
        {
            var mediator = services.GetRequiredService<WorkspaceMediator>();
            await Assert.That(ReferenceEquals(await mediator.Send(new ListSolutionsQuery(fixture.Root), CancellationToken.None), empty)).IsTrue();
            await Assert.That(capture.Snapshot()).IsEmpty();
            await Assert.That((await mediator.Send(new OpenFileCommand(fixture.Root, file, 1), CancellationToken.None)).Error).IsEqualTo(ExplorerError.EditorTimedOut);
            await Assert.That(capture.Snapshot().Length).IsEqualTo(1);
            await AssertResult(capture.Snapshot()[0], ("open", "EditorTimedOut", LogLevel.Warning));
            await AssertIdentity(mediator.Send(new ListSolutionsQuery(fixture.Root), CancellationToken.None).AsTask(), sentinel);
            var records = capture.Snapshot();
            await Assert.That(records.Length).IsEqualTo(3);
            await AssertOperationException(records[1], "discover", "unexpected_exception");
            await AssertEpic(records[2], false);
            var span = stopped.Last();
            await Assert.That(span.OperationName).IsEqualTo("dotnetdeck.tab1.discover");
            await Assert.That(span.Status).IsEqualTo(ActivityStatusCode.Error);
            await Assert.That(span.GetTagItem("operation")).IsEqualTo("discover");
            await Assert.That(span.GetTagItem("outcome")).IsEqualTo("unexpected");
            await Assert.That(span.Events.Select(evt => evt.Name)).IsEquivalentTo(["dotnetdeck.tab1.failure"]);
            await Assert.That(span.TraceId).IsNotEqualTo(default(ActivityTraceId));
            foreach (var record in records.Skip(1))
            {
                await Assert.That(record.TraceId).IsEqualTo(span.TraceId);
                await Assert.That(record.SpanId).IsEqualTo(span.SpanId);
                await Assert.That(record.FormattedMessage).IsNull();
                await Assert.That(record.HasScopes).IsFalse();
                await Assert.That(record.HasException).IsFalse();
                await Assert.That(record.Body!.Contains("private", StringComparison.Ordinal)).IsFalse();
            }
            await Assert.That(records[2].Attributes.Keys).IsEquivalentTo(["{OriginalFormat}"]);
            await Assert.That(File.ReadAllText(file)).IsEqualTo("class Existing { }");
        }
        await Assert.That(transports).IsEqualTo(0);
    }

    [Test]
    public async Task OverlappingUnexpectedFaultsKeepInvocationBoundaries()
    {
        using var fixture = new TabOneFixture();
        string file = fixture.Save("App/Existing.cs", "class Existing { }");
        var capture = new LogRecordCapture();
        using var logging = Capture(capture);
        var editor = Substitute.For<IEditor>();
        using var live = new CancellationTokenSource();
        var first = new TaskCompletionSource<ExplorerResult<bool>>(TaskCreationOptions.RunContinuationsAsynchronously);
        var second = new TaskCompletionSource<ExplorerResult<bool>>(TaskCreationOptions.RunContinuationsAsynchronously);
        int calls = 0;
        editor.Open(Arg.Any<OpenFileCommand>(), live.Token).Returns(_ => Interlocked.Increment(ref calls) == 1 ? first.Task : second.Task);
        using var services = Services(logging, collection => collection.AddSingleton(editor));
        var mediator = services.GetRequiredService<WorkspaceMediator>();
        var request = new OpenFileCommand(fixture.Root, file, int.MaxValue);
        var one = mediator.Send(request, live.Token).AsTask();
        var two = mediator.Send(request, live.Token).AsTask();
        await Assert.That(calls).IsEqualTo(2);
        await editor.Received(2).Open(Arg.Is<OpenFileCommand>(command =>
            command.WorkspaceRoot == fixture.Root && command.FilePath == file && command.Line == int.MaxValue), live.Token);
        await Assert.That(capture.Snapshot()).IsEmpty();
        var secondFault = new InvalidOperationException("private second fault");
        second.SetException(secondFault);
        await AssertIdentity(two, secondFault);
        await Assert.That(one.IsCompleted).IsFalse();
        var firstPair = capture.Snapshot();
        await Assert.That(firstPair.Length).IsEqualTo(2);
        await AssertOperationException(firstPair[0], "open", "unexpected_exception");
        await AssertEpic(firstPair[1], false);
        var firstFault = new InvalidOperationException("private first fault");
        first.SetException(firstFault);
        await AssertIdentity(one, firstFault);
        var records = capture.Snapshot();
        await Assert.That(records.Length).IsEqualTo(4);
        await AssertOperationException(records[2], "open", "unexpected_exception");
        await AssertEpic(records[3], false);
        await Assert.That(File.ReadAllText(file)).IsEqualTo("class Existing { }");
    }

    [Test]
    public async Task StructuredRecordsCorrelateWithoutPrivateData()
    {
        using var fixture = new TabOneFixture();
        string solution = fixture.Save("private-sentinel.slnx", "<Solution>");
        var capture = new LogRecordCapture();
        using var logging = Capture(capture);
        using var listener = new ActivityListener { ShouldListenTo = source => source.Name == "konstitech.DotNetDeck.Application.Explorer", Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllDataAndRecorded };
        var stopped = new List<Activity>();
        listener.ActivityStopped = stopped.Add;
        ActivitySource.AddActivityListener(listener);
        using var services = Services(logging, null);
        using (logging.LoggerFactory.CreateLogger("konstitech.DotNetDeck.TestScope").BeginScope(new Dictionary<string, object> { ["secret"] = "private-sentinel" }))
            await Assert.That((await services.GetRequiredService<WorkspaceMediator>().Send(new InspectSolutionQuery(fixture.Root, solution), CancellationToken.None)).Error).IsEqualTo(ExplorerError.InvalidSolution);
        var record = capture.Snapshot().Single();
        await AssertResult(record, ("inspect", "InvalidSolution", LogLevel.Warning));
        await Assert.That(record.Body).IsEqualTo("Workspace {Operation} returned {ErrorCode}.");
        await Assert.That(record.FormattedMessage).IsNull();
        await Assert.That(record.HasScopes).IsFalse();
        await Assert.That(record.HasException).IsFalse();
        await Assert.That(record.Attributes.Keys.Order(StringComparer.Ordinal)
            .SequenceEqual(new[] { "ErrorCode", "Operation", "{OriginalFormat}" }.Order(StringComparer.Ordinal))).IsTrue();
        await Assert.That(record.Attributes["{OriginalFormat}"]).IsEqualTo("Workspace {Operation} returned {ErrorCode}.");
        await Assert.That(record.TraceId).IsEqualTo(stopped.Single().TraceId);
        await Assert.That(record.SpanId).IsEqualTo(stopped.Single().SpanId);
        await Assert.That(record.TraceId).IsNotEqualTo(default(ActivityTraceId));
        await Assert.That(record.Body!.Contains("private-sentinel", StringComparison.Ordinal)).IsFalse();
    }

    [Test]
    public async Task BatchCaptureDrainsWhenOwnerDisposes()
    {
        var capture = new LogRecordCapture();
        using (var logging = TuiLogging.Create(null, options => options.AddProcessor(new BatchLogRecordExportProcessor(capture, 32, int.MaxValue, 1_000, 32)), null))
        {
            using var error = new StringWriter();
            var outcome = TuiApplication.Run(["invalid"], new(false, false, error) { LoggerFactory = logging.LoggerFactory }, () => throw new InvalidOperationException());
            await Assert.That(outcome.ExitCode).IsEqualTo(2);
            await Assert.That(capture.Snapshot()).IsEmpty();
        }
        await Assert.That(capture.Snapshot().Length).IsEqualTo(1);
        await Assert.That(capture.DisposeCount).IsEqualTo(1);
    }

    [Test]
    [TUnit.Core.Arguments(HttpStatusCode.OK)]
    [TUnit.Core.Arguments(HttpStatusCode.ServiceUnavailable)]
    [TUnit.Core.Arguments(null)]
    public async Task TransportFailureIsBestEffort(HttpStatusCode? status)
    {
        var handler = new OtlpTestHandler(status);
        using (var logging = TuiLogging.Create(Endpoint, null, () => new HttpClient(handler)))
        {
            using var error = new StringWriter();
            var outcome = TuiApplication.Run(["invalid"], new(false, false, error) { LoggerFactory = logging.LoggerFactory }, () => throw new InvalidOperationException());
            await Assert.That(outcome.Status).IsEqualTo(TerminalSessionStatus.UnsupportedArguments);
            await Assert.That(outcome.ExitCode).IsEqualTo(2);
            await Assert.That(error.ToString()).IsEqualTo("NDK001: This initialization build does not accept arguments." + error.NewLine);
        }
        await Assert.That(handler.Attempts).IsEqualTo(1);
        await Assert.That(handler.Destination!.AbsoluteUri).IsEqualTo(Endpoint);
        await Assert.That(handler.Method).IsEqualTo(HttpMethod.Post);
        await Assert.That(handler.ContentType).IsEqualTo("application/x-protobuf");
        await Assert.That(handler.HasPrivateHeaders).IsFalse();
        await Assert.That(handler.DisposeCount).IsEqualTo(1);
    }

    [Test]
    public async Task AmbientOtlpConfigurationCannotRedirectOrLeakHeaders()
    {
        string? headers = Environment.GetEnvironmentVariable("OTEL_EXPORTER_OTLP_LOGS_HEADERS");
        string? destination = Environment.GetEnvironmentVariable("OTEL_EXPORTER_OTLP_LOGS_ENDPOINT");
        var handler = new OtlpTestHandler(HttpStatusCode.OK);
        try
        {
            Environment.SetEnvironmentVariable("OTEL_EXPORTER_OTLP_LOGS_HEADERS", "x-ndk-secret=private-sentinel");
            Environment.SetEnvironmentVariable("OTEL_EXPORTER_OTLP_LOGS_ENDPOINT", "https://wrong.example/v1/logs");
            using (var logging = TuiLogging.Create(Endpoint, null, () => new HttpClient(handler)))
            {
                using var diagnostic = new StringWriter();
                var result = TuiApplication.Run(["secret"], new(false, false, diagnostic) { LoggerFactory = logging.LoggerFactory },
                    () => throw new InvalidOperationException());
                await Assert.That(result.ExitCode).IsEqualTo(2);
                await Assert.That(diagnostic.ToString()).IsEqualTo("NDK001: This initialization build does not accept arguments." + diagnostic.NewLine);
            }
            await Assert.That(handler.Attempts).IsEqualTo(1);
            await Assert.That(handler.Destination!.AbsoluteUri).IsEqualTo(Endpoint);
            await Assert.That(handler.HasPrivateHeaders).IsFalse();
            await Assert.That(handler.DisposeCount).IsEqualTo(1);
        }
        finally
        {
            Environment.SetEnvironmentVariable("OTEL_EXPORTER_OTLP_LOGS_HEADERS", headers);
            Environment.SetEnvironmentVariable("OTEL_EXPORTER_OTLP_LOGS_ENDPOINT", destination);
        }
    }

    [Test]
    public async Task LoggingConstructionFaultDisposesRootAndTransport()
    {
        var handler = new OtlpTestHandler(HttpStatusCode.OK);
        var sentinel = new InvalidOperationException("processor construction sentinel");
        IServiceProvider? root = null;
        int transports = 0, callbacks = 0, processors = 0;
        try
        {
            _ = TuiLogging.Create(Endpoint, options =>
            {
                callbacks++;
                options.AddProcessor(provider => { root = provider; processors++; throw sentinel; });
            }, () => { transports++; return new HttpClient(handler); });
            Assert.Fail("Processor construction failure did not propagate.");
        }
        catch (InvalidOperationException thrown)
        {
            await Assert.That(ReferenceEquals(thrown, sentinel)).IsTrue();
        }
        await Assert.That(transports).IsEqualTo(1);
        await Assert.That(callbacks).IsEqualTo(1);
        await Assert.That(processors).IsEqualTo(1);
        await Assert.That(handler.Attempts).IsEqualTo(0);
        await Assert.That(handler.DisposeCount).IsEqualTo(1);
        await Assert.That(root).IsNotNull();
        await Assert.That(() => root!.GetRequiredService<ILoggerFactory>()).ThrowsExactly<ObjectDisposedException>();
    }

    [Test]
    public async Task InvalidEndpointNeverCreatesTransport()
    {
        string? ambient = Environment.GetEnvironmentVariable("OTEL_EXPORTER_OTLP_LOGS_ENDPOINT");
        Environment.SetEnvironmentVariable("OTEL_EXPORTER_OTLP_LOGS_ENDPOINT", Endpoint);
        try
        {
            foreach (string? endpoint in new[] { null, "", "  ", "/v1/logs", "http://collector.example/v1/logs", "https://person@collector.example/v1/logs", "https://collector.example/v1/logs?key=private", "https://collector.example/v1/logs#private", "https://collector.example/other" })
            {
                var capture = new LogRecordCapture();
                int transports = 0;
                using (var logging = TuiLogging.Create(endpoint, options => options.AddProcessor(new SimpleLogRecordExportProcessor(capture)), () => { transports++; throw new InvalidOperationException("Unexpected transport"); }))
                {
                    using var error = new StringWriter();
                    var outcome = TuiApplication.Run(["invalid"], new(false, false, error) { LoggerFactory = logging.LoggerFactory }, () => throw new InvalidOperationException());
                    await Assert.That(outcome.ExitCode).IsEqualTo(2);
                    await Assert.That(error.ToString()).IsEqualTo("NDK001: This initialization build does not accept arguments." + error.NewLine);
                    await Assert.That(capture.Snapshot().Length).IsEqualTo(1);
                }
                await Assert.That(transports).IsEqualTo(0);
            }
        }
        finally { Environment.SetEnvironmentVariable("OTEL_EXPORTER_OTLP_LOGS_ENDPOINT", ambient); }
    }

    [Test]
    public async Task ThrowingProcessorCannotReplaceFailure()
    {
        using var fixture = new TabOneFixture();
        string file = fixture.Save("App/Existing.cs", "class Existing { }");
        string malformed = fixture.Save("Broken/App.csproj", "<Project>");
        string solution = fixture.Solution("Broken/App.csproj");
        var processor = new ThrowingLogProcessor();
        using var logging = TuiLogging.Create(null, options => options.AddProcessor(processor), null);
        var scanner = Substitute.For<IWorkspaceExplorer>();
        var sentinel = new InvalidOperationException("private exception");
        scanner.ListSolutions(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns(_ => throw sentinel);
        using var services = Services(logging, collection => collection.AddSingleton(scanner));
        var mediator = services.GetRequiredService<WorkspaceMediator>();
        await Assert.That((await mediator.Send(new OpenFileCommand(fixture.Root, file, 0), CancellationToken.None)).Error).IsEqualTo(ExplorerError.InvalidLine);
        await Assert.That(processor.Attempts).IsEqualTo(1);
        await AssertIdentity(mediator.Send(new ListSolutionsQuery(fixture.Root), CancellationToken.None).AsTask(), sentinel);
        await Assert.That(processor.Attempts).IsEqualTo(3);
        using var recovery = Services(logging, null);
        await Assert.That((await recovery.GetRequiredService<WorkspaceMediator>().Send(new InspectSolutionQuery(fixture.Root, solution), CancellationToken.None)).IsSuccess).IsTrue();
        using var error = new StringWriter();
        await Assert.That(TuiApplication.Run(["invalid"], new(false, false, error) { LoggerFactory = logging.LoggerFactory }, () => throw new InvalidOperationException()).ExitCode).IsEqualTo(2);
        await Assert.That(error.ToString()).IsEqualTo("NDK001: This initialization build does not accept arguments." + error.NewLine);
        await Assert.That(processor.Attempts).IsEqualTo(5);
        await Assert.That(File.Exists(malformed)).IsTrue();
    }

    private static TuiLogging Capture(LogRecordCapture capture) => TuiLogging.Create(null, options => options.AddProcessor(new SimpleLogRecordExportProcessor(capture)), null);

    private static ServiceProvider Services(TuiLogging logging, Action<IServiceCollection>? configure) => WorkspaceServices.Create(collection =>
    {
        collection.AddSingleton(logging.LoggerFactory);
        configure?.Invoke(collection);
    });

    private static async Task AssertResult(CapturedLogRecord record, (string Operation, string Code, LogLevel Level) expected)
    {
        await Assert.That(record.CategoryName).IsEqualTo(WorkspaceCategory);
        await Assert.That(record.EventId).IsEqualTo(new EventId(1000, "WorkspaceResultFailed"));
        await Assert.That(record.EventId.Name).IsEqualTo("WorkspaceResultFailed");
        await Assert.That(record.Level).IsEqualTo(expected.Level);
        await Assert.That(record.Body).IsEqualTo("Workspace {Operation} returned {ErrorCode}.");
        await Assert.That(record.Attributes["Operation"]).IsEqualTo(expected.Operation);
        await Assert.That(record.Attributes["ErrorCode"]).IsEqualTo(expected.Code);
        await Assert.That(record.HasException).IsFalse();
    }

    private static async Task AssertOperationException(CapturedLogRecord record, string operation, string kind)
    {
        await Assert.That(record.CategoryName).IsEqualTo(WorkspaceCategory);
        await Assert.That(record.EventId.Id).IsEqualTo(1001);
        await Assert.That(record.EventId.Name).IsEqualTo("WorkspaceOperationException");
        await Assert.That(record.Level).IsEqualTo(LogLevel.Error);
        await Assert.That(record.Body).IsEqualTo("Workspace {Operation} threw ({Outcome}, {FailureKind}).");
        await Assert.That(record.Attributes.Keys).IsEquivalentTo(["Operation", "Outcome", "FailureKind", "{OriginalFormat}"]);
        await Assert.That(record.Attributes["{OriginalFormat}"]).IsEqualTo("Workspace {Operation} threw ({Outcome}, {FailureKind}).");
        await Assert.That(record.Attributes["Operation"]).IsEqualTo(operation);
        await Assert.That(record.Attributes["Outcome"]).IsEqualTo("unexpected");
        await Assert.That(record.Attributes["FailureKind"]).IsEqualTo(kind);
        await Assert.That(record.HasException).IsFalse();
    }

    private static async Task AssertEpic(CapturedLogRecord record, bool formatted)
    {
        await Assert.That(record.CategoryName).IsEqualTo(WorkspaceCategory);
        await Assert.That(record.EventId.Id).IsEqualTo(13);
        await Assert.That(record.EventId.Name).IsEqualTo("LogEpicItemProcessingFailure");
        await Assert.That(record.Level).IsEqualTo(LogLevel.Critical);
        await Assert.That(record.Body).IsEqualTo("Epic failure processing item!");
        await Assert.That(record.Attributes.Keys).IsEquivalentTo(["{OriginalFormat}"]);
        await Assert.That(record.Attributes["{OriginalFormat}"]).IsEqualTo("Epic failure processing item!");
        if (formatted) await Assert.That(record.FormattedMessage).IsEqualTo("Epic failure processing item!");
        await Assert.That(record.HasException).IsFalse();
    }

    private static async Task AssertIdentity<T>(Task<T> operation, Exception sentinel)
    {
        try { await operation; Assert.Fail("Expected the original exception."); }
        catch (Exception thrown) { await Assert.That(ReferenceEquals(thrown, sentinel)).IsTrue(); }
    }
}
