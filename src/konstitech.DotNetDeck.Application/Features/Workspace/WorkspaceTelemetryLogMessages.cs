using Microsoft.Extensions.Logging;

namespace konstitech.DotNetDeck.Application.Features.Workspace;

internal static partial class WorkspaceTelemetryLogMessages
{
    [LoggerMessage(EventId = 13, Level = LogLevel.Critical, Message = "Epic failure processing item!")]
    internal static partial void LogEpicItemProcessingFailure(this ILogger<WorkspaceTelemetryBehavior> logger);
}
