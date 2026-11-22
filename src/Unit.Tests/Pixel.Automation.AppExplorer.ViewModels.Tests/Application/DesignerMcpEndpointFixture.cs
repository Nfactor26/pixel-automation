#nullable enable
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using NSubstitute;
using NUnit.Framework;
using Pixel.Automation.Applications;
using Pixel.Automation.AppExplorer.ViewModels.Application;
using Pixel.Automation.Core.Controls;
using Pixel.Automation.Core.Interfaces;
using Pixel.Automation.Core.Models;
using Pixel.Automation.Designer.ViewModels.Mcp;
using Pixel.Automation.Mcp;
using Pixel.Automation.Web.Playwright.Components;
using Pixel.Automation.UIA.Components;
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
        await using var endpoint = await StartEndpoint(new McpEndpointOptions(port, BearerToken), setup);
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
            "list_application_types", "list_applications", "get_application", "list_controls", "get_control", "create_application", "update_application"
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

        var playwrightKey = ApplicationTypeRegistry.GetTypeKey(typeof(WebApplication));
        var playwrightCreated = await client.CallToolAsync("create_application", new Dictionary<string, object?>
        {
            ["typeKey"] = playwrightKey,
            ["applicationName"] = "Created Playwright",
            ["settings"] = new Dictionary<string, object?>
            {
                ["TargetUri"] = "https://example.com/store",
                ["PreferredBrowser"] = "Chrome"
            }
        });
        Assert.That(playwrightCreated.IsError, Is.Not.True);
        var playwrightResult = GetStructuredJson(playwrightCreated);
        var playwrightId = playwrightResult.GetProperty("applicationId").GetString();
        Assert.That(playwrightId, Is.Not.EqualTo(setup.Application.ApplicationId));
        Assert.That(playwrightResult.GetProperty("settings").GetProperty("TargetUri").GetString(), Is.EqualTo("https://example.com/store"));
        var playwrightRead = await client.CallToolAsync("get_application", new Dictionary<string, object?> { ["applicationId"] = playwrightId });
        var playwrightDetail = GetStructuredJson(playwrightRead);
        Assert.That(playwrightDetail.GetProperty("application").GetProperty("supportedPlatforms").GetArrayLength(), Is.EqualTo(3));
        Assert.That(playwrightDetail.GetProperty("screens").GetArrayLength(), Is.EqualTo(1));
        Assert.That(playwrightDetail.GetProperty("screens")[0].GetProperty("name").GetString(), Is.EqualTo("Home"));
        Assert.That(playwrightDetail.GetProperty("screens")[0].GetProperty("screenId").GetString(), Is.EqualTo(playwrightResult.GetProperty("homeScreenId").GetString()));

        var windowsKey = ApplicationTypeRegistry.GetTypeKey(typeof(WinApplication));
        var windowsCreated = await client.CallToolAsync("create_application", new Dictionary<string, object?>
        {
            ["typeKey"] = windowsKey,
            ["applicationName"] = "Created Windows",
            ["settings"] = new Dictionary<string, object?>
            {
                ["ExecutablePath"] = "C:\\Program Files\\Demo\\demo.exe",
                ["WorkingDirectory"] = "C:\\Program Files\\Demo",
                ["WindowStyle"] = "Normal",
                ["UseShellExecute"] = false,
                ["LaunchArguments"] = "--safe"
            }
        });
        Assert.That(windowsCreated.IsError, Is.Not.True);
        var windowsResult = GetStructuredJson(windowsCreated);
        Assert.That(windowsResult.GetProperty("applicationId").GetString(), Is.Not.EqualTo(playwrightId));
        var windowsRead = await client.CallToolAsync("get_application", new Dictionary<string, object?>
        {
            ["applicationId"] = windowsResult.GetProperty("applicationId").GetString()
        });
        var windowsDetail = GetStructuredJson(windowsRead);
        Assert.That(windowsDetail.GetProperty("application").GetProperty("supportedPlatforms").EnumerateArray().Select(value => value.GetString()),
            Is.EquivalentTo(new[] { "WINDOWS" }));
        Assert.That(windowsDetail.GetProperty("settings").GetProperty("ExecutablePath").GetString(), Is.EqualTo("C:\\Program Files\\Demo\\demo.exe"));
        Assert.That(windowsDetail.GetProperty("screens").GetArrayLength(), Is.EqualTo(1));
        await setup.ExplorerUpdater.Received(2).AddCreatedApplicationAsync(Arg.Any<ApplicationDescription>(), selectApplication: false);

        var savedCountBeforeRefreshFailure = setup.SavedApplications.Count;
        setup.ExplorerUpdater.AddCreatedApplicationAsync(
            Arg.Is<ApplicationDescription>(application => application.ApplicationName == "Saved despite refresh failure"),
            selectApplication: false).Returns(Task.FromException(new InvalidOperationException("Synthetic explorer refresh failure.")));
        var refreshFailure = await client.CallToolAsync("create_application", new Dictionary<string, object?>
        {
            ["typeKey"] = playwrightKey,
            ["applicationName"] = "Saved despite refresh failure",
            ["settings"] = new Dictionary<string, object?> { ["TargetUri"] = "https://example.com/refresh-failure" }
        });
        Assert.That(refreshFailure.IsError, Is.Not.True);
        var refreshFailureResult = GetStructuredJson(refreshFailure);
        Assert.That(refreshFailureResult.GetProperty("explorerUpdated").GetBoolean(), Is.False);
        Assert.That(refreshFailureResult.GetProperty("warning").GetString(), Does.Contain("do not repeat creation"));
        var savedAfterRefreshFailureId = refreshFailureResult.GetProperty("applicationId").GetString();
        Assert.That(savedAfterRefreshFailureId, Is.Not.Empty);
        Assert.That(refreshFailureResult.GetProperty("homeScreenId").GetString(), Is.Not.Empty);
        Assert.That(setup.SavedApplications.Count, Is.EqualTo(savedCountBeforeRefreshFailure + 1));
        await setup.DataManager.Received(1).AddApplicationAsync(Arg.Is<ApplicationDescription>(application =>
            application.ApplicationId == savedAfterRefreshFailureId));
        var readableSavedApplication = await client.CallToolAsync("get_application", new Dictionary<string, object?>
        {
            ["applicationId"] = savedAfterRefreshFailureId
        });
        Assert.That(readableSavedApplication.IsError, Is.Not.True);
        Assert.That(GetStructuredJson(readableSavedApplication).GetProperty("application").GetProperty("name").GetString(),
            Is.EqualTo("Saved despite refresh failure"));

        var updateRefreshFailureApplication = new WebApplication
        {
            ApplicationId = setup.Application.ApplicationId,
            ApplicationName = "Saved update despite refresh failure",
            TargetUri = new Uri("https://example.com/updated")
        };
        var updatedDescription = new ApplicationDescription(updateRefreshFailureApplication)
        {
            ApplicationType = setup.Application.ApplicationType,
            SupportedPlatforms = setup.Application.SupportedPlatforms
        };
        foreach (var existingScreen in setup.Application.Screens)
        {
            var screenCopy = new Pixel.Automation.Core.Models.ApplicationScreen
            {
                ScreenId = existingScreen.ScreenId,
                ScreenName = existingScreen.ScreenName
            };
            screenCopy.AvailableControls.AddRange(existingScreen.AvailableControls);
            updatedDescription.Screens.Add(screenCopy);
        }
        setup.UpdateService.UpdateAsync(setup.Application.ApplicationId, Arg.Any<string>(), Arg.Any<string>(), Arg.Any<JsonElement?>())
            .Returns(_ =>
            {
                setup.SavedApplications[0] = updatedDescription;
                return Task.FromResult(new ApplicationUpdateResult(updatedDescription.ApplicationId,
                    updatedDescription.ApplicationName, "saved-revision-42",
                    setup.SchemaService.GetApplicationSettingsValues(playwrightKey, updateRefreshFailureApplication), updatedDescription));
            });
        setup.ExplorerUpdater.RefreshUpdatedApplicationAsync(
            Arg.Is<ApplicationDescription>(application => application.ApplicationId == setup.Application.ApplicationId),
            Arg.Any<string>())
            .Returns(Task.FromException(new InvalidOperationException("Synthetic update refresh failure.")));
        var updateRefreshFailure = await client.CallToolAsync("update_application", new Dictionary<string, object?>
        {
            ["applicationId"] = setup.Application.ApplicationId,
            ["expectedRevision"] = "read-revision",
            ["applicationName"] = "Saved update despite refresh failure"
        });
        Assert.That(updateRefreshFailure.IsError, Is.Not.True);
        var updateRefreshResult = GetStructuredJson(updateRefreshFailure);
        Assert.That(updateRefreshResult.GetProperty("applicationId").GetString(), Is.EqualTo(setup.Application.ApplicationId));
        Assert.That(updateRefreshResult.GetProperty("settingsRevision").GetString(), Is.EqualTo("saved-revision-42"));
        Assert.That(updateRefreshResult.GetProperty("explorerUpdated").GetBoolean(), Is.False);
        Assert.That(updateRefreshResult.GetProperty("warning").GetString(), Does.Contain("saved-revision-42"));

        var updateCallbackCallsBeforeRejection = setup.ExplorerUpdater.ReceivedCalls()
            .Count(call => call.GetMethodInfo().Name == nameof(IApplicationExplorerUpdater.RefreshUpdatedApplicationAsync));
        setup.UpdateService.UpdateAsync(setup.Application.ApplicationId, Arg.Any<string>(), Arg.Any<string>(), Arg.Any<JsonElement?>())
            .Returns(_ => Task.FromException<ApplicationUpdateResult>(new ApplicationUpdateException(
                "ApplicationRevisionConflict", setup.Application.ApplicationId, "The revision is stale.")));
        var rejectedUpdate = await client.CallToolAsync("update_application", new Dictionary<string, object?>
        {
            ["applicationId"] = setup.Application.ApplicationId,
            ["expectedRevision"] = "stale-revision",
            ["applicationName"] = "Must not publish"
        });
        Assert.That(rejectedUpdate.IsError, Is.True);
        var updateCallbackCallsAfterRejection = setup.ExplorerUpdater.ReceivedCalls()
            .Count(call => call.GetMethodInfo().Name == nameof(IApplicationExplorerUpdater.RefreshUpdatedApplicationAsync));
        Assert.That(updateCallbackCallsAfterRejection, Is.EqualTo(updateCallbackCallsBeforeRejection));

        var beforeInvalidCreates = GetStructuredJson(await client.CallToolAsync("list_applications"))
            .GetProperty("totalCount").GetInt32();
        var unknownType = await client.CallToolAsync("create_application", new Dictionary<string, object?>
        {
            ["typeKey"] = "missing:Application",
            ["applicationName"] = "Must Not Exist"
        });
        Assert.That(unknownType.IsError, Is.True);
        Assert.That(GetToolError(unknownType).GetProperty("code").GetString(), Is.EqualTo("UnknownApplicationType"));
        var invalidSettings = await client.CallToolAsync("create_application", new Dictionary<string, object?>
        {
            ["typeKey"] = playwrightKey,
            ["applicationName"] = "Must Also Not Exist",
            ["settings"] = new Dictionary<string, object?> { ["TargetUri"] = 42 }
        });
        Assert.That(invalidSettings.IsError, Is.True);
        Assert.That(GetToolError(invalidSettings).GetProperty("code").GetString(), Is.EqualTo("InvalidApplicationSettings"));
        var afterInvalidCreates = GetStructuredJson(await client.CallToolAsync("list_applications"))
            .GetProperty("totalCount").GetInt32();
        Assert.That(afterInvalidCreates, Is.EqualTo(beforeInvalidCreates));

        setup.DataManager.AddApplicationAsync(Arg.Any<ApplicationDescription>()).Returns(call =>
        {
            setup.SavedApplications.Add(call.Arg<ApplicationDescription>());
            return Task.FromException(new System.IO.IOException("Simulated local persistence failure."));
        });
        var partialCreate = await client.CallToolAsync("create_application", new Dictionary<string, object?>
        {
            ["typeKey"] = playwrightKey,
            ["applicationName"] = "Partial persistence",
            ["settings"] = new Dictionary<string, object?> { ["TargetUri"] = "https://example.com/partial" }
        });
        Assert.That(partialCreate.IsError, Is.True);
        var persistenceError = GetToolError(partialCreate);
        Assert.That(persistenceError.GetProperty("code").GetString(), Is.EqualTo("ApplicationPersistenceFailed"));
        Assert.That(persistenceError.GetProperty("targetId").GetString(), Is.Not.Empty);
        await setup.ExplorerUpdater.Received(3).AddCreatedApplicationAsync(Arg.Any<ApplicationDescription>(), selectApplication: false);

        await client.DisposeAsync();
        await endpoint.StopAsync();
        await endpoint.DisposeAsync();
        Assert.That(await CanConnectAsync(port), Is.False, "Stopping Designer must release the loopback port.");
    }

    [Test]
    public async Task CreatesApplicationsWhenNoPostCreateCallbackIsConfigured()
    {
        var setup = CreateServices();
        var port = GetAvailablePort();
        await using var endpoint = await StartEndpoint(new McpEndpointOptions(port, BearerToken), setup,
            includePostCreateCallback: false);
        var transport = new HttpClientTransport(new HttpClientTransportOptions
        {
            Endpoint = endpoint!.EndpointUri,
            TransportMode = HttpTransportMode.StreamableHttp,
            AdditionalHeaders = new Dictionary<string, string> { ["Authorization"] = $"Bearer {BearerToken}" }
        });
        var client = await McpClient.CreateAsync(transport);

        var created = await client.CallToolAsync("create_application", new Dictionary<string, object?>
        {
            ["typeKey"] = ApplicationTypeRegistry.GetTypeKey(typeof(WebApplication)),
            ["applicationName"] = "Headless creation",
            ["settings"] = new Dictionary<string, object?> { ["TargetUri"] = "https://example.com/headless" }
        });

        Assert.That(created.IsError, Is.Not.True);
        var result = GetStructuredJson(created);
        Assert.That(result.GetProperty("applicationId").GetString(), Is.Not.Empty);
        Assert.That(result.GetProperty("explorerUpdated").ValueKind, Is.EqualTo(JsonValueKind.Null));
        Assert.That(result.GetProperty("warning").ValueKind, Is.EqualTo(JsonValueKind.Null));
        Assert.That(setup.SavedApplications.Single(application => application.ApplicationId == result.GetProperty("applicationId").GetString()), Is.Not.Null);
        await setup.ExplorerUpdater.DidNotReceive().AddCreatedApplicationAsync(Arg.Any<ApplicationDescription>(), selectApplication: false);

        await client.DisposeAsync();
    }

    [Test]
    public async Task DisabledModeDoesNotStartAndEnabledModeRequiresToken()
    {
        var disabledOptions = new DesignerMcpEndpointOptions(false, GetAvailablePort(), null);
        Assert.That(disabledOptions.Enabled, Is.False);

        var noToken = await Assert.ThrowsAsync<InvalidOperationException>(async () =>
            await McpEndpoint.StartAsync(new McpEndpointOptions(GetAvailablePort(), null)));
        Assert.That(noToken!.Message, Does.Contain("bearer token"));
    }

    [Test]
    public async Task ReportsOccupiedPortAndLeavesTheExistingListenerRunning()
    {
        var setup = CreateServices();
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;

        var error = await Assert.ThrowsAsync<System.IO.IOException>(async () =>
            await StartEndpoint(new McpEndpointOptions(port, BearerToken), CreateServices()));

        Assert.That(McpEndpoint.IsAddressInUse(error!), Is.True);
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

        var applications = new List<ApplicationDescription> { description };
        var dataManager = Substitute.For<IApplicationDataManager>();
        dataManager.GetAllApplications().Returns(_ => applications.ToArray());
        dataManager.AddApplicationAsync(Arg.Any<ApplicationDescription>()).Returns(call =>
        {
            applications.Add(call.Arg<ApplicationDescription>());
            return Task.CompletedTask;
        });
        dataManager.GetApplicationForReconciliationAsync(Arg.Any<string>()).Returns(call =>
            Task.FromResult(applications.SingleOrDefault(item => item.ApplicationId == call.Arg<string>())));
        dataManager.GetAllVersionsOfControl(application.ApplicationId, "saved-control")
            .Returns(_ => new[] { firstControl, latestControl });

        var typeProvider = Substitute.For<ITypeProvider>();
        typeProvider.GetKnownTypes().Returns(new List<Type>
        {
            typeof(WebApplication),
            typeof(Pixel.Automation.Web.Selenium.Components.WebApplication),
            typeof(WinApplication)
        });
        var registry = new ApplicationTypeRegistry(typeProvider);
        var schemaService = new ApplicationSchemaService(registry);
        var queryService = new ApplicationRepositoryQueryService(dataManager, registry, schemaService);
        var creationService = new ApplicationCreationService(registry, schemaService, dataManager);
        var updateService = Substitute.For<IApplicationUpdateService>();
        var explorerUpdater = Substitute.For<IApplicationExplorerUpdater>();
        Func<ApplicationDescription, Task> postCreateCallback = application =>
            explorerUpdater.AddCreatedApplicationAsync(application, selectApplication: false);
        Func<ApplicationDescription, string, Task> postUpdateCallback = (application, revision) =>
            explorerUpdater.RefreshUpdatedApplicationAsync(application, revision);
        return new TestServices(registry, schemaService, queryService, creationService, updateService, explorerUpdater, postCreateCallback, postUpdateCallback,
            dataManager, applications, description, screen);
    }

    private static Task<McpEndpoint> StartEndpoint(McpEndpointOptions options, TestServices setup,
        bool includePostCreateCallback = true) =>
        McpEndpoint.StartAsync(options,
            configureServices: services => services.AddApplicationMcpServices(setup.Registry,
                setup.SchemaService, setup.QueryService, setup.CreationService, setup.UpdateService),
            configureAdditionalTools: serverBuilder => serverBuilder.AddApplicationMcpTools(
                includePostCreateCallback ? setup.PostCreateCallback : null,
                includePostCreateCallback ? setup.PostUpdateCallback : null));

    private sealed record TestServices(ApplicationTypeRegistry Registry, ApplicationSchemaService SchemaService,
        ApplicationRepositoryQueryService QueryService, ApplicationCreationService CreationService, IApplicationUpdateService UpdateService,
        IApplicationExplorerUpdater ExplorerUpdater,
        Func<ApplicationDescription, Task> PostCreateCallback,
        Func<ApplicationDescription, string, Task> PostUpdateCallback,
        IApplicationDataManager DataManager, List<ApplicationDescription> SavedApplications,
        ApplicationDescription Application, ApplicationScreen Screen);
}
