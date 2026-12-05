using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using OpenTelemetry;
using OpenTelemetry.Exporter;
using OpenTelemetry.Logs;
using OpenTelemetry.Resources;

namespace konstitech.DotNetDeck.Tui;

internal sealed class TuiLogging : IDisposable
{
    internal const string EndpointVariable = "DOTNETDECK_OTLP_LOGS_ENDPOINT";
    private const string LogsPath = "/v1/logs";
    private const string LoopbackV4 = "127.0.0.1";
    private const string LoopbackV6 = "[::1]";
    private const string CategoryPrefix = "konstitech.DotNetDeck.";
    private const string ServiceNameKey = "service.name";
    private const string ServiceName = "dotnet-deck";
    private const int TimeoutMilliseconds = 1_000;
    private const int MaximumResponseBytes = 65_536;
    private const int QueueSize = 256;
    private const int BatchSize = 64;
    private readonly ServiceProvider services;
    private readonly HttpClient? transport;

    private TuiLogging(ServiceProvider services, ILoggerFactory loggerFactory, HttpClient? transport)
    {
        this.services = services;
        LoggerFactory = loggerFactory;
        this.transport = transport;
    }

    internal ILoggerFactory LoggerFactory { get; }

    internal static TuiLogging Create(string? endpoint, Action<OpenTelemetryLoggerOptions>? configure, Func<HttpClient>? createHttpClient)
    {
        Uri? destination = ParseEndpoint(endpoint);
        HttpClient? client = null;
        ServiceProvider? provider = null;
        try
        {
            if (destination is not null) client = createHttpClient is null ? CreateHttpClient() : createHttpClient();
            provider = CreateProvider(destination, client, configure);
            ILoggerFactory factory = provider.GetRequiredService<ILoggerFactory>();
            _ = provider.GetRequiredService<LoggerProvider>();
            return new TuiLogging(provider, factory, client);
        }
        catch
        {
            try { provider?.Dispose(); }
            finally { client?.Dispose(); }
            throw;
        }
    }

    private static Uri? ParseEndpoint(string? value)
    {
        if (string.IsNullOrWhiteSpace(value) || value.AsSpan().IndexOfAny('@', '?', '#') >= 0) return null;
        if (!Uri.TryCreate(value, UriKind.Absolute, out Uri? uri) || !uri.IsWellFormedOriginalString()) return null;
        if (!HasValidEndpointShape(uri)) return null;
        if (uri.Scheme == Uri.UriSchemeHttps) return uri;
        return uri.Scheme == Uri.UriSchemeHttp && uri.Host is LoopbackV4 or LoopbackV6 ? uri : null;
    }

    private static bool HasValidEndpointShape(Uri uri) =>
        !string.IsNullOrEmpty(uri.Host) && uri.AbsolutePath == LogsPath &&
        uri.UserInfo.Length == 0 && uri.Query.Length == 0 && uri.Fragment.Length == 0;

    private static HttpClient CreateHttpClient()
    {
        SocketsHttpHandler handler = new()
        {
            AllowAutoRedirect = false,
            UseCookies = false,
            UseProxy = false,
            ActivityHeadersPropagator = null
        };
        return new HttpClient(handler) { Timeout = TimeSpan.FromMilliseconds(TimeoutMilliseconds), MaxResponseContentBufferSize = MaximumResponseBytes };
    }

    private static ServiceProvider CreateProvider(Uri? endpoint, HttpClient? transport, Action<OpenTelemetryLoggerOptions>? configure)
    {
        ServiceCollection collection = new();
        collection.AddSingleton<IConfiguration>(static _ => new ConfigurationManager());
        collection.AddLogging(builder =>
        {
            builder.SetMinimumLevel(LogLevel.None);
            builder.AddFilter(CategoryPrefix, LogLevel.Information);
            builder.AddOpenTelemetry(options =>
            {
                options.IncludeScopes = false;
                options.IncludeFormattedMessage = false;
                options.ParseStateValues = true;
                options.SetResourceBuilder(ResourceBuilder.CreateEmpty().AddAttributes([new KeyValuePair<string, object>(ServiceNameKey, ServiceName)]));
                if (endpoint is not null && transport is not null) ConfigureExporter(options, endpoint, transport);
                configure?.Invoke(options);
            });
        });
        return collection.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true, ValidateOnBuild = true });
    }

    private static void ConfigureExporter(OpenTelemetryLoggerOptions options, Uri endpoint, HttpClient transport)
    {
        options.AddOtlpExporter((exporter, processor) =>
        {
            exporter.Protocol = OtlpExportProtocol.HttpProtobuf;
            exporter.Endpoint = endpoint;
            exporter.Headers = null;
            exporter.Compression = OtlpExportCompression.None;
            exporter.TimeoutMilliseconds = TimeoutMilliseconds;
            exporter.MaxResponseSizeBytes = MaximumResponseBytes;
            exporter.HttpClientFactory = () => transport;
            processor.ExportProcessorType = ExportProcessorType.Batch;
            processor.BatchExportProcessorOptions.MaxQueueSize = QueueSize;
            processor.BatchExportProcessorOptions.MaxExportBatchSize = BatchSize;
            processor.BatchExportProcessorOptions.ScheduledDelayMilliseconds = TimeoutMilliseconds;
            processor.BatchExportProcessorOptions.ExporterTimeoutMilliseconds = TimeoutMilliseconds;
        });
    }

    public void Dispose()
    {
        try { services.Dispose(); }
        finally { transport?.Dispose(); }
    }
}
