#nullable enable
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using NSubstitute;
using NUnit.Framework;
using Pixel.Automation.AppExplorer.ViewModels.Application;
using Pixel.Automation.AppExplorer.ViewModels.Repository;
using Pixel.Automation.Core.Controls;
using Pixel.Automation.Core.Interfaces;
using Pixel.Automation.Core.Models;
using Pixel.Automation.Designer.ViewModels.Mcp;
using Pixel.Automation.Web.Playwright.Components;
using Pixel.Persistence.Services.Client;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Text.Json;
using System.Threading.Tasks;

namespace Pixel.Automation.AppExplorer.ViewModels.Tests;

[TestFixture]
public sealed class DesignerMcpEndpointFixture
{
    private const string BearerToken = "test-only-designer-token-value";

    [Test]
    public async Task StreamableHttpClientDiscoversToolsReadsJsonAndMapsQueryErrors()
    {
        var setup = CreateServices();
        var port = GetAvailablePort();
        await using var endpoint = await DesignerMcpEndpoint.StartIfEnabledAsync(
            new DesignerMcpEndpointOptions(true, port, BearerToken), setup.Registry, setup.SchemaService, setup.QueryService);
        Assert.That(endpoint, Is.Not.Null);

        using var unauthenticatedClient = new HttpClient();
        var missingTokenResponse = await unauthenticatedClient.PostAsync(endpoint!.EndpointUri, new StringContent("{}"));
        Assert.That(missingTokenResponse.StatusCode, Is.EqualTo(HttpStatusCode.Unauthorized));
        using var incorrectTokenRequest = new HttpRequestMessage(HttpMethod.Post, endpoint.EndpointUri)
        {
            Content = new StringContent("{}")
        };
        incorrectTokenRequest.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", "wrong-token");
        var incorrectTokenResponse = await unauthenticatedClient.SendAsync(incorrectTokenRequest);
        Assert.That(incorrectTokenResponse.StatusCode, Is.EqualTo(HttpStatusCode.Unauthorized));

        using var unexpectedOriginRequest = new HttpRequestMessage(HttpMethod.Post, endpoint.EndpointUri)
        {
            Content = new StringContent("{}")
        };
        unexpectedOriginRequest.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", BearerToken);
        unexpectedOriginRequest.Headers.Add("Origin", "https://malicious.example");
        var unexpectedOriginResponse = await unauthenticatedClient.SendAsync(unexpectedOriginRequest);
        Assert.That(unexpectedOriginResponse.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));

