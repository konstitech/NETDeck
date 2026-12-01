using System.Diagnostics;
using System.Diagnostics.Metrics;
using konstitech.DotNetDeck.Application.Features.Workspace.CreateCSharpType;
using konstitech.DotNetDeck.Application.Features.Workspace.InspectSolution;
using konstitech.DotNetDeck.Application.Features.Workspace.ListSolutions;
using konstitech.DotNetDeck.Application.Features.Workspace.OpenFile;
using Mediator;

namespace konstitech.DotNetDeck.Application.Features.Workspace;

internal sealed class WorkspaceTelemetryBehavior :
    IPipelineBehavior<ListSolutionsQuery, ExplorerResult<IReadOnlyList<string>>>,
    IPipelineBehavior<InspectSolutionQuery, ExplorerResult<WorkspaceNode>>,
    IPipelineBehavior<CreateCSharpTypeCommand, ExplorerResult<string>>,
    IPipelineBehavior<OpenFileCommand, ExplorerResult<bool>>
{
    private const string InstrumentationName = "konstitech.DotNetDeck.Application.Explorer";
    private const string OperationTag = "operation";
    private const string OutcomeTag = "outcome";
    private const string ActivityPrefix = "dotnetdeck.tab1.";
    private const string FailureEvent = "dotnetdeck.tab1.failure";
    private const string OperationsName = "dotnetdeck.tab1.operations";
    private const string DiscoverOperation = "discover";
    private const string InspectOperation = "inspect";
    private const string CreateOperation = "create";
    private const string OpenOperation = "open";
    private const string SuccessOutcome = "success";
    private const string CancelledOutcome = "cancelled";
    private const string UnexpectedOutcome = "unexpected";
    private static readonly ActivitySource Activities = new(InstrumentationName);
    private static readonly Meter Meter = new(InstrumentationName);
    private static readonly Counter<long> Operations = Meter.CreateCounter<long>(OperationsName);

    public ValueTask<ExplorerResult<IReadOnlyList<string>>> Handle(ListSolutionsQuery message, MessageHandlerDelegate<ListSolutionsQuery, ExplorerResult<IReadOnlyList<string>>> next, CancellationToken cancellationToken) =>
        Observe((DiscoverOperation, message), next, cancellationToken);

    public ValueTask<ExplorerResult<WorkspaceNode>> Handle(InspectSolutionQuery message, MessageHandlerDelegate<InspectSolutionQuery, ExplorerResult<WorkspaceNode>> next, CancellationToken cancellationToken) =>
        Observe((InspectOperation, message), next, cancellationToken);

    public ValueTask<ExplorerResult<string>> Handle(CreateCSharpTypeCommand message, MessageHandlerDelegate<CreateCSharpTypeCommand, ExplorerResult<string>> next, CancellationToken cancellationToken) =>
        Observe((CreateOperation, message), next, cancellationToken);

    public ValueTask<ExplorerResult<bool>> Handle(OpenFileCommand message, MessageHandlerDelegate<OpenFileCommand, ExplorerResult<bool>> next, CancellationToken cancellationToken) =>
        Observe((OpenOperation, message), next, cancellationToken);

    private static async ValueTask<ExplorerResult<TValue>> Observe<TMessage, TValue>(
        (string Operation, TMessage Message) request,
        MessageHandlerDelegate<TMessage, ExplorerResult<TValue>> next, CancellationToken cancellationToken)
        where TMessage : notnull, IMessage
    {
        using Activity? activity = Activities.StartActivity(ActivityPrefix + request.Operation, ActivityKind.Internal);
        try
        {
            ExplorerResult<TValue> result = await next(request.Message, cancellationToken).ConfigureAwait(false);
            Record(activity, request.Operation, result.Error);
            return result;
        }
        catch
        {
            RecordOutcome(activity, request.Operation, UnexpectedOutcome);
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
