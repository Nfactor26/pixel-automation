#nullable enable
using Microsoft.Extensions.DependencyInjection;
using ModelContextProtocol.Server;
using Pixel.Automation.Applications;
using Pixel.Automation.Core.Models;

namespace Pixel.Automation.Mcp;

/// <summary>Registers the reusable application services and MCP tool group.</summary>
public static class McpEndpointRegistration
{
    /// <summary>Registers existing application services for the application tool adapter.</summary>
    public static IServiceCollection AddApplicationMcpServices(this IServiceCollection services,
        IApplicationTypeRegistry typeRegistry, ApplicationSchemaService schemaService,
        ApplicationRepositoryQueryService queryService, IApplicationCreationService creationService)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddSingleton(typeRegistry);
        services.AddSingleton(schemaService);
        services.AddSingleton(queryService);
        services.AddSingleton(creationService);
        services.AddSingleton<McpToolRunner>();
        return services;
    }

    /// <summary>Adds application and control tools, with an optional post-create host callback.</summary>
    public static IMcpServerBuilder AddApplicationMcpTools(this IMcpServerBuilder serverBuilder,
        Func<ApplicationDescription, Task>? postCreateCallback = null)
    {
        ArgumentNullException.ThrowIfNull(serverBuilder);
        if (postCreateCallback != null)
            serverBuilder.Services.AddSingleton(postCreateCallback);
        return serverBuilder.WithTools<ApplicationMcpTools>();
    }
}
