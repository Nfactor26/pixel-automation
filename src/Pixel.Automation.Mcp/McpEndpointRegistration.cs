#nullable enable
using Microsoft.Extensions.DependencyInjection;
using ModelContextProtocol.Server;
using Pixel.Automation.Applications;
using Pixel.Automation.Core.Models;

namespace Pixel.Automation.Mcp;

public delegate Task ApplicationPostCreateCallback(ApplicationDescription application);
public delegate Task ApplicationPostUpdateCallback(ApplicationDescription application, string revision);
public delegate Task ApplicationPostScreenCreateCallback(string applicationId, string screenId);

/// <summary>Registers the reusable application services and MCP tool group.</summary>
public static class McpEndpointRegistration
{
    /// <summary>Registers existing application services for the application tool adapter.</summary>
    public static IServiceCollection AddApplicationMcpServices(this IServiceCollection services,
        IApplicationTypeRegistry typeRegistry, ApplicationSchemaService schemaService,
        ApplicationRepositoryQueryService queryService, IApplicationCreationService creationService,
        IApplicationUpdateService updateService, IApplicationScreenCreationService screenCreationService)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddSingleton(typeRegistry);
        services.AddSingleton(schemaService);
        services.AddSingleton(queryService);
        services.AddSingleton(creationService);
        services.AddSingleton(updateService);
        services.AddSingleton(screenCreationService);
        services.AddSingleton<McpToolRunner>();
        return services;
    }

    /// <summary>Adds application and control tools with independent optional create and update callbacks.</summary>
    public static IMcpServerBuilder AddApplicationMcpTools(this IMcpServerBuilder serverBuilder,
        Func<ApplicationDescription, Task>? postCreateCallback = null,
        Func<ApplicationDescription, string, Task>? postUpdateCallback = null,
        Func<string, string, Task>? postScreenCreateCallback = null)
    {
        ArgumentNullException.ThrowIfNull(serverBuilder);
        if (postCreateCallback != null)
            serverBuilder.Services.AddSingleton(new ApplicationPostCreateCallback(postCreateCallback));
        if (postUpdateCallback != null)
            serverBuilder.Services.AddSingleton(new ApplicationPostUpdateCallback(postUpdateCallback));
        if (postScreenCreateCallback != null)
            serverBuilder.Services.AddSingleton(new ApplicationPostScreenCreateCallback(postScreenCreateCallback));
        return serverBuilder.WithTools<ApplicationMcpTools>();
    }
}
