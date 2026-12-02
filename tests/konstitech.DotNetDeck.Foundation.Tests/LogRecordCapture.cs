using System.Collections.Concurrent;
using OpenTelemetry;
using OpenTelemetry.Logs;

namespace konstitech.DotNetDeck.Foundation.Tests;

internal sealed class LogRecordCapture : BaseExporter<LogRecord>
{
    private readonly ConcurrentQueue<CapturedLogRecord> records = new();
    private int disposeCount;

    internal int DisposeCount => Volatile.Read(ref disposeCount);

    public override ExportResult Export(in Batch<LogRecord> batch)
    {
        foreach (LogRecord record in batch) records.Enqueue(new CapturedLogRecord(record));
        return ExportResult.Success;
    }

    internal CapturedLogRecord[] Snapshot() => records.ToArray();

    protected override void Dispose(bool disposing)
    {
        if (disposing) Interlocked.Increment(ref disposeCount);
        base.Dispose(disposing);
    }
}
