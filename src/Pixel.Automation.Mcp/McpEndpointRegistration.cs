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
        ApplicationTypeRegistry typeRegistry, ApplicationSchemaService schemaService,
        ApplicationRepositoryQueryService queryService, ApplicationCreationService creationService,
        Func<ApplicationDescription, Task>? postCreateCallback = null)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddSingleton(typeRegistry);
        services.AddSingleton(schemaService);
        services.AddSingleton(queryService);
        services.AddSingleton(creationService);
        if (postCreateCallback != null)
            services.AddSingleton(postCreateCallback);
        services.AddSingleton<McpToolRunner>();
        return services;
    }

    /// <summary>Adds the application and control tools to an MCP server builder.</summary>
    public static IMcpServerBuilder AddApplicationMcpTools(this IMcpServerBuilder serverBuilder)
    {
        ArgumentNullException.ThrowIfNull(serverBuilder);
        return serverBuilder.WithTools<ApplicationMcpTools>();
    }
}
