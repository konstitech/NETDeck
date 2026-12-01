using System.Diagnostics;
using System.Diagnostics.Metrics;
using konstitech.DotNetDeck.Application.Features.Workspace.CreateCSharpType;
using konstitech.DotNetDeck.Application.Features.Workspace.InspectSolution;
using konstitech.DotNetDeck.Application.Features.Workspace.ListSolutions;
using konstitech.DotNetDeck.Application.Features.Workspace.OpenFile;

namespace konstitech.DotNetDeck.Application.Features.Workspace;

public sealed class ExplorerDispatcher(IWorkspaceExplorer workspace, ICSharpFileWriter writer, IEditor editor)
{
    private const string InstrumentationName = "konstitech.DotNetDeck.Application.Explorer";
    private const string OperationTag = "operation";
    private const string OutcomeTag = "outcome";
    private const string ActivityPrefix = "dotnetdeck.tab1.";
    private const string FailureEvent = "dotnetdeck.tab1.failure";
    private const string DiscoverOperation = "discover";
    private const string InspectOperation = "inspect";
    private const string CreateOperation = "create";
    private const string OpenOperation = "open";
    private const string SuccessOutcome = "success";
    private const string CancelledOutcome = "cancelled";
    private const string UnexpectedOutcome = "unexpected";
    private static readonly ActivitySource Activities = new(InstrumentationName);
    private static readonly Meter Meter = new(InstrumentationName);
    private static readonly Counter<long> Operations = Meter.CreateCounter<long>("dotnetdeck.tab1.operations");

    public ExplorerResult<IReadOnlyList<string>> Send(ListSolutionsQuery query, CancellationToken cancellationToken) =>
        Observe(DiscoverOperation, (Request: query, Port: workspace, Token: cancellationToken), static state => ListSolutionsHandler.Handle(state.Request, state.Port, state.Token));

    public ExplorerResult<WorkspaceNode> Send(InspectSolutionQuery query, CancellationToken cancellationToken) =>
        Observe(InspectOperation, (Request: query, Port: workspace, Token: cancellationToken), static state => InspectSolutionHandler.Handle(state.Request, state.Port, state.Token));

    public ExplorerResult<string> Send(CreateCSharpTypeCommand command, CancellationToken cancellationToken) =>
        Observe(CreateOperation, (Request: command, Port: writer, Token: cancellationToken), static state => CreateCSharpTypeHandler.Handle(state.Request, state.Port, state.Token));

    public async Task<ExplorerResult<bool>> Send(OpenFileCommand command, CancellationToken cancellationToken)
    {
        using Activity? activity = Activities.StartActivity(ActivityPrefix + OpenOperation, ActivityKind.Internal);
        try
        {
            ExplorerResult<bool> result = await OpenFileHandler.Handle(command, editor, cancellationToken).ConfigureAwait(false);
            Record(activity, OpenOperation, result.Error);
            return result;
        }
        catch
        {
            RecordUnexpected(activity, OpenOperation);
            throw;
        }
    }

    private static ExplorerResult<T> Observe<TState, T>(string operation, TState state, Func<TState, ExplorerResult<T>> invoke)
    {
        using Activity? activity = Activities.StartActivity(ActivityPrefix + operation, ActivityKind.Internal);
        try
        {
            ExplorerResult<T> result = invoke(state);
            Record(activity, operation, result.Error);
            return result;
        }
        catch
        {
            RecordUnexpected(activity, operation);
            throw;
        }
    }

    private static void Record(Activity? activity, string operation, ExplorerError error)
    {
        string outcome = error switch
        {
            ExplorerError.None => SuccessOutcome,
            ExplorerError.Cancelled => CancelledOutcome,
            _ => error.ToString()
        };
        RecordOutcome(activity, operation, outcome);
        if (error == ExplorerError.None) activity?.SetStatus(ActivityStatusCode.Ok);
    }

    private static void RecordUnexpected(Activity? activity, string operation) =>
        RecordOutcome(activity, operation, UnexpectedOutcome);

    private static void RecordOutcome(Activity? activity, string operation, string outcome)
    {
        TagList tags = new() { { OperationTag, operation }, { OutcomeTag, outcome } };
        Operations.Add(1, tags);
        if (activity is null) return;
        activity.SetTag(OperationTag, operation);
        activity.SetTag(OutcomeTag, outcome);
        if (outcome is SuccessOutcome or CancelledOutcome) return;
        activity.SetStatus(ActivityStatusCode.Error);
        activity.AddEvent(new ActivityEvent(FailureEvent, tags: new ActivityTagsCollection(tags)));
    }
}
