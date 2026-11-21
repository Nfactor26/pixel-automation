#nullable enable
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Hosting;
using ModelContextProtocol.AspNetCore;
using ModelContextProtocol.Server;
using Pixel.Automation.AppExplorer.ViewModels.Application;
using Pixel.Automation.AppExplorer.ViewModels.Repository;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using Serilog;

namespace Pixel.Automation.Designer.ViewModels.Mcp;

/// <summary>Local configuration for the optional Designer MCP endpoint.</summary>
public sealed record DesignerMcpEndpointOptions(bool Enabled, int Port, string? BearerToken)
{
    public const int DefaultPort = 8765;
    public const string BearerTokenEnvironmentVariable = "PIXEL_DESIGNER_MCP_BEARER_TOKEN";
}

/// <summary>Hosts the Designer read tools over authenticated loopback Streamable HTTP.</summary>
public sealed class DesignerMcpEndpoint : IAsyncDisposable
{
    private readonly DesignerMcpEndpointOptions options;
    private readonly ApplicationTypeRegistry typeRegistry;
    private readonly ApplicationSchemaService schemaService;
    private readonly ApplicationRepositoryQueryService queryService;
    private readonly ApplicationCreationService creationService;
    private readonly IApplicationExplorerUpdater explorerUpdater;
    private WebApplication? application;

    private DesignerMcpEndpoint(DesignerMcpEndpointOptions options, ApplicationTypeRegistry typeRegistry,
        ApplicationSchemaService schemaService, ApplicationRepositoryQueryService queryService,
        ApplicationCreationService creationService, IApplicationExplorerUpdater explorerUpdater)
    {
        this.options = options;
        this.typeRegistry = typeRegistry;
        this.schemaService = schemaService;
        this.queryService = queryService;
        this.creationService = creationService;
        this.explorerUpdater = explorerUpdater;
    }

    /// <summary>The actual loopback MCP URI after the server starts.</summary>
    public Uri EndpointUri { get; private set; } = null!;

    /// <summary>Starts an endpoint only when explicitly enabled; disabled mode opens no listener.</summary>
    public static async Task<DesignerMcpEndpoint?> StartIfEnabledAsync(DesignerMcpEndpointOptions options,
        ApplicationTypeRegistry typeRegistry, ApplicationSchemaService schemaService,
        ApplicationRepositoryQueryService queryService, ApplicationCreationService creationService,
        IApplicationExplorerUpdater explorerUpdater, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(options);
        if (!options.Enabled) return null;
        if (string.IsNullOrWhiteSpace(options.BearerToken))
            throw new InvalidOperationException($"Set {DesignerMcpEndpointOptions.BearerTokenEnvironmentVariable} before enabling the Designer MCP endpoint.");
        if (options.Port is < 1 or > 65535)
            throw new ArgumentOutOfRangeException(nameof(options), "MCP port must be between 1 and 65535.");
        ArgumentNullException.ThrowIfNull(typeRegistry);
        ArgumentNullException.ThrowIfNull(schemaService);
        ArgumentNullException.ThrowIfNull(queryService);
        ArgumentNullException.ThrowIfNull(creationService);
        ArgumentNullException.ThrowIfNull(explorerUpdater);

        var endpoint = new DesignerMcpEndpoint(options, typeRegistry, schemaService, queryService, creationService, explorerUpdater);
        await endpoint.StartAsync(cancellationToken).ConfigureAwait(false);
        return endpoint;
    }