        using var unexpectedHostRequest = new HttpRequestMessage(HttpMethod.Post, endpoint.EndpointUri)
        {
            Content = new StringContent("{}")
        };
        unexpectedHostRequest.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", BearerToken);
        unexpectedHostRequest.Headers.Host = $"unexpected.example:{port}";
        var unexpectedHostResponse = await unauthenticatedClient.SendAsync(unexpectedHostRequest);
        Assert.That(unexpectedHostResponse.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));

        var transport = new HttpClientTransport(new HttpClientTransportOptions
        {
            Endpoint = endpoint.EndpointUri,
            TransportMode = HttpTransportMode.StreamableHttp,
            AdditionalHeaders = new Dictionary<string, string> { ["Authorization"] = $"Bearer {BearerToken}" }
        });
        var client = await McpClient.CreateAsync(transport);

        var tools = await client.ListToolsAsync();
        Assert.That(tools.Select(tool => tool.Name), Is.EquivalentTo(new[]
        {
            "list_application_types", "list_applications", "get_application", "list_controls", "get_control"
        }));

        var typeList = await client.CallToolAsync("list_application_types");
        Assert.That(typeList.IsError, Is.Not.True);
        var typeJson = GetStructuredJson(typeList);
        Assert.That(typeJson.GetProperty("items").EnumerateArray().Any(item =>
            item.GetProperty("typeKey").GetString() == ApplicationTypeRegistry.GetTypeKey(typeof(WebApplication))), Is.True);
        Assert.That(typeJson.GetProperty("selectedType").ValueKind, Is.EqualTo(JsonValueKind.Null));

        var selectedType = await client.CallToolAsync("list_application_types", new Dictionary<string, object?>
        {
            ["typeKey"] = ApplicationTypeRegistry.GetTypeKey(typeof(WebApplication))
        });
        var selectedTypeJson = GetStructuredJson(selectedType);
        Assert.That(selectedTypeJson.GetProperty("selectedType").GetProperty("settingsSchema").GetProperty("properties").TryGetProperty("TargetUri", out _), Is.True);
        Assert.That(selectedTypeJson.GetProperty("selectedType").GetProperty("controlIdentitySchemas").GetArrayLength(), Is.EqualTo(1));

        var applications = await client.CallToolAsync("list_applications");
        var applicationJson = GetStructuredJson(applications);
        Assert.That(applicationJson.GetProperty("items")[0].GetProperty("name").GetString(), Is.EqualTo("Before"));

        var applicationRead = await client.CallToolAsync("get_application", new Dictionary<string, object?>
        {
            ["applicationId"] = setup.Application.ApplicationId
        });
        var applicationDetailJson = GetStructuredJson(applicationRead);
        Assert.That(applicationDetailJson.GetProperty("settings").GetProperty("TargetUri").GetString(), Is.EqualTo("https://www.bing.com"));
        Assert.That(applicationDetailJson.GetProperty("screens")[0].GetProperty("name").GetString(), Is.EqualTo("Home"));

        var controls = await client.CallToolAsync("list_controls", new Dictionary<string, object?>
        {
            ["applicationId"] = setup.Application.ApplicationId,
            ["screenId"] = setup.Screen.ScreenId
        });
        var controlSummary = GetStructuredJson(controls).GetProperty("items")[0];
        Assert.That(controlSummary.GetProperty("screenId").GetString(), Is.EqualTo(setup.Screen.ScreenId));
        Assert.That(controlSummary.GetProperty("screenName").GetString(), Is.EqualTo("Home"));

        var exactControl = await client.CallToolAsync("get_control", new Dictionary<string, object?>
        {
            ["applicationId"] = setup.Application.ApplicationId,
            ["controlId"] = "saved-control",
            ["version"] = "1.9"
        });
        var exactControlJson = GetStructuredJson(exactControl);
        Assert.That(exactControlJson.GetProperty("control").GetProperty("version").GetString(), Is.EqualTo("1.9"));
        Assert.That(exactControlJson.GetProperty("identity").GetProperty("Identifier").GetString(), Is.EqualTo("#v19"));

        setup.Application.ApplicationName = "After";
        var renamed = await client.CallToolAsync("get_application", new Dictionary<string, object?>
        {
            ["applicationId"] = setup.Application.ApplicationId
        });
        Assert.That(GetStructuredJson(renamed).GetProperty("application").GetProperty("name").GetString(), Is.EqualTo("After"));

        var unknownApplication = await client.CallToolAsync("get_application", new Dictionary<string, object?>
        {
            ["applicationId"] = "missing-application"
        });
        Assert.That(unknownApplication.IsError, Is.True);
        var queryError = GetToolError(unknownApplication);
        Assert.That(queryError.GetProperty("code").GetString(), Is.EqualTo(RepositoryQueryErrorCode.UnknownApplication.ToString()));
        Assert.That(queryError.GetProperty("targetId").GetString(), Is.EqualTo("missing-application"));

        var malformedVersion = await client.CallToolAsync("get_control", new Dictionary<string, object?>
        {
            ["applicationId"] = setup.Application.ApplicationId,
            ["controlId"] = "saved-control",
            ["version"] = "one.point.nine"
        });
        Assert.That(malformedVersion.IsError, Is.True);
        Assert.That(GetToolError(malformedVersion).GetProperty("code").GetString(), Is.EqualTo("InvalidVersion"));

        await client.DisposeAsync();
        await endpoint.StopAsync();
        await endpoint.DisposeAsync();
        Assert.That(await CanConnectAsync(port), Is.False, "Stopping Designer must release the loopback port.");
    }

    [Test]
    public async Task DisabledModeDoesNotStartAndEnabledModeRequiresToken()
    {
        var setup = CreateServices();
        var disabledEndpoint = await DesignerMcpEndpoint.StartIfEnabledAsync(
            new DesignerMcpEndpointOptions(false, GetAvailablePort(), null), setup.Registry, setup.SchemaService, setup.QueryService);
        Assert.That(disabledEndpoint, Is.Null);

        var noToken = await Assert.ThrowsAsync<InvalidOperationException>(async () =>
            await DesignerMcpEndpoint.StartIfEnabledAsync(new DesignerMcpEndpointOptions(true, GetAvailablePort(), null),
                setup.Registry, setup.SchemaService, setup.QueryService));
        Assert.That(noToken!.Message, Does.Contain(DesignerMcpEndpointOptions.BearerTokenEnvironmentVariable));
    }

    [Test]
    public async Task ReportsOccupiedPortAndLeavesTheExistingListenerRunning()
    {
        var setup = CreateServices();
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;

        var error = await Assert.ThrowsAsync<System.IO.IOException>(async () =>
            await DesignerMcpEndpoint.StartIfEnabledAsync(
                new DesignerMcpEndpointOptions(true, port, BearerToken),
                setup.Registry, setup.SchemaService, setup.QueryService));

        Assert.That(DesignerMcpEndpoint.IsAddressInUse(error!), Is.True);
        Assert.That(await CanConnectAsync(port), Is.True);
    }

    private static JsonElement GetStructuredJson(CallToolResult result)
    {
        Assert.That(result.StructuredContent.HasValue, Is.True, "Successful tools should return ordinary structured JSON.");
        var text = result.Content.OfType<TextContentBlock>().Single().Text;
        using var document = JsonDocument.Parse(text);
        Assert.That(document.RootElement.GetRawText(), Is.EqualTo(result.StructuredContent!.Value.GetRawText()),
            "Text and structured content should contain the same result.");
        return result.StructuredContent!.Value;
    }

    private static JsonElement GetToolError(CallToolResult result)
    {
        var errorText = result.Content.OfType<TextContentBlock>().Single().Text;
        return JsonDocument.Parse(errorText).RootElement.Clone();
    }

    private static async Task<bool> CanConnectAsync(int port)
    {
        using var client = new TcpClient();
        try
        {
            await client.ConnectAsync(IPAddress.Loopback, port);
            return true;
        }
        catch (SocketException)
        {
            return false;
        }
    }

    private static int GetAvailablePort()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        return ((IPEndPoint)listener.LocalEndpoint).Port;
    }

    private static TestServices CreateServices()
    {
        var application = new WebApplication { ApplicationName = "Before" };
        var description = new ApplicationDescription(application)
        {
            ApplicationType = application.GetType().Name,
            SupportedPlatforms = new[] { "WINDOWS", "LINUX", "OSX" }
        };
        var screen = new ApplicationScreen("Home");
        screen.AvailableControls.Add("saved-control");
        description.Screens.Add(screen);

        var firstControl = new ControlDescription(new WebControlIdentity
        {
            ApplicationId = application.ApplicationId,
            Identifier = "#v19"
        })
        {
            ApplicationId = application.ApplicationId,
            ControlId = "saved-control",
            ControlName = "Submit",
            GroupName = "Default",
            Version = new Version(1, 9)
        };
        var latestControl = new ControlDescription(new WebControlIdentity
        {
            ApplicationId = application.ApplicationId,
            Identifier = "#v110"
        })
        {
            ApplicationId = application.ApplicationId,
            ControlId = "saved-control",
            ControlName = "Submit",
            GroupName = "Default",
            Version = new Version(1, 10)
        };

        var dataManager = Substitute.For<IApplicationDataManager>();
        dataManager.GetAllApplications().Returns(_ => new[] { description });
        dataManager.GetAllVersionsOfControl(application.ApplicationId, "saved-control")
            .Returns(_ => new[] { firstControl, latestControl });

        var typeProvider = Substitute.For<ITypeProvider>();
        typeProvider.GetKnownTypes().Returns(new List<Type>
        {
            typeof(WebApplication),
            typeof(Pixel.Automation.Web.Selenium.Components.WebApplication)
        });
        var registry = new ApplicationTypeRegistry(typeProvider);
        var schemaService = new ApplicationSchemaService(registry);
        var queryService = new ApplicationRepositoryQueryService(dataManager, registry, schemaService);
        return new TestServices(registry, schemaService, queryService, description, screen);
    }

    private sealed record TestServices(ApplicationTypeRegistry Registry, ApplicationSchemaService SchemaService,
        ApplicationRepositoryQueryService QueryService, ApplicationDescription Application, ApplicationScreen Screen);
}
