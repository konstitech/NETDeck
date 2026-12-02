using System.Diagnostics;
using Microsoft.Extensions.Logging;
using OpenTelemetry.Logs;

namespace konstitech.DotNetDeck.Foundation.Tests;

internal sealed class CapturedLogRecord
{
    internal CapturedLogRecord(LogRecord record)
    {
        EventId = record.EventId;
        CategoryName = record.CategoryName;
        Level = record.LogLevel;
        Body = record.Body;
        FormattedMessage = record.FormattedMessage;
        Attributes = record.Attributes?.ToDictionary(pair => pair.Key, pair => pair.Value)
            ?? new Dictionary<string, object?>();
        HasException = record.Exception is not null;
        var scopes = new[] { false };
        record.ForEachScope(static (_, state) => state[0] = true, scopes);
        HasScopes = scopes[0];
        TraceId = record.TraceId;
        SpanId = record.SpanId;
    }

    internal EventId EventId { get; }
    internal string? CategoryName { get; }
    internal LogLevel Level { get; }
    internal string? Body { get; }
    internal string? FormattedMessage { get; }
    internal IReadOnlyDictionary<string, object?> Attributes { get; }
    internal bool HasException { get; }
    internal bool HasScopes { get; }
    internal ActivityTraceId TraceId { get; }
    internal ActivitySpanId SpanId { get; }
}