    /// <summary>Stops accepting requests. Safe to call before disposal.</summary>
    public Task StopAsync(CancellationToken cancellationToken = default) =>
        application?.StopAsync(cancellationToken) ?? Task.CompletedTask;

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        if (application != null)
        {
            await application.DisposeAsync().ConfigureAwait(false);
            application = null;
        }
    }

    /// <summary>Identifies Kestrel bind failures caused by an occupied port.</summary>
    public static bool IsAddressInUse(Exception exception) =>
        exception is SocketException { SocketErrorCode: SocketError.AddressAlreadyInUse }
        || exception.InnerException is not null && IsAddressInUse(exception.InnerException);

    private async Task StartAsync(CancellationToken cancellationToken)
    {
        var builder = WebApplication.CreateSlimBuilder(new WebApplicationOptions
        {
            ApplicationName = typeof(DesignerMcpEndpoint).Assembly.GetName().Name,
            EnvironmentName = Environments.Production
        });
        builder.Host.UseSerilog(Log.Logger, dispose: false);
        builder.WebHost.ConfigureKestrel(server => server.Listen(IPAddress.Loopback, options.Port));
        builder.Services.AddSingleton(typeRegistry);
        builder.Services.AddSingleton(schemaService);
        builder.Services.AddSingleton(queryService);
        builder.Services.AddSingleton(creationService);
        builder.Services.AddSingleton(explorerUpdater);
        builder.Services.AddSingleton<McpToolRunner>();
        builder.Services.AddMcpServer()
            .WithHttpTransport(transport => transport.SessionMode = HttpServerSessionMode.Stateless)
            .WithTools<ApplicationMcpTools>();

        var candidate = builder.Build();
        candidate.Use(async (context, next) =>
        {
            if (!IsAllowedHost(context.Request.Host, options.Port)
                || !IsAllowedOrigin(context.Request.Headers.Origin, context.Request.Host))
            {
                context.Response.StatusCode = StatusCodes.Status403Forbidden;
                return;
            }

            if (!HasValidBearerToken(context.Request.Headers.Authorization, options.BearerToken!))
            {
                context.Response.StatusCode = StatusCodes.Status401Unauthorized;
                context.Response.Headers.WWWAuthenticate = "Bearer";
                return;
            }

            await next(context);
        });
        candidate.MapMcp("/mcp");

        try
        {
            await candidate.StartAsync(cancellationToken).ConfigureAwait(false);
            application = candidate;
            EndpointUri = new Uri($"http://127.0.0.1:{options.Port}/mcp");
        }
        catch
        {
            await candidate.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    private static bool IsAllowedHost(HostString host, int configuredPort)
    {
        if (!IsLoopbackHost(host.Host)) return false;
        return host.Port == configuredPort;
    }

    private static bool IsAllowedOrigin(string? origin, HostString requestHost)
    {
        // Native MCP clients commonly omit Origin. Browsers must identify this same loopback endpoint.
        if (string.IsNullOrEmpty(origin)) return true;
        if (!Uri.TryCreate(origin, UriKind.Absolute, out var originUri)
            || !string.Equals(originUri.Scheme, Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase)
            || originUri.AbsolutePath != "/" || originUri.Query.Length != 0 || originUri.Fragment.Length != 0
            || originUri.UserInfo.Length != 0 || !IsLoopbackHost(originUri.Host)) return false;
        return requestHost.Port == originUri.Port;
    }

    private static bool IsLoopbackHost(string host) =>
        string.Equals(host, "localhost", StringComparison.OrdinalIgnoreCase)
        || IPAddress.TryParse(host, out var address) && IPAddress.IsLoopback(address);

    private static bool HasValidBearerToken(string? authorization, string expectedToken)
    {
        if (!AuthenticationHeaderValue.TryParse(authorization, out var parsed)
            || !string.Equals(parsed.Scheme, "Bearer", StringComparison.OrdinalIgnoreCase)
            || string.IsNullOrEmpty(parsed.Parameter)) return false;
        var expectedBytes = Encoding.UTF8.GetBytes(expectedToken);
        var suppliedBytes = Encoding.UTF8.GetBytes(parsed.Parameter);
        return expectedBytes.Length == suppliedBytes.Length
            && CryptographicOperations.FixedTimeEquals(expectedBytes, suppliedBytes);
    }
}
