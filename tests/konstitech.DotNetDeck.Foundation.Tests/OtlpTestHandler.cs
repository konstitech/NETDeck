using System.Net;

namespace konstitech.DotNetDeck.Foundation.Tests;

internal sealed class OtlpTestHandler : HttpMessageHandler
{
    private readonly HttpStatusCode? status;
    private readonly TaskCompletionSource attempted = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private int attempts;
    private int disposeCount;

    internal OtlpTestHandler(HttpStatusCode? status) => this.status = status;

    internal int Attempts => Volatile.Read(ref attempts);
    internal Uri? Destination { get; private set; }
    internal HttpMethod? Method { get; private set; }
    internal string? ContentType { get; private set; }
    internal bool HasPrivateHeaders { get; private set; }
    internal int DisposeCount => Volatile.Read(ref disposeCount);
    internal Task Attempted => attempted.Task;

    protected override HttpResponseMessage Send(HttpRequestMessage request, CancellationToken cancellationToken) => Respond(request);

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) => Task.FromResult(Respond(request));

    private HttpResponseMessage Respond(HttpRequestMessage request)
    {
        try
        {
            Interlocked.Increment(ref attempts);
            Destination = request.RequestUri;
            Method = request.Method;
            ContentType = request.Content?.Headers.ContentType?.MediaType;
            HasPrivateHeaders = request.Headers.Contains("Authorization") || request.Headers.Contains("Cookie")
                || request.Headers.Contains("baggage") || request.Headers.Contains("x-ndk-secret");
            return status is { } code ? new HttpResponseMessage(code) : throw new HttpRequestException("Injected sink failure");
        }
        finally
        {
            attempted.TrySetResult();
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) Interlocked.Increment(ref disposeCount);
        base.Dispose(disposing);
    }
}
