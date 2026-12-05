using konstitech.DotNetDeck.Application.Features.Workspace;
using konstitech.DotNetDeck.Application.Features.Workspace.CreateCSharpType;
using konstitech.DotNetDeck.Application.Features.Workspace.InspectSolution;
using konstitech.DotNetDeck.Application.Features.Workspace.ListSolutions;
using konstitech.DotNetDeck.Application.Features.Workspace.OpenFile;
using konstitech.DotNetDeck.Infrastructure.Features.Workspace.Browse;
using konstitech.DotNetDeck.Infrastructure.Features.Workspace.CreateCSharpType;
using konstitech.DotNetDeck.Infrastructure.Features.Workspace.OpenFile;
using Mediator;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace konstitech.DotNetDeck.Tui.Features.Workspace;

internal static class WorkspaceServices
{
    internal static ServiceProvider Create(Action<IServiceCollection>? configure)
    {
        ServiceCollection services = new();
        services.AddSingleton<IWorkspaceExplorer, WorkspaceScanner>();
        services.AddSingleton<ICSharpFileWriter, CSharpFileWriter>();
        services.AddSingleton<IEditor, ZedEditor>();
        services.AddMediator(options =>
        {
            options.Assemblies = [typeof(ListSolutionsQuery)];
            options.Namespace = "konstitech.DotNetDeck.Tui.Generated";
            options.GenerateTypesAsInternal = true;
            options.ServiceLifetime = ServiceLifetime.Singleton;
        });
        services.AddSingleton<IPipelineBehavior<ListSolutionsQuery, ExplorerResult<IReadOnlyList<string>>>, WorkspaceTelemetryBehavior>();
        services.AddSingleton<IPipelineBehavior<InspectSolutionQuery, ExplorerResult<WorkspaceNode>>, WorkspaceTelemetryBehavior>();
        services.AddSingleton<IPipelineBehavior<CreateCSharpTypeCommand, ExplorerResult<string>>, WorkspaceTelemetryBehavior>();
        services.AddSingleton<IPipelineBehavior<OpenFileCommand, ExplorerResult<bool>>, WorkspaceTelemetryBehavior>();
        configure?.Invoke(services);
        services.TryAddSingleton<ILoggerFactory>(NullLoggerFactory.Instance);
        services.AddSingleton(static provider => provider.GetRequiredService<ILoggerFactory>().CreateLogger<WorkspaceTelemetryBehavior>());
        services.AddSingleton(static provider => provider.GetRequiredService<ILoggerFactory>().CreateLogger<WorkspaceScanner>());
        return services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true, ValidateOnBuild = true });
    }
}
