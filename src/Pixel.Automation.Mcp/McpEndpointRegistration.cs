#nullable enable
using Microsoft.Extensions.DependencyInjection;
using ModelContextProtocol.Server;
using Pixel.Automation.Applications;
using Pixel.Automation.Core.Models;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Pixel.Automation.Projects;

namespace Pixel.Automation.Mcp;

public delegate Task ApplicationPostCreateCallback(ApplicationDescription application);
public delegate Task ApplicationPostUpdateCallback(ApplicationDescription application, string revision);
public delegate Task ApplicationPostScreenCreateCallback(string applicationId, string screenId);
public delegate Task<bool> ApplicationPostControlCreateCallback(string applicationId, string screenId,
    string controlId, Version version);

/// <summary>Registers the reusable application services and MCP tool group.</summary>
public static class McpEndpointRegistration
{
    /// <summary>Registers existing application services for the application tool adapter.</summary>
    public static IServiceCollection AddApplicationMcpServices(this IServiceCollection services,
        IApplicationTypeRegistry typeRegistry, ApplicationSchemaService schemaService,
        ApplicationRepositoryQueryService queryService, IApplicationCreationService creationService,
        IApplicationUpdateService updateService, IApplicationScreenCreationService screenCreationService,
        IApplicationControlRegistrationService controlRegistrationService)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddSingleton(typeRegistry);
        services.AddSingleton(schemaService);
        services.AddSingleton(queryService);
        services.AddSingleton(creationService);
        services.AddSingleton(updateService);
        services.AddSingleton(screenCreationService);
        services.AddSingleton(controlRegistrationService);
        services.AddSingleton<McpToolRunner>();
        return services;
    }

    /// <summary>Adds application and control tools with independent optional create and update callbacks.</summary>
    public static IMcpServerBuilder AddApplicationMcpTools(this IMcpServerBuilder serverBuilder,
        Func<ApplicationDescription, Task>? postCreateCallback = null,
        Func<ApplicationDescription, string, Task>? postUpdateCallback = null,
        Func<string, string, Task>? postScreenCreateCallback = null,
        Func<string, string, string, Version, Task<bool>>? postControlCreateCallback = null)
    {
        ArgumentNullException.ThrowIfNull(serverBuilder);
        if (postCreateCallback != null)
            serverBuilder.Services.AddSingleton(new ApplicationPostCreateCallback(postCreateCallback));
        if (postUpdateCallback != null)
            serverBuilder.Services.AddSingleton(new ApplicationPostUpdateCallback(postUpdateCallback));
        if (postScreenCreateCallback != null)
            serverBuilder.Services.AddSingleton(new ApplicationPostScreenCreateCallback(postScreenCreateCallback));
        if (postControlCreateCallback != null)
            serverBuilder.Services.AddSingleton(new ApplicationPostControlCreateCallback(postControlCreateCallback));
        return serverBuilder.WithTools<ApplicationMcpTools>();
    }

    /// <summary>Registers the read-only automation project catalog for project MCP tools.</summary>
    public static IServiceCollection AddAutomationProjectMcpServices(this IServiceCollection services,
        IAutomationProjectCatalog catalog, IAutomationProjectManagementService? managementService = null)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddSingleton(catalog);
        if (managementService != null)
            services.AddSingleton(managementService);
        services.TryAddSingleton<McpToolRunner>();
        return services;
    }

    /// <summary>Adds automation project discovery, exact-version, and management tools.</summary>
    public static IMcpServerBuilder AddAutomationProjectMcpTools(this IMcpServerBuilder serverBuilder)
    {
        ArgumentNullException.ThrowIfNull(serverBuilder);
        return serverBuilder.WithTools<AutomationProjectMcpTools>();
    }
}
