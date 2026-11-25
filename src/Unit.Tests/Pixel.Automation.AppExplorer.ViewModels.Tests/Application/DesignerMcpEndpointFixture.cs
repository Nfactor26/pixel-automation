#nullable enable
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using NSubstitute;
using NUnit.Framework;
using OpenQA.Selenium;
using Pixel.Automation.Applications;
using Pixel.Automation.AppExplorer.ViewModels.Application;
using Pixel.Automation.Core.Controls;
using Pixel.Automation.Core.Interfaces;
using Pixel.Automation.Core.Models;
using Pixel.Automation.Designer.ViewModels.Mcp;
using Pixel.Automation.Mcp;
using Pixel.Automation.Web.Playwright.Components;
using Pixel.Automation.UIA.Components;
using Pixel.Automation.Java.Access.Bridge.Components;
using Pixel.Automation.Appium.Components.Android;
using Pixel.Automation.Appium.Components;
using Pixel.Persistence.Services.Client;
using System;
using System.Collections.Generic;
using System.IO;
using System.Globalization;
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
    public async Task ConfirmedScreenSaveWithStaleLocalSnapshotReturnsIdsAndRefreshWarning()
    {
        var setup = CreateServices();
        const string localRepairWarning = "Repository confirmed the screen, but local repair failed.";
        setup.DataManager.AddApplicationScreen(Arg.Any<ApplicationDescription>(),
            Arg.Is<ApplicationScreen>(screen => screen.ScreenName == "StaleLocal"))
            .Returns(_ => Task.FromException(new IOException("Synthetic local save failure.")));
        setup.DataManager.ReconcileApplicationScreenAddAsync(setup.Application.ApplicationId, Arg.Any<string>())
            .Returns(_ => Task.FromResult(new ApplicationScreenSaveReconciliation(
                ApplicationScreenSaveOutcome.ConfirmedSaved, false, localRepairWarning)));
        setup.ExplorerUpdater.RefreshAddedScreenAsync(setup.Application.ApplicationId, Arg.Any<string>())
            .Returns(_ => Task.FromException(new InvalidOperationException("Screen is missing from committed local snapshot.")));

        var port = GetAvailablePort();
        await using var endpoint = await StartEndpoint(new McpEndpointOptions(port, BearerToken), setup);
        var transport = new HttpClientTransport(new HttpClientTransportOptions
        {
            Endpoint = endpoint!.EndpointUri,
            TransportMode = HttpTransportMode.StreamableHttp,
            AdditionalHeaders = new Dictionary<string, string> { ["Authorization"] = $"Bearer {BearerToken}" }
        });
        var client = await McpClient.CreateAsync(transport);

        var result = await client.CallToolAsync("add_screen", new Dictionary<string, object?>
        {
            ["applicationId"] = setup.Application.ApplicationId,
            ["screenName"] = "StaleLocal"
        });

        Assert.That(result.IsError, Is.Not.True, "A repository-confirmed save remains successful when local refresh fails.");
        var savedResult = GetStructuredJson(result);
        var screenId = savedResult.GetProperty("screenId").GetString();
        Assert.That(savedResult.GetProperty("applicationId").GetString(), Is.EqualTo(setup.Application.ApplicationId));
        Assert.That(screenId, Is.Not.Empty);
        Assert.That(savedResult.GetProperty("persistenceOutcome").GetString(), Is.EqualTo("ConfirmedSaved"));
        Assert.That(savedResult.GetProperty("explorerUpdated").GetBoolean(), Is.False);
        var warning = savedResult.GetProperty("warning").GetString();
        Assert.That(warning, Does.Contain(localRepairWarning));
        Assert.That(warning, Does.Contain("could not refresh the committed snapshot"));
        Assert.That(setup.Application.Screens.Any(screen => screen.ScreenId == screenId), Is.False,
            "The readable local snapshot intentionally remains stale for this regression.");
        await setup.ExplorerUpdater.Received(1).RefreshAddedScreenAsync(setup.Application.ApplicationId, screenId!);
        await setup.DataManager.Received(1).AddApplicationScreen(setup.Application,
            Arg.Is<ApplicationScreen>(screen => screen.ScreenId == screenId));
        await setup.DataManager.Received(1).ReconcileApplicationScreenAddAsync(setup.Application.ApplicationId, screenId!);
    }

    [Test]
    public async Task ConfirmedControlSaveKeepsAssignedIdsWhenExplorerRefreshFails()
    {
        var setup = CreateServices();
        setup.ExplorerUpdater.RefreshAddedControlAsync(setup.Application.ApplicationId, setup.Screen.ScreenId,
            Arg.Any<string>(), Arg.Any<Version>()).Returns(Task.FromResult(false));
        var port = GetAvailablePort();
        await using var endpoint = await StartEndpoint(new McpEndpointOptions(port, BearerToken), setup);
        var transport = new HttpClientTransport(new HttpClientTransportOptions
        {
            Endpoint = endpoint!.EndpointUri,
            TransportMode = HttpTransportMode.StreamableHttp,
            AdditionalHeaders = new Dictionary<string, string> { ["Authorization"] = $"Bearer {BearerToken}" }
        });
        var client = await McpClient.CreateAsync(transport);

        var result = await client.CallToolAsync("add_control", new Dictionary<string, object?>
        {
            ["applicationId"] = setup.Application.ApplicationId,
            ["screenId"] = setup.Screen.ScreenId,
            ["controlName"] = "Unrefreshed submit",
            ["identity"] = new Dictionary<string, object?> { ["Identifier"] = "#unrefreshed" }
        });

        Assert.That(result.IsError, Is.Not.True);
        var saved = GetStructuredJson(result);
        Assert.That(saved.GetProperty("applicationId").GetString(), Is.EqualTo(setup.Application.ApplicationId));
        Assert.That(saved.GetProperty("screenId").GetString(), Is.EqualTo(setup.Screen.ScreenId));
        Assert.That(saved.GetProperty("controlId").GetString(), Is.Not.Empty);
        Assert.That(saved.GetProperty("version").GetString(), Is.EqualTo("1.0"));
        Assert.That(saved.GetProperty("persistenceOutcome").GetString(), Is.EqualTo("ConfirmedSaved"));
        Assert.That(saved.GetProperty("explorerUpdated").GetBoolean(), Is.False);
        Assert.That(saved.GetProperty("warning").GetString(), Does.Contain("could not verify"));

        var readback = await client.CallToolAsync("get_control", new Dictionary<string, object?>
        {
            ["applicationId"] = setup.Application.ApplicationId,
            ["controlId"] = saved.GetProperty("controlId").GetString(),
            ["version"] = "1.0"
        });
        Assert.That(readback.IsError, Is.Not.True);
        Assert.That(GetStructuredJson(readback).GetProperty("identity").GetProperty("Identifier").GetString(),
            Is.EqualTo("#unrefreshed"));

        await client.DisposeAsync();
    }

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
            "list_application_types", "list_applications", "get_application", "list_controls", "get_control", "create_application", "update_application", "add_screen", "add_control"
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

        var addedScreen = await client.CallToolAsync("add_screen", new Dictionary<string, object?>
        {
            ["applicationId"] = setup.Application.ApplicationId,
            ["screenName"] = "Checkout"
        });
        Assert.That(addedScreen.IsError, Is.Not.True);
        var addedScreenResult = GetStructuredJson(addedScreen);
        Assert.That(addedScreenResult.GetProperty("screenId").GetString(), Is.Not.Empty);
        Assert.That(addedScreenResult.GetProperty("explorerUpdated").GetBoolean(), Is.True);
        var readWithNewScreen = await client.CallToolAsync("get_application", new Dictionary<string, object?>
        {
            ["applicationId"] = setup.Application.ApplicationId
        });
        Assert.That(GetStructuredJson(readWithNewScreen).GetProperty("screens").EnumerateArray()
            .Select(screen => screen.GetProperty("name").GetString()), Does.Contain("Checkout"));
        await setup.ExplorerUpdater.Received(1).RefreshAddedScreenAsync(setup.Application.ApplicationId,
            addedScreenResult.GetProperty("screenId").GetString()!);

        var invalidScreen = await client.CallToolAsync("add_screen", new Dictionary<string, object?>
        {
            ["applicationId"] = setup.Application.ApplicationId,
            ["screenName"] = "2bad"
        });
        Assert.That(invalidScreen.IsError, Is.True);
        Assert.That(GetToolError(invalidScreen).GetProperty("code").GetString(), Is.EqualTo("InvalidScreenName"));
        var duplicateScreen = await client.CallToolAsync("add_screen", new Dictionary<string, object?>
        {
            ["applicationId"] = setup.Application.ApplicationId,
            ["screenName"] = "checkout"
        });
        Assert.That(duplicateScreen.IsError, Is.True);
        Assert.That(GetToolError(duplicateScreen).GetProperty("code").GetString(), Is.EqualTo("DuplicateScreenName"));

        setup.ExplorerUpdater.RefreshAddedScreenAsync(setup.Application.ApplicationId, Arg.Any<string>())
            .Returns(Task.FromException(new InvalidOperationException("Synthetic screen refresh failure.")));
        var screenRefreshFailure = await client.CallToolAsync("add_screen", new Dictionary<string, object?>
        {
            ["applicationId"] = setup.Application.ApplicationId,
            ["screenName"] = "Billing"
        });
        Assert.That(screenRefreshFailure.IsError, Is.Not.True);
        var screenRefreshFailureResult = GetStructuredJson(screenRefreshFailure);
        Assert.That(screenRefreshFailureResult.GetProperty("screenId").GetString(), Is.Not.Empty);
        Assert.That(screenRefreshFailureResult.GetProperty("explorerUpdated").GetBoolean(), Is.False);
        Assert.That(screenRefreshFailureResult.GetProperty("warning").GetString(), Does.Contain("Read application"));
        var billingRead = await client.CallToolAsync("get_application", new Dictionary<string, object?>
        {
            ["applicationId"] = setup.Application.ApplicationId
        });
        Assert.That(GetStructuredJson(billingRead).GetProperty("screens").EnumerateArray()
            .Select(screen => screen.GetProperty("name").GetString()), Does.Contain("Billing"));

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

        var controlWriteCount = setup.Controls.Count;
        var invalidPlaywrightIdentities = new object?[]
        {
            new Dictionary<string, object?>(),
            new Dictionary<string, object?> { ["Identifier"] = null },
            new Dictionary<string, object?> { ["Identifier"] = string.Empty },
            new Dictionary<string, object?> { ["Identifier"] = "   " },
            new Dictionary<string, object?>
            {
                ["Identifier"] = "#parent",
                ["Next"] = new Dictionary<string, object?> { ["Identifier"] = "\t " }
            }
        };
        foreach (var invalidPlaywrightIdentity in invalidPlaywrightIdentities)
        {
            var invalidPlaywrightControl = await client.CallToolAsync("add_control", new Dictionary<string, object?>
            {
                ["applicationId"] = setup.Application.ApplicationId,
                ["screenId"] = setup.Screen.ScreenId,
                ["controlName"] = "Invalid Playwright locator",
                ["identity"] = invalidPlaywrightIdentity
            });
            Assert.That(invalidPlaywrightControl.IsError, Is.True);
            Assert.That(GetToolError(invalidPlaywrightControl).GetProperty("code").GetString(),
                Is.EqualTo("InvalidControlIdentity"));
            Assert.That(setup.Controls.Count, Is.EqualTo(controlWriteCount));
        }

        var playwrightControl = await client.CallToolAsync("add_control", new Dictionary<string, object?>
        {
            ["applicationId"] = setup.Application.ApplicationId,
            ["screenId"] = setup.Screen.ScreenId,
            ["controlName"] = "Playwright Submit",
            ["identity"] = new Dictionary<string, object?> { ["Identifier"] = "#submit" }
        });
        Assert.That(playwrightControl.IsError, Is.Not.True);
        var playwrightResult = GetStructuredJson(playwrightControl);
        Assert.That(playwrightResult.GetProperty("version").GetString(), Is.EqualTo("1.0"));
        Assert.That(playwrightResult.GetProperty("explorerUpdated").GetBoolean(), Is.True);
        Assert.That(setup.Screen.AvailableControls, Does.Contain(playwrightResult.GetProperty("controlId").GetString()));
        var playwrightReadback = GetStructuredJson(await client.CallToolAsync("get_control", new Dictionary<string, object?>
        {
            ["applicationId"] = setup.Application.ApplicationId,
            ["controlId"] = playwrightResult.GetProperty("controlId").GetString(),
            ["version"] = "1.0"
        }));
        Assert.That(playwrightReadback.GetProperty("control").GetProperty("screenId").GetString(), Is.EqualTo(setup.Screen.ScreenId));
        Assert.That(playwrightReadback.GetProperty("identity").GetProperty("Identifier").GetString(), Is.EqualTo("#submit"));

        var windowsControlApplication = GetStructuredJson(await client.CallToolAsync("create_application", new Dictionary<string, object?>
        {
            ["typeKey"] = ApplicationTypeRegistry.GetTypeKey(typeof(WinApplication)),
            ["applicationName"] = "Windows control target",
            ["settings"] = new Dictionary<string, object?>
            {
                ["ExecutablePath"] = "C:\\Apps\\sample.exe",
                ["WorkingDirectory"] = "C:\\Apps"
            }
        }));
        var windowsControl = await client.CallToolAsync("add_control", new Dictionary<string, object?>
        {
            ["applicationId"] = windowsControlApplication.GetProperty("applicationId").GetString(),
            ["screenId"] = windowsControlApplication.GetProperty("homeScreenId").GetString(),
            ["controlName"] = "Windows Save",
            ["identity"] = new Dictionary<string, object?> { ["AutomationId"] = "save-button" }
        });
        Assert.That(windowsControl.IsError, Is.Not.True);
        var windowsResult = GetStructuredJson(windowsControl);
        var windowsReadback = GetStructuredJson(await client.CallToolAsync("get_control", new Dictionary<string, object?>
        {
            ["applicationId"] = windowsResult.GetProperty("applicationId").GetString(),
            ["controlId"] = windowsResult.GetProperty("controlId").GetString(),
            ["version"] = "1.0"
        }));
        Assert.That(windowsReadback.GetProperty("identity").GetProperty("AutomationId").GetString(), Is.EqualTo("save-button"));
        Assert.That(windowsReadback.GetProperty("control").GetProperty("screenId").GetString(),
            Is.EqualTo(windowsControlApplication.GetProperty("homeScreenId").GetString()));

        var windowsNameLocator = await client.CallToolAsync("add_control", new Dictionary<string, object?>
        {
            ["applicationId"] = windowsControlApplication.GetProperty("applicationId").GetString(),
            ["screenId"] = windowsControlApplication.GetProperty("homeScreenId").GetString(),
            ["controlName"] = "Windows visible name locator",
            ["identity"] = new Dictionary<string, object?> { ["NameProperty"] = "Save" }
        });
        Assert.That(windowsNameLocator.IsError, Is.Not.True);
        var windowsNameResult = GetStructuredJson(windowsNameLocator);
        var windowsNameReadback = GetStructuredJson(await client.CallToolAsync("get_control", new Dictionary<string, object?>
        {
            ["applicationId"] = windowsNameResult.GetProperty("applicationId").GetString(),
            ["controlId"] = windowsNameResult.GetProperty("controlId").GetString(),
            ["version"] = "1.0"
        }));
        Assert.That(windowsNameReadback.GetProperty("identity").GetProperty("NameProperty").GetString(), Is.EqualTo("Save"));

        var invalidIdentity = await client.CallToolAsync("add_control", new Dictionary<string, object?>
        {
            ["applicationId"] = setup.Application.ApplicationId,
            ["screenId"] = setup.Screen.ScreenId,
            ["controlName"] = "Invalid selector",
            ["identity"] = new Dictionary<string, object?> { ["Identifier"] = 42 }
        });
        Assert.That(invalidIdentity.IsError, Is.True);
        Assert.That(GetToolError(invalidIdentity).GetProperty("code").GetString(), Is.EqualTo("InvalidControlIdentity"));
        Assert.That(setup.Controls.Count, Is.EqualTo(controlWriteCount + 3));

        var invalidOwner = await client.CallToolAsync("add_control", new Dictionary<string, object?>
        {
            ["applicationId"] = setup.Application.ApplicationId,
            ["screenId"] = windowsControlApplication.GetProperty("homeScreenId").GetString(),
            ["controlName"] = "Wrong application",
            ["identity"] = new Dictionary<string, object?> { ["Identifier"] = "#wrong" }
        });
        Assert.That(invalidOwner.IsError, Is.True);
        Assert.That(GetToolError(invalidOwner).GetProperty("code").GetString(), Is.EqualTo("ScreenNotInApplication"));
        Assert.That(setup.Controls.Count, Is.EqualTo(controlWriteCount + 3));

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
        var createdPlaywrightResult = GetStructuredJson(playwrightCreated);
        var playwrightId = createdPlaywrightResult.GetProperty("applicationId").GetString();
        Assert.That(playwrightId, Is.Not.EqualTo(setup.Application.ApplicationId));
        Assert.That(createdPlaywrightResult.GetProperty("settings").GetProperty("TargetUri").GetString(), Is.EqualTo("https://example.com/store"));
        var playwrightRead = await client.CallToolAsync("get_application", new Dictionary<string, object?> { ["applicationId"] = playwrightId });
        var playwrightDetail = GetStructuredJson(playwrightRead);
        Assert.That(playwrightDetail.GetProperty("application").GetProperty("supportedPlatforms").GetArrayLength(), Is.EqualTo(3));
        Assert.That(playwrightDetail.GetProperty("screens").GetArrayLength(), Is.EqualTo(1));
        Assert.That(playwrightDetail.GetProperty("screens")[0].GetProperty("name").GetString(), Is.EqualTo("Home"));
        Assert.That(playwrightDetail.GetProperty("screens")[0].GetProperty("screenId").GetString(), Is.EqualTo(createdPlaywrightResult.GetProperty("homeScreenId").GetString()));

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
        var createdWindowsResult = GetStructuredJson(windowsCreated);
        Assert.That(createdWindowsResult.GetProperty("applicationId").GetString(), Is.Not.EqualTo(playwrightId));
        var windowsRead = await client.CallToolAsync("get_application", new Dictionary<string, object?>
        {
            ["applicationId"] = createdWindowsResult.GetProperty("applicationId").GetString()
        });
        var windowsDetail = GetStructuredJson(windowsRead);
        Assert.That(windowsDetail.GetProperty("application").GetProperty("supportedPlatforms").EnumerateArray().Select(value => value.GetString()),
            Is.EquivalentTo(new[] { "WINDOWS" }));
        Assert.That(windowsDetail.GetProperty("settings").GetProperty("ExecutablePath").GetString(), Is.EqualTo("C:\\Program Files\\Demo\\demo.exe"));
        Assert.That(windowsDetail.GetProperty("screens").GetArrayLength(), Is.EqualTo(1));
        await setup.ExplorerUpdater.Received(3).AddCreatedApplicationAsync(Arg.Any<ApplicationDescription>(), selectApplication: false);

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
        var failedApplicationId = persistenceError.GetProperty("targetId").GetString()!;
        var reconciledApplication = GetStructuredJson(await client.CallToolAsync("get_application", new Dictionary<string, object?>
        {
            ["applicationId"] = failedApplicationId
        }));
        Assert.That(reconciledApplication.GetProperty("application").GetProperty("name").GetString(),
            Is.EqualTo("Partial persistence"));
        Assert.That(reconciledApplication.GetProperty("settings").GetProperty("TargetUri").GetString(),
            Is.EqualTo("https://example.com/partial"));
        await setup.ExplorerUpdater.Received(4).AddCreatedApplicationAsync(Arg.Any<ApplicationDescription>(), selectApplication: false);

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
    public async Task SeleniumApplicationSettingsAndIdentityRoundTripThroughMcp()
    {
        var setup = CreateServices();
        setup.DataManager.UpdateApplicationAsync(Arg.Any<ApplicationDescription>()).Returns(call =>
        {
            var updated = call.Arg<ApplicationDescription>();
            var index = setup.SavedApplications.FindIndex(application => application.ApplicationId == updated.ApplicationId);
            setup.SavedApplications[index] = updated;
            return Task.CompletedTask;
        });
        var seleniumUpdateService = new ApplicationUpdateService(setup.DataManager, setup.Registry,
            setup.SchemaService, new Pixel.Automation.RunTime.Serialization.JsonSerializer(), new ApplicationWriteCoordinator());
        var seleniumSetup = setup with { UpdateService = seleniumUpdateService };
        var port = GetAvailablePort();
        await using var endpoint = await StartEndpoint(new McpEndpointOptions(port, BearerToken), seleniumSetup);
        var transport = new HttpClientTransport(new HttpClientTransportOptions
        {
            Endpoint = endpoint!.EndpointUri,
            TransportMode = HttpTransportMode.StreamableHttp,
            AdditionalHeaders = new Dictionary<string, string> { ["Authorization"] = $"Bearer {BearerToken}" }
        });
        var client = await McpClient.CreateAsync(transport);

        var types = GetStructuredJson(await client.CallToolAsync("list_application_types"));
        var typeItems = types.GetProperty("items").EnumerateArray().ToArray();
        var seleniumTypeKey = ApplicationTypeRegistry.GetTypeKey(typeof(Pixel.Automation.Web.Selenium.Components.WebApplication));
        var playwrightTypeKey = ApplicationTypeRegistry.GetTypeKey(typeof(WebApplication));
        Assert.That(seleniumTypeKey, Is.Not.EqualTo(playwrightTypeKey));
        Assert.That(typeItems.Any(type => type.GetProperty("typeKey").GetString() == seleniumTypeKey), Is.True);
        Assert.That(typeItems.Any(type => type.GetProperty("typeKey").GetString() == playwrightTypeKey), Is.True);
        var seleniumType = GetStructuredJson(await client.CallToolAsync("list_application_types",
            new Dictionary<string, object?> { ["typeKey"] = seleniumTypeKey }).ConfigureAwait(false))
            .GetProperty("selectedType");
        var seleniumSettingsProperties = seleniumType.GetProperty("settingsSchema").GetProperty("properties");
        Assert.That(seleniumSettingsProperties.TryGetProperty("GridUrl", out _), Is.True);
        Assert.That(seleniumSettingsProperties.TryGetProperty("UseGrid", out _), Is.True);
        Assert.That(seleniumSettingsProperties.GetProperty("PreferredBrowser").GetProperty("enum").EnumerateArray()
            .Any(choice => choice.GetString() == "Edge"), Is.True);
        var seleniumIdentitySchema = seleniumType.GetProperty("controlIdentitySchemas")[0].GetProperty("schema");
        var strategyPatterns = seleniumIdentitySchema.GetProperty("properties").GetProperty("FindByStrategy")
            .GetProperty("allOf").EnumerateArray().Select(constraint => constraint.GetProperty("pattern").GetString()).ToArray();
        Assert.That(strategyPatterns, Does.Contain("^(Id|ClassName|CssSelector|LinkText|Name|PartialLinkText|TagName|XPath)$(?![\\s\\S])"));
        Assert.That(strategyPatterns, Does.Contain("\\S"));
        Assert.That(seleniumIdentitySchema.GetProperty("properties").GetProperty("Identifier").GetProperty("pattern").GetString(),
            Is.EqualTo("\\S"));

        var created = GetStructuredJson(await client.CallToolAsync("create_application", new Dictionary<string, object?>
        {
            ["typeKey"] = seleniumTypeKey,
            ["applicationName"] = "Selenium storefront",
            ["settings"] = new Dictionary<string, object?>
            {
                ["PreferredBrowser"] = "Edge",
                ["TargetUri"] = "https://example.test/selenium",
                ["UseGrid"] = true,
                ["GridUrl"] = "https://grid.example.test:4444/wd/hub"
            }
        }));
        var applicationId = created.GetProperty("applicationId").GetString()!;
        var initial = GetStructuredJson(await client.CallToolAsync("get_application", new Dictionary<string, object?>
        {
            ["applicationId"] = applicationId
        }));
        var initialSettings = initial.GetProperty("settings");
        Assert.That(initial.GetProperty("application").GetProperty("typeKey").GetString(), Is.EqualTo(seleniumTypeKey));
        Assert.That(initialSettings.GetProperty("PreferredBrowser").GetString(), Is.EqualTo("Edge"));
        Assert.That(initialSettings.GetProperty("UseGrid").GetBoolean(), Is.True);
        Assert.That(initialSettings.GetProperty("GridUrl").GetString(), Is.EqualTo("https://grid.example.test:4444/wd/hub"));

        var update = await client.CallToolAsync("update_application", new Dictionary<string, object?>
        {
            ["applicationId"] = applicationId,
            ["expectedRevision"] = initial.GetProperty("settingsRevision").GetString(),
            ["settingsPatch"] = new Dictionary<string, object?> { ["GridUrl"] = "https://grid-next.example.test:4444/wd/hub" }
        });
        Assert.That(update.IsError, Is.Not.True);
        var updated = GetStructuredJson(await client.CallToolAsync("get_application", new Dictionary<string, object?>
        {
            ["applicationId"] = applicationId
        }));
        var updatedSettings = updated.GetProperty("settings");
        Assert.That(updatedSettings.GetProperty("GridUrl").GetString(), Is.EqualTo("https://grid-next.example.test:4444/wd/hub"));
        Assert.That(updatedSettings.GetProperty("UseGrid").GetBoolean(), Is.True);
        Assert.That(updatedSettings.GetProperty("TargetUri").GetString(), Is.EqualTo("https://example.test/selenium"));
        Assert.That(updatedSettings.GetProperty("PreferredBrowser").GetString(), Is.EqualTo("Edge"));

        var homeScreenId = created.GetProperty("homeScreenId").GetString()!;
        var invalidWriteCount = setup.Controls.Count;
        foreach (var invalidIdentity in new object?[]
        {
            new Dictionary<string, object?> { ["Identifier"] = "#missing-strategy" },
            new Dictionary<string, object?> { ["FindByStrategy"] = "Unsupported", ["Identifier"] = "#invalid" },
            new Dictionary<string, object?> { ["FindByStrategy"] = "Id\n", ["Identifier"] = "#invalid" },
            new Dictionary<string, object?> { ["FindByStrategy"] = "CssSelector", ["Identifier"] = "  " },
            new Dictionary<string, object?>
            {
                ["FindByStrategy"] = "CssSelector",
                ["Identifier"] = "#parent",
                ["Next"] = new Dictionary<string, object?> { ["FindByStrategy"] = "Unsupported", ["Identifier"] = "#child" }
            },
            new Dictionary<string, object?>
            {
                ["FindByStrategy"] = "CssSelector",
                ["Identifier"] = "#frame",
                ["FrameHierarchy"] = new[]
                {
                    new Dictionary<string, object?> { ["FindByStrategy"] = "PartialLinkText", ["Identifier"] = "frame" }
                }
            },
            new Dictionary<string, object?>
            {
                ["FindByStrategy"] = "CssSelector",
                ["Identifier"] = "#frame",
                ["FrameHierarchy"] = new[]
                {
                    new Dictionary<string, object?> { ["FindByStrategy"] = "Name\n", ["Identifier"] = "frame" }
                }
            },
            new Dictionary<string, object?>
            {
                ["FindByStrategy"] = "CssSelector",
                ["Identifier"] = "#frame",
                ["FrameHierarchy"] = new[]
                {
                    new Dictionary<string, object?> { ["FindByStrategy"] = "Index", ["Identifier"] = "first" }
                }
            },
            new Dictionary<string, object?>
            {
                ["FindByStrategy"] = "CssSelector",
                ["Identifier"] = "#frame",
                ["FrameHierarchy"] = new[]
                {
                    new Dictionary<string, object?> { ["FindByStrategy"] = "Index", ["Identifier"] = "-1" }
                }
            },
            new Dictionary<string, object?>
            {
                ["FindByStrategy"] = "CssSelector",
                ["Identifier"] = "#frame",
                ["FrameHierarchy"] = new[]
                {
                    new Dictionary<string, object?> { ["FindByStrategy"] = "Index", ["Identifier"] = "2147483648" }
                }
            }
        })
        {
            var invalid = await client.CallToolAsync("add_control", new Dictionary<string, object?>
            {
                ["applicationId"] = applicationId,
                ["screenId"] = homeScreenId,
                ["controlName"] = "Invalid Selenium locator",
                ["identity"] = invalidIdentity
            });
            Assert.That(invalid.IsError, Is.True);
            Assert.That(GetToolError(invalid).GetProperty("code").GetString(), Is.EqualTo("InvalidControlIdentity"));
            Assert.That(setup.Controls.Count, Is.EqualTo(invalidWriteCount));
        }

        var validIdentity = await client.CallToolAsync("add_control", new Dictionary<string, object?>
        {
            ["applicationId"] = applicationId,
            ["screenId"] = homeScreenId,
            ["controlName"] = "Selenium submit",
            ["identity"] = new Dictionary<string, object?>
            {
                ["FindByStrategy"] = "CssSelector",
                ["Identifier"] = "#submit",
                ["FrameHierarchy"] = new[] { new Dictionary<string, object?> { ["Identifier"] = "main-frame" } }
            }
        });
        Assert.That(validIdentity.IsError, Is.Not.True);
        var registered = GetStructuredJson(validIdentity);
        var control = GetStructuredJson(await client.CallToolAsync("get_control", new Dictionary<string, object?>
        {
            ["applicationId"] = applicationId,
            ["controlId"] = registered.GetProperty("controlId").GetString(),
            ["version"] = "1.0"
        }));
        var identity = control.GetProperty("identity");
        Assert.That(identity.GetProperty("FindByStrategy").GetString(), Is.EqualTo("CssSelector"));
        Assert.That(identity.GetProperty("Identifier").GetString(), Is.EqualTo("#submit"));
        Assert.That(identity.GetProperty("FrameHierarchy")[0].GetProperty("FindByStrategy").GetString(), Is.EqualTo("Name"));
        Assert.That(identity.GetProperty("FrameHierarchy")[0].GetProperty("Identifier").GetString(), Is.EqualTo("main-frame"));
        Assert.That(control.GetProperty("control").GetProperty("screenId").GetString(), Is.EqualTo(homeScreenId));
        Assert.That(control.GetProperty("control").GetProperty("version").GetString(), Is.EqualTo("1.0"));

        var zeroIndexControl = GetStructuredJson(await client.CallToolAsync("add_control", new Dictionary<string, object?>
        {
            ["applicationId"] = applicationId,
            ["screenId"] = homeScreenId,
            ["controlName"] = "Selenium frame index zero",
            ["identity"] = new Dictionary<string, object?>
            {
                ["FindByStrategy"] = "CssSelector",
                ["Identifier"] = "#inside-frame",
                ["FrameHierarchy"] = new[]
                {
                    new Dictionary<string, object?> { ["FindByStrategy"] = "Index", ["Identifier"] = "0" }
                }
            }
        }));
        var zeroIndexReadback = GetStructuredJson(await client.CallToolAsync("get_control", new Dictionary<string, object?>
        {
            ["applicationId"] = applicationId,
            ["controlId"] = zeroIndexControl.GetProperty("controlId").GetString(),
            ["version"] = "1.0"
        }));
        Assert.That(zeroIndexReadback.GetProperty("identity").GetProperty("FrameHierarchy")[0]
            .GetProperty("FindByStrategy").GetString(), Is.EqualTo("Index"));
        Assert.That(zeroIndexReadback.GetProperty("identity").GetProperty("FrameHierarchy")[0]
            .GetProperty("Identifier").GetString(), Is.EqualTo("0"));

        await client.DisposeAsync();
    }

    [Test]
    public async Task JavaApplicationSettingsAndIdentityRoundTripThroughMcp()
    {
        var setup = CreateServices();
        setup.DataManager.UpdateApplicationAsync(Arg.Any<ApplicationDescription>()).Returns(call =>
        {
            var updated = call.Arg<ApplicationDescription>();
            var index = setup.SavedApplications.FindIndex(application => application.ApplicationId == updated.ApplicationId);
            setup.SavedApplications[index] = updated;
            return Task.CompletedTask;
        });
        var updateService = new ApplicationUpdateService(setup.DataManager, setup.Registry,
            setup.SchemaService, new Pixel.Automation.RunTime.Serialization.JsonSerializer(), new ApplicationWriteCoordinator());
        var javaSetup = setup with { UpdateService = updateService };
        var port = GetAvailablePort();
        await using var endpoint = await StartEndpoint(new McpEndpointOptions(port, BearerToken), javaSetup);
        var transport = new HttpClientTransport(new HttpClientTransportOptions
        {
            Endpoint = endpoint!.EndpointUri,
            TransportMode = HttpTransportMode.StreamableHttp,
            AdditionalHeaders = new Dictionary<string, string> { ["Authorization"] = $"Bearer {BearerToken}" }
        });
        var client = await McpClient.CreateAsync(transport);

        var javaTypeKey = ApplicationTypeRegistry.GetTypeKey(typeof(JavaApplication));
        var typeList = GetStructuredJson(await client.CallToolAsync("list_application_types"));
        Assert.That(typeList.GetProperty("items").EnumerateArray().Any(item =>
            item.GetProperty("typeKey").GetString() == javaTypeKey
            && item.GetProperty("supportedPlatforms").EnumerateArray().Any(platform => platform.GetString() == "WINDOWS")), Is.True);
        var javaType = GetStructuredJson(await client.CallToolAsync("list_application_types",
            new Dictionary<string, object?> { ["typeKey"] = javaTypeKey })).GetProperty("selectedType");
        var settingProperties = javaType.GetProperty("settingsSchema").GetProperty("properties");
        Assert.That(settingProperties.TryGetProperty("ExecutablePath", out _), Is.True);
        Assert.That(settingProperties.TryGetProperty("WorkingDirectory", out _), Is.True);
        Assert.That(settingProperties.TryGetProperty("WindowStyle", out _), Is.True);
        Assert.That(settingProperties.GetProperty("WindowStyle").GetProperty("enum").EnumerateArray()
            .Any(value => value.GetString() == "Normal"), Is.True);
        Assert.That(javaType.GetProperty("controlIdentitySchemas").GetArrayLength(), Is.EqualTo(1));
        var identitySchema = javaType.GetProperty("controlIdentitySchemas")[0].GetProperty("schema");
        var identityProperties = identitySchema.GetProperty("properties");
        Assert.That(identityProperties.TryGetProperty("Role", out _), Is.True);
        Assert.That(identitySchema.GetProperty("required").EnumerateArray().Any(name => name.GetString() == "Role"), Is.True);
        Assert.That(identityProperties.TryGetProperty("Depth", out _), Is.False);
        Assert.That(identityProperties.TryGetProperty("ProcessId", out _), Is.False);

        var created = GetStructuredJson(await client.CallToolAsync("create_application", new Dictionary<string, object?>
        {
            ["typeKey"] = javaTypeKey,
            ["applicationName"] = "Java Access Bridge app",
            ["settings"] = new Dictionary<string, object?>
            {
                ["ExecutablePath"] = @"C:\Apps\Sample\sample.exe",
                ["WindowStyle"] = "Maximized",
                ["UseShellExecute"] = true,
                ["LaunchArguments"] = "--initial"
            }
        }));
        var applicationId = created.GetProperty("applicationId").GetString()!;
        var initial = GetStructuredJson(await client.CallToolAsync("get_application", new Dictionary<string, object?>
        {
            ["applicationId"] = applicationId
        }));
        var initialSettings = initial.GetProperty("settings");
        Assert.That(initialSettings.GetProperty("ExecutablePath").GetString(), Is.EqualTo(@"C:\Apps\Sample\sample.exe"));
        Assert.That(initialSettings.GetProperty("WorkingDirectory").GetString(), Is.EqualTo(@"C:\Apps\Sample"));
        Assert.That(initialSettings.GetProperty("WindowStyle").GetString(), Is.EqualTo("Maximized"));
        Assert.That(initialSettings.GetProperty("UseShellExecute").GetBoolean(), Is.True);
        Assert.That(initialSettings.GetProperty("LaunchArguments").GetString(), Is.EqualTo("--initial"));

        var update = await client.CallToolAsync("update_application", new Dictionary<string, object?>
        {
            ["applicationId"] = applicationId,
            ["expectedRevision"] = initial.GetProperty("settingsRevision").GetString(),
            ["settingsPatch"] = new Dictionary<string, object?> { ["LaunchArguments"] = "--updated --safe" }
        });
        Assert.That(update.IsError, Is.Not.True);
        var updated = GetStructuredJson(await client.CallToolAsync("get_application", new Dictionary<string, object?>
        {
            ["applicationId"] = applicationId
        }));
        var updatedSettings = updated.GetProperty("settings");
        Assert.That(updatedSettings.GetProperty("LaunchArguments").GetString(), Is.EqualTo("--updated --safe"));
        Assert.That(updatedSettings.GetProperty("ExecutablePath").GetString(), Is.EqualTo(@"C:\Apps\Sample\sample.exe"));
        Assert.That(updatedSettings.GetProperty("WorkingDirectory").GetString(), Is.EqualTo(@"C:\Apps\Sample"));
        Assert.That(updatedSettings.GetProperty("WindowStyle").GetString(), Is.EqualTo("Maximized"));
        Assert.That(updatedSettings.GetProperty("UseShellExecute").GetBoolean(), Is.True);

        var screenId = created.GetProperty("homeScreenId").GetString()!;
        var writeCount = setup.Controls.Count;
        foreach (var invalidIdentity in new object?[]
        {
            new Dictionary<string, object?> { ["ControlName"] = "Save button" },
            new Dictionary<string, object?> { ["Role"] = "  ", ["ControlName"] = "Save button" }
        })
        {
            var invalid = await client.CallToolAsync("add_control", new Dictionary<string, object?>
            {
                ["applicationId"] = applicationId,
                ["screenId"] = screenId,
                ["controlName"] = "Invalid Java identity",
                ["identity"] = invalidIdentity
            });
            Assert.That(invalid.IsError, Is.True);
            Assert.That(GetToolError(invalid).GetProperty("code").GetString(), Is.EqualTo("InvalidControlIdentity"));
            Assert.That(setup.Controls.Count, Is.EqualTo(writeCount));
        }

        var registered = GetStructuredJson(await client.CallToolAsync("add_control", new Dictionary<string, object?>
        {
            ["applicationId"] = applicationId,
            ["screenId"] = screenId,
            ["controlName"] = "Save button",
            ["identity"] = new Dictionary<string, object?>
            {
                ["Role"] = "push button",
                ["ControlName"] = "Save"
            }
        }));
        var readback = GetStructuredJson(await client.CallToolAsync("get_control", new Dictionary<string, object?>
        {
            ["applicationId"] = applicationId,
            ["controlId"] = registered.GetProperty("controlId").GetString(),
            ["version"] = registered.GetProperty("version").GetString()
        }));
        Assert.That(readback.GetProperty("identity").GetProperty("Role").GetString(), Is.EqualTo("push button"));
        Assert.That(readback.GetProperty("identity").GetProperty("ControlName").GetString(), Is.EqualTo("Save"));
        Assert.That(readback.GetProperty("control").GetProperty("screenId").GetString(), Is.EqualTo(screenId));
        Assert.That(readback.GetProperty("control").GetProperty("version").GetString(), Is.EqualTo("1.0"));

        await client.DisposeAsync();
    }

    [Test]
    public async Task RestApiApplicationSettingsRoundTripThroughMcpAndRejectsControls()
    {
        var setup = CreateServices();
        setup.DataManager.UpdateApplicationAsync(Arg.Any<ApplicationDescription>()).Returns(call =>
        {
            var updated = call.Arg<ApplicationDescription>();
            var index = setup.SavedApplications.FindIndex(application => application.ApplicationId == updated.ApplicationId);
            setup.SavedApplications[index] = updated;
            return Task.CompletedTask;
        });
        var updateService = new ApplicationUpdateService(setup.DataManager, setup.Registry,
            setup.SchemaService, new Pixel.Automation.RunTime.Serialization.JsonSerializer(), new ApplicationWriteCoordinator());
        var restSetup = setup with { UpdateService = updateService };
        var port = GetAvailablePort();
        await using var endpoint = await StartEndpoint(new McpEndpointOptions(port, BearerToken), restSetup);
        var transport = new HttpClientTransport(new HttpClientTransportOptions
        {
            Endpoint = endpoint!.EndpointUri,
            TransportMode = HttpTransportMode.StreamableHttp,
            AdditionalHeaders = new Dictionary<string, string> { ["Authorization"] = $"Bearer {BearerToken}" }
        });
        var client = await McpClient.CreateAsync(transport);

        var restTypeKey = ApplicationTypeRegistry.GetTypeKey(typeof(Pixel.Automation.RestApi.Components.RestApiApplication));
        var listedTypes = GetStructuredJson(await client.CallToolAsync("list_application_types"));
        Assert.That(listedTypes.GetProperty("items").EnumerateArray().Any(item =>
            item.GetProperty("typeKey").GetString() == restTypeKey), Is.True);
        var selectedType = GetStructuredJson(await client.CallToolAsync("list_application_types",
            new Dictionary<string, object?> { ["typeKey"] = restTypeKey })).GetProperty("selectedType");
        var settingsSchema = selectedType.GetProperty("settingsSchema").GetProperty("properties");
        Assert.That(settingsSchema.TryGetProperty("BaseUrl", out _), Is.True);
        Assert.That(settingsSchema.TryGetProperty("RestClient", out _), Is.False);
        Assert.That(selectedType.GetProperty("controlIdentitySchemas").GetArrayLength(), Is.EqualTo(0));

        var created = GetStructuredJson(await client.CallToolAsync("create_application", new Dictionary<string, object?>
        {
            ["typeKey"] = restTypeKey,
            ["applicationName"] = "REST MCP app",
            ["settings"] = new Dictionary<string, object?> { ["BaseUrl"] = "https://api.example.test/v1" }
        }));
        var applicationId = created.GetProperty("applicationId").GetString()!;
        var homeScreenId = created.GetProperty("homeScreenId").GetString()!;
        var initial = GetStructuredJson(await client.CallToolAsync("get_application", new Dictionary<string, object?>
        {
            ["applicationId"] = applicationId
        }));
        Assert.That(initial.GetProperty("settings").GetProperty("BaseUrl").GetString(), Is.EqualTo("https://api.example.test/v1"));

        var updated = await client.CallToolAsync("update_application", new Dictionary<string, object?>
        {
            ["applicationId"] = applicationId,
            ["expectedRevision"] = initial.GetProperty("settingsRevision").GetString(),
            ["settingsPatch"] = new Dictionary<string, object?> { ["BaseUrl"] = "https://api-updated.example.test/v2" }
        });
        Assert.That(updated.IsError, Is.Not.True);
        var readback = GetStructuredJson(await client.CallToolAsync("get_application", new Dictionary<string, object?>
        {
            ["applicationId"] = applicationId
        }));
        Assert.That(readback.GetProperty("settings").GetProperty("BaseUrl").GetString(),
            Is.EqualTo("https://api-updated.example.test/v2"));

        var controlsBeforeUnsupportedAttempt = setup.Controls.Count;
        var addControl = await client.CallToolAsync("add_control", new Dictionary<string, object?>
        {
            ["applicationId"] = applicationId,
            ["screenId"] = homeScreenId,
            ["controlName"] = "Unsupported REST control",
            ["identity"] = new Dictionary<string, object?>()
        });
        Assert.That(addControl.IsError, Is.True);
        Assert.That(GetToolError(addControl).GetProperty("code").GetString(), Is.EqualTo("UnsupportedApplicationType"));
        Assert.That(setup.Controls.Count, Is.EqualTo(controlsBeforeUnsupportedAttempt));

        await client.DisposeAsync();
    }

    [Test]
    public async Task AndroidApplicationSettingsAndIdentityRoundTripThroughMcp()
    {
        var setup = CreateServices();
        setup.DataManager.UpdateApplicationAsync(Arg.Any<ApplicationDescription>()).Returns(call =>
        {
            var updated = call.Arg<ApplicationDescription>();
            var index = setup.SavedApplications.FindIndex(application => application.ApplicationId == updated.ApplicationId);
            setup.SavedApplications[index] = updated;
            return Task.CompletedTask;
        });
        var updateService = new ApplicationUpdateService(setup.DataManager, setup.Registry,
            setup.SchemaService, new Pixel.Automation.RunTime.Serialization.JsonSerializer(), new ApplicationWriteCoordinator());
        var androidSetup = setup with { UpdateService = updateService };
        var port = GetAvailablePort();
        await using var endpoint = await StartEndpoint(new McpEndpointOptions(port, BearerToken), androidSetup);
        var transport = new HttpClientTransport(new HttpClientTransportOptions
        {
            Endpoint = endpoint!.EndpointUri,
            TransportMode = HttpTransportMode.StreamableHttp,
            AdditionalHeaders = new Dictionary<string, string> { ["Authorization"] = $"Bearer {BearerToken}" }
        });
        var client = await McpClient.CreateAsync(transport);

        var androidTypeKey = ApplicationTypeRegistry.GetTypeKey(typeof(AndroidApplication));
        var nativeIdentityKey = ApplicationTypeRegistry.GetTypeKey(typeof(AndroidNativeControlIdentity));
        var webIdentityKey = ApplicationTypeRegistry.GetTypeKey(typeof(AppiumWebControlIdentity));
        var listedTypes = GetStructuredJson(await client.CallToolAsync("list_application_types"));
        Assert.That(listedTypes.GetProperty("items").EnumerateArray().Any(item =>
            item.GetProperty("typeKey").GetString() == androidTypeKey), Is.True);
        var discovered = GetStructuredJson(await client.CallToolAsync("list_application_types",
            new Dictionary<string, object?> { ["typeKey"] = androidTypeKey })).GetProperty("selectedType");
        var settingsProperties = discovered.GetProperty("settingsSchema").GetProperty("properties");
        Assert.That(settingsProperties.GetProperty("PlatformName").GetProperty("default").GetString(), Is.EqualTo("Android"));
        Assert.That(settingsProperties.GetProperty("AutomationName").GetProperty("default").GetString(), Is.EqualTo("UIAutomator2"));
        var capabilitiesSchema = settingsProperties.GetProperty("Capabilities");
        var capabilitiesObjectSchema = FindSchemaObjectBranch(capabilitiesSchema);
        var capabilityValueSchema = capabilitiesObjectSchema.GetProperty("additionalProperties");
        Assert.That(capabilityValueSchema.GetProperty("anyOf").EnumerateArray()
            .Any(schema => schema.GetProperty("type").GetString() == "string"), Is.True);
        var identitySchemas = discovered.GetProperty("controlIdentitySchemas").EnumerateArray().ToArray();
        Assert.That(identitySchemas.Select(item => item.GetProperty("identityTypeKey").GetString()),
            Is.EquivalentTo(new[] { nativeIdentityKey, webIdentityKey }));
        var webIdentitySchema = identitySchemas.Single(item => item.GetProperty("identityTypeKey").GetString() == webIdentityKey)
            .GetProperty("schema");
        var frameHierarchySchema = FindSchemaTypeBranch(
            webIdentitySchema.GetProperty("properties").GetProperty("FrameHierarchy"), "array");
        var frameItemSchema = frameHierarchySchema.GetProperty("items");
        Assert.That(frameItemSchema.TryGetProperty("anyOf", out var nullableFrameBranches)
            && nullableFrameBranches.EnumerateArray().Any(branch =>
                branch.TryGetProperty("type", out var branchType) && branchType.GetString() == "null"), Is.False,
            "FrameHierarchy schema must reject null entries.");
        var frameDefinitionKey = frameItemSchema.GetProperty("$ref").GetString()!.Split('/').Last();
        var frameStrategySchema = webIdentitySchema.GetProperty("definitions").GetProperty(frameDefinitionKey)
            .GetProperty("properties").GetProperty("FindByStrategy");
        Assert.That(SchemaAllowsNull(frameStrategySchema), Is.False, frameStrategySchema.GetRawText());

        var created = GetStructuredJson(await client.CallToolAsync("create_application", new Dictionary<string, object?>
        {
            ["typeKey"] = androidTypeKey,
            ["applicationName"] = "Android MCP app",
            ["settings"] = new Dictionary<string, object?>
            {
                ["DeviceName"] = "Pixel_8_API_35",
                ["App"] = @"C:\Apps\sample.apk",
                ["Capabilities"] = new Dictionary<string, string> { ["appium:appWaitActivity"] = "com.example.MainActivity" }
            }
        }));
        var applicationId = created.GetProperty("applicationId").GetString()!;
        var initial = GetStructuredJson(await client.CallToolAsync("get_application", new Dictionary<string, object?>
        {
            ["applicationId"] = applicationId
        }));
        var initialSettings = initial.GetProperty("settings");
        Assert.That(initialSettings.GetProperty("PlatformName").GetString(), Is.EqualTo("Android"));
        Assert.That(initialSettings.GetProperty("AutomationName").GetString(), Is.EqualTo("UIAutomator2"));
        Assert.That(initialSettings.GetProperty("Capabilities").GetProperty("appium:appWaitActivity").GetString(),
            Is.EqualTo("com.example.MainActivity"));

        var update = await client.CallToolAsync("update_application", new Dictionary<string, object?>
        {
            ["applicationId"] = applicationId,
            ["expectedRevision"] = initial.GetProperty("settingsRevision").GetString(),
            ["settingsPatch"] = new Dictionary<string, object?>
            {
                ["Capabilities"] = new Dictionary<string, string>
                {
                    ["appium:appWaitActivity"] = "com.example.MainActivity",
                    ["appium:autoGrantPermissions"] = "true"
                }
            }
        });
        Assert.That(update.IsError, Is.Not.True);
        var updated = GetStructuredJson(await client.CallToolAsync("get_application", new Dictionary<string, object?>
        {
            ["applicationId"] = applicationId
        }));
        var updatedSettings = updated.GetProperty("settings");
        Assert.That(updatedSettings.GetProperty("PlatformName").GetString(), Is.EqualTo("Android"));
        Assert.That(updatedSettings.GetProperty("AutomationName").GetString(), Is.EqualTo("UIAutomator2"));
        Assert.That(updatedSettings.GetProperty("DeviceName").GetString(), Is.EqualTo("Pixel_8_API_35"));
        Assert.That(updatedSettings.GetProperty("App").GetString(), Is.EqualTo(@"C:\Apps\sample.apk"));
        Assert.That(updatedSettings.GetProperty("Capabilities").GetProperty("appium:appWaitActivity").GetString(),
            Is.EqualTo("com.example.MainActivity"));
        Assert.That(updatedSettings.GetProperty("Capabilities").GetProperty("appium:autoGrantPermissions").GetString(),
            Is.EqualTo("true"));

        var screenId = created.GetProperty("homeScreenId").GetString()!;
        var controlsBeforeInvalidInput = setup.Controls.Count;
        foreach (var invalidIdentity in new object?[]
        {
            new Dictionary<string, object?> { ["FindByStrategy"] = "Id", ["Identifier"] = "x" },
            new Dictionary<string, object?> { ["identityType"] = "Missing.Assembly:Missing.Identity", ["FindByStrategy"] = "Id", ["Identifier"] = "x" },
            new Dictionary<string, object?> { ["identityType"] = nativeIdentityKey, ["Identifier"] = "x" },
            new Dictionary<string, object?> { ["identityType"] = nativeIdentityKey, ["FindByStrategy"] = "Unknown", ["Identifier"] = "x" },
            new Dictionary<string, object?> { ["identityType"] = nativeIdentityKey, ["FindByStrategy"] = "Id", ["Identifier"] = " " },
            new Dictionary<string, object?> { ["identityType"] = webIdentityKey, ["Identifier"] = "#x" },
            new Dictionary<string, object?> { ["identityType"] = webIdentityKey, ["FindByStrategy"] = "Unsupported", ["Identifier"] = "#x" },
            new Dictionary<string, object?> { ["identityType"] = webIdentityKey, ["FindByStrategy"] = "CssSelector", ["Identifier"] = "  " },
            new Dictionary<string, object?> { ["identityType"] = webIdentityKey, ["FindByStrategy"] = "CssSelector", ["Identifier"] = "#x", ["FrameHierarchy"] = new[] { new Dictionary<string, object?> { ["FindByStrategy"] = "Index", ["Identifier"] = "2147483648" } } },
            new Dictionary<string, object?> { ["identityType"] = webIdentityKey, ["FindByStrategy"] = "CssSelector", ["Identifier"] = "#x", ["FrameHierarchy"] = new[] { new Dictionary<string, object?> { ["FindByStrategy"] = null, ["Identifier"] = "main-frame" } } },
            new Dictionary<string, object?> { ["identityType"] = webIdentityKey, ["FindByStrategy"] = "CssSelector", ["Identifier"] = "#x", ["FrameHierarchy"] = new object?[] { null } },
            new Dictionary<string, object?> { ["identityType"] = webIdentityKey, ["FindByStrategy"] = "CssSelector", ["Identifier"] = "#x", ["FrameHierarchy"] = new[] { new Dictionary<string, object?> { ["FindByStrategy"] = "Index", ["Identifier"] = "bad" } } },
            new Dictionary<string, object?> { ["identityType"] = webIdentityKey, ["FindByStrategy"] = "CssSelector", ["Identifier"] = "#x", ["FrameHierarchy"] = new[] { new Dictionary<string, object?> { ["FindByStrategy"] = "Index", ["Identifier"] = "-1" } } },
            new Dictionary<string, object?> { ["identityType"] = nativeIdentityKey, ["FindByStrategy"] = "IOS UI Automation", ["Identifier"] = "x" }
        })
        {
            var invalid = await client.CallToolAsync("add_control", new Dictionary<string, object?>
            {
                ["applicationId"] = applicationId,
                ["screenId"] = screenId,
                ["controlName"] = "Invalid Android identity",
                ["identity"] = invalidIdentity
            });
            Assert.That(invalid.IsError, Is.True);
            var expectedCode = invalidIdentity is Dictionary<string, object?> values
                && values.TryGetValue("identityType", out var identityType)
                    ? Equals(identityType, "Missing.Assembly:Missing.Identity") ? "UnknownIdentityKind" : "InvalidControlIdentity"
                    : "IdentityTypeRequired";
            var actualCode = GetToolError(invalid).GetProperty("code").GetString();
            Assert.That(actualCode, Is.EqualTo(expectedCode), $"Unexpected code for {JsonSerializer.Serialize(invalidIdentity)}");
            Assert.That(setup.Controls.Count, Is.EqualTo(controlsBeforeInvalidInput));
        }

        var identityCases = new[]
        {
            (Key: nativeIdentityKey, Strategy: "Accessibility Id", Identifier: "save-native", Name: "Native save"),
            (Key: webIdentityKey, Strategy: "CssSelector", Identifier: "#save-web", Name: "Web save")
        };
        foreach (var identityCase in identityCases)
        {
            var identityPayload = new Dictionary<string, object?>
            {
                ["identityType"] = identityCase.Key,
                ["FindByStrategy"] = identityCase.Strategy,
                ["Identifier"] = identityCase.Identifier
            };
            if (identityCase.Key == webIdentityKey)
            {
                identityPayload["FrameHierarchy"] = new object[]
                {
                    new Dictionary<string, object?> { ["Identifier"] = "main-frame" },
                    new Dictionary<string, object?> { ["FindByStrategy"] = "Index", ["Identifier"] = "0" }
                };
            }

            var registration = await client.CallToolAsync("add_control", new Dictionary<string, object?>
            {
                ["applicationId"] = applicationId,
                ["screenId"] = screenId,
                ["controlName"] = identityCase.Name,
                ["identity"] = identityPayload
            });
            Assert.That(registration.IsError == true, Is.False,
                registration.IsError == true ? GetToolError(registration).GetRawText() : string.Empty);
            var registered = GetStructuredJson(registration);
            var readback = GetStructuredJson(await client.CallToolAsync("get_control", new Dictionary<string, object?>
            {
                ["applicationId"] = applicationId,
                ["controlId"] = registered.GetProperty("controlId").GetString(),
                ["version"] = registered.GetProperty("version").GetString()
            }));
            var identity = readback.GetProperty("identity");
            Assert.That(identity.GetProperty("identityType").GetString(), Is.EqualTo(identityCase.Key));
            Assert.That(identity.GetProperty("FindByStrategy").GetString(), Is.EqualTo(identityCase.Strategy));
            Assert.That(identity.GetProperty("Identifier").GetString(), Is.EqualTo(identityCase.Identifier));
            if (identityCase.Key == webIdentityKey)
            {
                var frames = identity.GetProperty("FrameHierarchy");
                Assert.That(frames.GetArrayLength(), Is.EqualTo(2));
                Assert.That(frames[0].GetProperty("FindByStrategy").GetString(), Is.EqualTo("Name"));
                Assert.That(frames[1].GetProperty("FindByStrategy").GetString(), Is.EqualTo("Index"));
                Assert.That(frames[1].GetProperty("Identifier").GetString(), Is.EqualTo("0"));
            }
            Assert.That(readback.GetProperty("control").GetProperty("screenId").GetString(), Is.EqualTo(screenId));
            Assert.That(readback.GetProperty("control").GetProperty("version").GetString(), Is.EqualTo("1.0"));
        }

        await client.DisposeAsync();
    }

    [Test]
    public void AppiumFrameIndexValidationAndPlaybackUseInvariantParsing()
    {
        var legacyNullStrategy = new Pixel.Automation.RunTime.Serialization.JsonSerializer()
            .DeserializeContent<Pixel.Automation.Appium.Components.FrameIdentity>("""{"FindByStrategy":null,"Identifier":"main-frame","AvilableIdentifiers":[]}""");
        Assert.That(legacyNullStrategy.FindByStrategy, Is.Null,
            "The runtime serializer must continue reading legacy frames with an explicit null strategy.");

        var defaultFrame = new Pixel.Automation.Appium.Components.FrameIdentity { Identifier = "main-frame" };
        Assert.That(defaultFrame.FindByStrategy, Is.EqualTo("Name"));

        foreach (var invalidIdentifier in new[] { "bad", "-1", "2147483648" })
        {
            var invalidFrame = new Pixel.Automation.Appium.Components.FrameIdentity
            {
                FindByStrategy = "Index",
                Identifier = invalidIdentifier
            };
            Assert.That(invalidFrame.Validate(new System.ComponentModel.DataAnnotations.ValidationContext(invalidFrame)),
                Is.Not.Empty, $"Expected index '{invalidIdentifier}' to be rejected.");
            Assert.Throws<FormatException>(() => invalidFrame.ParseFrameIndex());
        }

        var frame = new Pixel.Automation.Appium.Components.FrameIdentity { FindByStrategy = "Index", Identifier = "0" };
        Assert.That(frame.Validate(new System.ComponentModel.DataAnnotations.ValidationContext(frame)), Is.Empty);
        Assert.That(frame.ParseFrameIndex(), Is.EqualTo(0));
        var culture = CultureInfo.GetCultureInfo("fa-IR");
        var originalCulture = CultureInfo.CurrentCulture;
        var originalUiCulture = CultureInfo.CurrentUICulture;
        try
        {
            CultureInfo.CurrentCulture = culture;
            CultureInfo.CurrentUICulture = culture;
            Assert.That(frame.ParseFrameIndex(), Is.EqualTo(0));
        }
        finally
        {
            CultureInfo.CurrentCulture = originalCulture;
            CultureInfo.CurrentUICulture = originalUiCulture;
        }
    }

    [Test]
    public void SeleniumFrameIndexValidationAndPlaybackUseInvariantParsingRules()
    {
        var setup = CreateServices();
        var seleniumTypeKey = ApplicationTypeRegistry.GetTypeKey(typeof(Pixel.Automation.Web.Selenium.Components.WebApplication));
        using var identityInput = JsonDocument.Parse("""
            {
              "FindByStrategy": "CssSelector",
              "Identifier": "#inside-frame",
              "FrameHierarchy": [{ "FindByStrategy": "Index", "Identifier": "+0" }]
            }
            """);
        var culture = CultureInfo.GetCultureInfo("fa-IR");
        Assert.That(culture.NumberFormat.PositiveSign, Is.Not.EqualTo(CultureInfo.InvariantCulture.NumberFormat.PositiveSign));
        var originalCulture = CultureInfo.CurrentCulture;
        var originalUiCulture = CultureInfo.CurrentUICulture;

        try
        {
            CultureInfo.CurrentCulture = culture;
            CultureInfo.CurrentUICulture = culture;

            // The same JSON contract and validation path used by add_control accepts invariant +0 under this culture.
            var identity = (Pixel.Automation.Web.Selenium.Components.WebControlIdentity)
                setup.SchemaService.CreateControlIdentity(seleniumTypeKey, identityInput.RootElement);
            var frame = identity.FrameHierarchy.Single();
            var webDriver = Substitute.For<IWebDriver>();
            var targetLocator = Substitute.For<ITargetLocator>();
            webDriver.SwitchTo().Returns(targetLocator);
            var application = new Pixel.Automation.Web.Selenium.Components.WebApplication { WebDriver = webDriver };
            var entityManager = Substitute.For<IEntityManager>();
            entityManager.GetOwnerApplication<Pixel.Automation.Web.Selenium.Components.WebApplication>(Arg.Any<IComponent>())
                .Returns(application);
            var locator = new Pixel.Automation.Web.Selenium.Components.WebControlLocatorComponent
            {
                EntityManager = entityManager
            };

            locator.SwitchToFrame(frame, identity);

            targetLocator.Received(1).Frame(0);
        }
        finally
        {
            CultureInfo.CurrentCulture = originalCulture;
            CultureInfo.CurrentUICulture = originalUiCulture;
        }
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

    private static JsonElement FindSchemaObjectBranch(JsonElement schema)
    {
        if (schema.ValueKind == JsonValueKind.Object
            && schema.TryGetProperty("type", out var type)
            && type.ValueKind == JsonValueKind.String && type.GetString() == "object"
            && schema.TryGetProperty("additionalProperties", out _))
            return schema;

        if (schema.ValueKind == JsonValueKind.Object)
        {
            foreach (var property in schema.EnumerateObject())
            {
                if (property.Value.ValueKind is JsonValueKind.Object or JsonValueKind.Array)
                {
                    try { return FindSchemaObjectBranch(property.Value); }
                    catch (InvalidOperationException) { }
                }
            }
        }
        else if (schema.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in schema.EnumerateArray())
            {
                try { return FindSchemaObjectBranch(item); }
                catch (InvalidOperationException) { }
            }
        }
        throw new InvalidOperationException("Capabilities schema has no object branch.");
    }

    private static JsonElement FindSchemaTypeBranch(JsonElement schema, string expectedType)
    {
        if (schema.ValueKind == JsonValueKind.Object
            && schema.TryGetProperty("type", out var type)
            && type.ValueKind == JsonValueKind.String && type.GetString() == expectedType)
            return schema;
        if (schema.ValueKind == JsonValueKind.Object && schema.TryGetProperty("anyOf", out var branches))
        {
            foreach (var branch in branches.EnumerateArray())
            {
                try { return FindSchemaTypeBranch(branch, expectedType); }
                catch (InvalidOperationException) { }
            }
        }
        throw new InvalidOperationException($"Schema has no '{expectedType}' branch.");
    }

    private static bool SchemaAllowsNull(JsonElement schema)
    {
        if (schema.ValueKind == JsonValueKind.Object)
        {
            if (schema.TryGetProperty("type", out var type) && type.GetString() == "null") return true;
            foreach (var keyword in new[] { "anyOf", "oneOf" })
            {
                if (schema.TryGetProperty(keyword, out var branches)
                    && branches.EnumerateArray().Any(SchemaAllowsNull)) return true;
            }
        }
        return false;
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
        var controls = new List<ControlDescription> { firstControl, latestControl };
        var dataManager = Substitute.For<IApplicationDataManager>();
        dataManager.GetAllApplications().Returns(_ => applications.ToArray());
        dataManager.GetApplicationForReconciliationAsync(Arg.Any<string>()).Returns(call =>
            Task.FromResult(applications.SingleOrDefault(item => item.ApplicationId == call.Arg<string>())));
        dataManager.AddApplicationScreen(Arg.Any<ApplicationDescription>(), Arg.Any<ApplicationScreen>()).Returns(call =>
        {
            var current = applications.Single(item => item.ApplicationId == call.Arg<ApplicationDescription>().ApplicationId);
            current.Screens.Add(call.Arg<ApplicationScreen>());
            return Task.CompletedTask;
        });
        dataManager.AddApplicationAsync(Arg.Any<ApplicationDescription>()).Returns(call =>
        {
            applications.Add(call.Arg<ApplicationDescription>());
            return Task.CompletedTask;
        });
        dataManager.GetApplicationForReconciliationAsync(Arg.Any<string>()).Returns(call =>
            Task.FromResult(applications.SingleOrDefault(item => item.ApplicationId == call.Arg<string>())));
        dataManager.GetAllVersionsOfControl(Arg.Any<string>(), Arg.Any<string>()).Returns(call => controls
            .Where(saved => saved.ApplicationId == call.ArgAt<string>(0) && saved.ControlId == call.ArgAt<string>(1)).ToArray());

        var typeProvider = Substitute.For<ITypeProvider>();
        typeProvider.GetKnownTypes().Returns(new List<Type>
        {
            typeof(WebApplication),
            typeof(Pixel.Automation.Web.Selenium.Components.WebApplication),
            typeof(WinApplication),
            typeof(JavaApplication),
            typeof(AndroidApplication),
            typeof(Pixel.Automation.RestApi.Components.RestApiApplication)
        });
        var registry = new ApplicationTypeRegistry(typeProvider);
        var schemaService = new ApplicationSchemaService(registry);
        var queryService = new ApplicationRepositoryQueryService(dataManager, registry, schemaService);
        var creationService = new ApplicationCreationService(registry, schemaService, dataManager);
        var writeCoordinator = new ApplicationWriteCoordinator();
        var controlRegistration = new ApplicationControlRegistrationService(dataManager, writeCoordinator);
        var screenCreationService = new ApplicationScreenCreationService(dataManager, writeCoordinator);
        dataManager.AddControlToScreenAsync(Arg.Any<ControlDescription>(), Arg.Any<string>()).Returns(call =>
        {
            var control = call.Arg<ControlDescription>();
            var owner = applications.Single(item => item.ApplicationId == control.ApplicationId);
            var targetScreen = owner.Screens.Single(item => item.ScreenId == call.ArgAt<string>(1));
            if (!targetScreen.AvailableControls.Contains(control.ControlId))
                targetScreen.AvailableControls.Add(control.ControlId);
            controls.Add(control);
            return Task.CompletedTask;
        });
        var updateService = Substitute.For<IApplicationUpdateService>();
        var explorerUpdater = Substitute.For<IApplicationExplorerUpdater>();
        Func<ApplicationDescription, Task> postCreateCallback = application =>
            explorerUpdater.AddCreatedApplicationAsync(application, selectApplication: false);
        Func<ApplicationDescription, string, Task> postUpdateCallback = (application, revision) =>
            explorerUpdater.RefreshUpdatedApplicationAsync(application, revision);
        Func<string, string, Task> postScreenCreateCallback = (applicationId, screenId) =>
            explorerUpdater.RefreshAddedScreenAsync(applicationId, screenId);
        Func<string, string, string, Version, Task<bool>> postControlCreateCallback =
            (applicationId, screenId, controlId, version) =>
                explorerUpdater.RefreshAddedControlAsync(applicationId, screenId, controlId, version);
        explorerUpdater.RefreshAddedControlAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>(), Arg.Any<Version>())
            .Returns(Task.FromResult(true));
        return new TestServices(registry, schemaService, queryService, creationService, screenCreationService,
            controlRegistration, updateService,
            explorerUpdater, postCreateCallback, postUpdateCallback, postScreenCreateCallback,
            postControlCreateCallback, dataManager, applications, controls, description, screen);
    }

    private static Task<McpEndpoint> StartEndpoint(McpEndpointOptions options, TestServices setup,
        bool includePostCreateCallback = true) =>
        McpEndpoint.StartAsync(options,
            configureServices: services => services.AddApplicationMcpServices(setup.Registry,
                setup.SchemaService, setup.QueryService, setup.CreationService, setup.UpdateService, setup.ScreenCreationService,
                setup.ControlRegistrationService),
            configureAdditionalTools: serverBuilder => serverBuilder.AddApplicationMcpTools(
                includePostCreateCallback ? setup.PostCreateCallback : null,
                includePostCreateCallback ? setup.PostUpdateCallback : null,
                includePostCreateCallback ? setup.PostScreenCreateCallback : null,
                includePostCreateCallback ? setup.PostControlCreateCallback : null));

    private sealed record TestServices(ApplicationTypeRegistry Registry, ApplicationSchemaService SchemaService,
        ApplicationRepositoryQueryService QueryService, ApplicationCreationService CreationService,
        ApplicationScreenCreationService ScreenCreationService, IApplicationControlRegistrationService ControlRegistrationService,
        IApplicationUpdateService UpdateService,
        IApplicationExplorerUpdater ExplorerUpdater,
        Func<ApplicationDescription, Task> PostCreateCallback,
        Func<ApplicationDescription, string, Task> PostUpdateCallback,
        Func<string, string, Task> PostScreenCreateCallback,
        Func<string, string, string, Version, Task<bool>> PostControlCreateCallback,
        IApplicationDataManager DataManager, List<ApplicationDescription> SavedApplications,
        List<ControlDescription> Controls,
        ApplicationDescription Application, ApplicationScreen Screen);
}
