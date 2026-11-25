#nullable enable
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using NSubstitute;
using NUnit.Framework;
using Pixel.Automation.Applications;
using Pixel.Automation.Core.Attributes;
using Pixel.Automation.Core.Controls;
using Pixel.Automation.Core.Interfaces;
using Pixel.Automation.Core.Models;
using Pixel.Automation.Mcp;
using Pixel.Persistence.Services.Client;
using Newtonsoft.Json;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.ComponentModel.DataAnnotations;
using System.Runtime.Serialization;
using System.Text.Json;

namespace Pixel.Automation.Mcp.Tests;

[TestFixture]
public sealed class McpEndpointFixture
{
    private const string BearerToken = "headless-test-token";

    [Test]
    public async Task CrossPlatformHostServesAllToolsWithAuthenticationAndNoExplorerCallback()
    {
        var repository = CreateRepository();
        var port = GetAvailablePort();
        await using var endpoint = await StartEndpoint(new McpEndpointOptions(port, BearerToken), repository);

        using var httpClient = new HttpClient();
        var unauthorized = await httpClient.PostAsync(endpoint.EndpointUri, new StringContent("{}"));
        Assert.That(unauthorized.StatusCode, Is.EqualTo(HttpStatusCode.Unauthorized));

        using var wrongOriginRequest = new HttpRequestMessage(HttpMethod.Post, endpoint.EndpointUri)
        {
            Content = new StringContent("{}")
        };
        wrongOriginRequest.Headers.Authorization = new AuthenticationHeaderValue("Bearer", BearerToken);
        wrongOriginRequest.Headers.Add("Origin", "https://untrusted.example");
        Assert.That((await httpClient.SendAsync(wrongOriginRequest)).StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));

        using var wrongHostRequest = new HttpRequestMessage(HttpMethod.Post, endpoint.EndpointUri)
        {
            Content = new StringContent("{}")
        };
        wrongHostRequest.Headers.Authorization = new AuthenticationHeaderValue("Bearer", BearerToken);
        wrongHostRequest.Headers.Host = $"untrusted.example:{port}";
        Assert.That((await httpClient.SendAsync(wrongHostRequest)).StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));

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

        var typeListResult = await client.CallToolAsync("list_application_types");
        var typeListText = GetTextJson(typeListResult);
        var typeResult = GetStructuredJson(typeListResult);
        Assert.That(typeResult.GetProperty("selectedType").ValueKind, Is.EqualTo(JsonValueKind.Null));
        Assert.That(typeListText.GetProperty("selectedType").ValueKind, Is.EqualTo(JsonValueKind.Null));
        Assert.That(typeResult.GetProperty("items").EnumerateArray().Any(item =>
            item.GetProperty("typeKey").GetString() == ApplicationTypeRegistry.GetTypeKey(typeof(HeadlessApplication))), Is.True);

        var selectedTypeResult = await client.CallToolAsync("list_application_types", new Dictionary<string, object?>
        {
            ["typeKey"] = ApplicationTypeRegistry.GetTypeKey(typeof(HeadlessApplication))
        });
        var selectedTypeText = GetTextJson(selectedTypeResult);
        var selectedType = GetStructuredJson(selectedTypeResult).GetProperty("selectedType");
        var selectedTypeFromText = selectedTypeText.GetProperty("selectedType");
        Assert.That(selectedType.GetProperty("settingsSchema").ValueKind, Is.EqualTo(JsonValueKind.Object));
        Assert.That(selectedType.GetProperty("settingsSchema").GetProperty("properties").ValueKind, Is.EqualTo(JsonValueKind.Object));
        Assert.That(selectedType.GetProperty("controlIdentitySchemas").ValueKind, Is.EqualTo(JsonValueKind.Array));
        Assert.That(selectedType.GetProperty("controlIdentitySchemas")[0].GetProperty("schema").ValueKind, Is.EqualTo(JsonValueKind.Object));
        Assert.That(selectedTypeFromText.GetProperty("settingsSchema").ValueKind, Is.EqualTo(JsonValueKind.Object));
        Assert.That(selectedTypeFromText.GetProperty("controlIdentitySchemas")[0].GetProperty("schema").ValueKind, Is.EqualTo(JsonValueKind.Object));

        var applicationList = GetStructuredJson(await client.CallToolAsync("list_applications"));
        Assert.That(applicationList.GetProperty("items")[0].GetProperty("name").GetString(), Is.EqualTo("Seed application"));

        var createdScreen = await client.CallToolAsync("add_screen", new Dictionary<string, object?>
        {
            ["applicationId"] = repository.SeedApplication.ApplicationId,
            ["screenName"] = "Checkout"
        });
        Assert.That(createdScreen.IsError, Is.Not.True);
        var createdScreenResult = GetStructuredJson(createdScreen);
        Assert.That(createdScreenResult.GetProperty("screenId").GetString(), Is.Not.Empty);
        Assert.That(createdScreenResult.GetProperty("explorerUpdated").ValueKind, Is.EqualTo(JsonValueKind.Null));
        var appAfterScreen = GetStructuredJson(await client.CallToolAsync("get_application", new Dictionary<string, object?>
        {
            ["applicationId"] = repository.SeedApplication.ApplicationId
        }));
        Assert.That(appAfterScreen.GetProperty("screens").EnumerateArray().Select(screen => screen.GetProperty("name").GetString()),
            Does.Contain("Checkout"));

        var duplicateScreen = await client.CallToolAsync("add_screen", new Dictionary<string, object?>
        {
            ["applicationId"] = repository.SeedApplication.ApplicationId,
            ["screenName"] = "checkout"
        });
        Assert.That(duplicateScreen.IsError, Is.True);
        Assert.That(GetToolError(duplicateScreen).GetProperty("code").GetString(), Is.EqualTo("DuplicateScreenName"));
        var unknownScreenApplication = await client.CallToolAsync("add_screen", new Dictionary<string, object?>
        {
            ["applicationId"] = "missing-application",
            ["screenName"] = "Checkout"
        });
        Assert.That(unknownScreenApplication.IsError, Is.True);
        Assert.That(GetToolError(unknownScreenApplication).GetProperty("code").GetString(), Is.EqualTo("UnknownApplication"));

        var uncertainScreen = await client.CallToolAsync("add_screen", new Dictionary<string, object?>
        {
            ["applicationId"] = repository.SeedApplication.ApplicationId,
            ["screenName"] = "UnknownOutcome"
        });
        var uncertainScreenError = GetToolError(uncertainScreen);
        Assert.That(uncertainScreen.IsError, Is.True);
        Assert.That(uncertainScreenError.GetProperty("applicationId").GetString(),
            Is.EqualTo(repository.SeedApplication.ApplicationId));
        Assert.That(uncertainScreenError.GetProperty("targetId").GetString(),
            Is.EqualTo(repository.SeedApplication.ApplicationId));
        Assert.That(uncertainScreenError.GetProperty("screenId").GetString(), Is.Not.Empty);
        Assert.That(uncertainScreenError.GetProperty("persistenceOutcome").GetString(), Is.EqualTo("Unknown"));

        var application = repository.SeedApplication;
        var applicationDetail = GetStructuredJson(await client.CallToolAsync("get_application", new Dictionary<string, object?>
        {
            ["applicationId"] = application.ApplicationId
        }));
        Assert.That(applicationDetail.GetProperty("settings").GetProperty("Precision").GetDouble(), Is.EqualTo(1.5e-28));
        Assert.That(applicationDetail.GetProperty("screens")[0].GetProperty("name").GetString(), Is.EqualTo("Home"));

        var controlList = GetStructuredJson(await client.CallToolAsync("list_controls", new Dictionary<string, object?>
        {
            ["applicationId"] = application.ApplicationId,
            ["screenId"] = repository.HomeScreen.ScreenId
        }));
        Assert.That(controlList.GetProperty("items").GetArrayLength(), Is.EqualTo(1));

        var controlDetail = GetStructuredJson(await client.CallToolAsync("get_control", new Dictionary<string, object?>
        {
            ["applicationId"] = application.ApplicationId,
            ["controlId"] = "headless-control",
            ["version"] = "1.0"
        }));
        Assert.That(controlDetail.GetProperty("identity").GetProperty("Selector").GetString(), Is.EqualTo("#seed"));

        var savedControlCount = repository.Controls.Count;
        var addedControl = await client.CallToolAsync("add_control", new Dictionary<string, object?>
        {
            ["applicationId"] = application.ApplicationId,
            ["screenId"] = repository.HomeScreen.ScreenId,
            ["controlName"] = "New headless control",
            ["identity"] = new Dictionary<string, object?>
            {
                ["identityType"] = ApplicationTypeRegistry.GetTypeKey(typeof(HeadlessIdentity)),
                ["Selector"] = "[data-test=save]",
                ["Next"] = new Dictionary<string, object?>
                {
                    ["identityType"] = ApplicationTypeRegistry.GetTypeKey(typeof(HeadlessSecondaryIdentity)),
                    ["Selector"] = "child-selector",
                    ["ChildCode"] = "42"
                }
            }
        });
        Assert.That(addedControl.IsError, Is.Not.True);
        var addedControlResult = GetStructuredJson(addedControl);
        var addedControlId = addedControlResult.GetProperty("controlId").GetString();
        Assert.That(addedControlResult.GetProperty("applicationId").GetString(), Is.EqualTo(application.ApplicationId));
        Assert.That(addedControlResult.GetProperty("screenId").GetString(), Is.EqualTo(repository.HomeScreen.ScreenId));
        Assert.That(addedControlResult.GetProperty("version").GetString(), Is.EqualTo("1.0"));
        Assert.That(addedControlResult.GetProperty("explorerUpdated").ValueKind, Is.EqualTo(JsonValueKind.Null));
        Assert.That(repository.Controls.Count, Is.EqualTo(savedControlCount + 1));
        var addedControlReadback = await client.CallToolAsync("get_control", new Dictionary<string, object?>
        {
            ["applicationId"] = application.ApplicationId,
            ["controlId"] = addedControlId,
            ["version"] = "1.0"
        });
        Assert.That(GetStructuredJson(addedControlReadback).GetProperty("identity").GetProperty("Selector").GetString(),
            Is.EqualTo("[data-test=save]"));
        var addedIdentity = GetStructuredJson(addedControlReadback).GetProperty("identity");
        Assert.That(addedIdentity.GetProperty("Next").GetProperty("identityType").GetString(),
            Is.EqualTo(ApplicationTypeRegistry.GetTypeKey(typeof(HeadlessSecondaryIdentity))));
        Assert.That(addedIdentity.GetProperty("Next").GetProperty("Selector").GetString(), Is.EqualTo("child-selector"));
        Assert.That(addedIdentity.GetProperty("Next").GetProperty("ChildCode").GetString(), Is.EqualTo("42"));

        var controlCountBeforeRejectedIdentities = repository.Controls.Count;
        var rejectedIdentityInputs = new (string Name, Dictionary<string, object?> Identity, string ExpectedCode)[]
        {
            ("Missing kind", new Dictionary<string, object?> { ["Selector"] = "#missing-kind" }, "IdentityTypeRequired"),
            ("Unknown kind", new Dictionary<string, object?> { ["identityType"] = "another-plugin:Identity", ["Selector"] = "#unknown" }, "UnknownIdentityKind"),
            ("Null kind", new Dictionary<string, object?> { ["identityType"] = null, ["Selector"] = "#null" }, "InvalidControlIdentity"),
            ("Numeric kind", new Dictionary<string, object?> { ["identityType"] = 17, ["Selector"] = "#number" }, "InvalidControlIdentity"),
            ("Object kind", new Dictionary<string, object?> { ["identityType"] = new Dictionary<string, object?> { ["key"] = "value" }, ["Selector"] = "#object" }, "InvalidControlIdentity"),
            ("Invalid child regex", new Dictionary<string, object?>
            {
                ["identityType"] = ApplicationTypeRegistry.GetTypeKey(typeof(HeadlessIdentity)),
                ["Selector"] = "#root",
                ["Next"] = new Dictionary<string, object?>
                {
                    ["identityType"] = ApplicationTypeRegistry.GetTypeKey(typeof(HeadlessSecondaryIdentity)),
                    ["Selector"] = "#child",
                    ["ChildCode"] = "not-digits"
                }
            }, "InvalidControlIdentity"),
            ("Invalid identity values", new Dictionary<string, object?>
            {
                ["identityType"] = ApplicationTypeRegistry.GetTypeKey(typeof(HeadlessIdentity)),
                ["Selector"] = 17
            }, "InvalidControlIdentity")
        };
        foreach (var rejectedInput in rejectedIdentityInputs)
        {
            var rejectedControl = await client.CallToolAsync("add_control", new Dictionary<string, object?>
            {
                ["applicationId"] = application.ApplicationId,
                ["screenId"] = repository.HomeScreen.ScreenId,
                ["controlName"] = rejectedInput.Name,
                ["identity"] = rejectedInput.Identity
            });
            Assert.That(rejectedControl.IsError, Is.True, rejectedInput.Name);
            Assert.That(GetToolError(rejectedControl).GetProperty("code").GetString(), Is.EqualTo(rejectedInput.ExpectedCode),
                rejectedInput.Name);
            Assert.That(repository.Controls.Count, Is.EqualTo(controlCountBeforeRejectedIdentities), rejectedInput.Name);
        }

        var singleIdentityApplication = await client.CallToolAsync("create_application", new Dictionary<string, object?>
        {
            ["typeKey"] = ApplicationTypeRegistry.GetTypeKey(typeof(HeadlessSingleIdentityApplication)),
            ["applicationName"] = "Single identity application"
        });
        Assert.That(singleIdentityApplication.IsError, Is.Not.True);
        var singleIdentityResult = GetStructuredJson(singleIdentityApplication);
        var singleIdentityApplicationId = singleIdentityResult.GetProperty("applicationId").GetString()!;
        var singleIdentityScreenId = singleIdentityResult.GetProperty("homeScreenId").GetString()!;
        var implicitSingleIdentity = await client.CallToolAsync("add_control", new Dictionary<string, object?>
        {
            ["applicationId"] = singleIdentityApplicationId,
            ["screenId"] = singleIdentityScreenId,
            ["controlName"] = "Implicit single kind",
            ["identity"] = new Dictionary<string, object?> { ["Selector"] = "#implicit" }
        });
        Assert.That(implicitSingleIdentity.IsError, Is.Not.True);
        var singleIdentityControlId = GetStructuredJson(implicitSingleIdentity).GetProperty("controlId").GetString()!;
        var singleIdentityReadback = await client.CallToolAsync("get_control", new Dictionary<string, object?>
        {
            ["applicationId"] = singleIdentityApplicationId,
            ["controlId"] = singleIdentityControlId
        });
        Assert.That(GetStructuredJson(singleIdentityReadback).GetProperty("identity").GetProperty("identityType").GetString(),
            Is.EqualTo(ApplicationTypeRegistry.GetTypeKey(typeof(HeadlessIdentity))));

        var created = await client.CallToolAsync("create_application", new Dictionary<string, object?>
        {
            ["typeKey"] = ApplicationTypeRegistry.GetTypeKey(typeof(HeadlessApplication)),
            ["applicationName"] = "Created headlessly",
            ["settings"] = new Dictionary<string, object?> { ["Precision"] = 1.5e-28 }
        });
        Assert.That(created.IsError, Is.Not.True);
        var createdResult = GetStructuredJson(created);
        var createdId = createdResult.GetProperty("applicationId").GetString();
        Assert.That(createdId, Is.Not.Empty);
        Assert.That(createdResult.GetProperty("explorerUpdated").ValueKind, Is.EqualTo(JsonValueKind.Null));
        Assert.That(createdResult.GetProperty("settings").GetProperty("Precision").GetDouble(), Is.EqualTo(1.5e-28));

        var wrongOwnerScreenId = createdResult.GetProperty("homeScreenId").GetString();
        var controlCountBeforeWrongOwner = repository.Controls.Count;
        var wrongOwnerControl = await client.CallToolAsync("add_control", new Dictionary<string, object?>
        {
            ["applicationId"] = application.ApplicationId,
            ["screenId"] = wrongOwnerScreenId,
            ["controlName"] = "Wrong owner",
            ["identity"] = new Dictionary<string, object?> { ["Selector"] = "#wrong" }
        });
        Assert.That(wrongOwnerControl.IsError, Is.True);
        Assert.That(GetToolError(wrongOwnerControl).GetProperty("code").GetString(), Is.EqualTo("ScreenNotInApplication"));
        Assert.That(repository.Controls.Count, Is.EqualTo(controlCountBeforeWrongOwner));

        var createdReadback = GetStructuredJson(await client.CallToolAsync("get_application", new Dictionary<string, object?>
        {
            ["applicationId"] = createdId
        }));
        Assert.That(createdReadback.GetProperty("application").GetProperty("name").GetString(), Is.EqualTo("Created headlessly"));
        Assert.That(createdReadback.GetProperty("settings").GetProperty("Precision").GetDouble(), Is.EqualTo(1.5e-28));

        var revision = createdReadback.GetProperty("settingsRevision").GetString();
        var updated = await client.CallToolAsync("update_application", new Dictionary<string, object?>
        {
            ["applicationId"] = createdId,
            ["expectedRevision"] = revision,
            ["settingsPatch"] = new Dictionary<string, object?> { ["Precision"] = 1.5e-27 }
        });
        Assert.That(updated.IsError, Is.Not.True);
        var updateResult = GetStructuredJson(updated);
        Assert.That(updateResult.GetProperty("settingsRevision").GetString(), Is.Not.EqualTo(revision));
        Assert.That(updateResult.GetProperty("settings").GetProperty("Precision").GetDouble(), Is.EqualTo(1.5e-27));
        var staleUpdate = await client.CallToolAsync("update_application", new Dictionary<string, object?>
        {
            ["applicationId"] = createdId,
            ["expectedRevision"] = revision,
            ["applicationName"] = "Stale update"
        });
        Assert.That(staleUpdate.IsError, Is.True);
        Assert.That(GetToolError(staleUpdate).GetProperty("code").GetString(), Is.EqualTo("ApplicationRevisionConflict"));

        var missingApplication = await client.CallToolAsync("get_application", new Dictionary<string, object?>
        {
            ["applicationId"] = "not-installed"
        });
        Assert.That(missingApplication.IsError, Is.True);
        Assert.That(GetToolError(missingApplication).GetProperty("code").GetString(),
            Is.EqualTo(RepositoryQueryErrorCode.UnknownApplication.ToString()));

        var invalidVersion = await client.CallToolAsync("get_control", new Dictionary<string, object?>
        {
            ["applicationId"] = application.ApplicationId,
            ["controlId"] = "headless-control",
            ["version"] = "not-a-version"
        });
        Assert.That(invalidVersion.IsError, Is.True);
        Assert.That(GetToolError(invalidVersion).GetProperty("code").GetString(), Is.EqualTo("InvalidVersion"));

        await client.DisposeAsync();
        await endpoint.StopAsync();
        Assert.That(await CanConnectAsync(port), Is.False, "Stopping the host should release its loopback port.");
    }

    private static JsonElement GetStructuredJson(CallToolResult result)
    {
        Assert.That(result.StructuredContent.HasValue, Is.True);
        var text = result.Content.OfType<TextContentBlock>().Single().Text;
        using var document = JsonDocument.Parse(text);
        Assert.That(document.RootElement.GetRawText(), Is.EqualTo(result.StructuredContent!.Value.GetRawText()));
        return result.StructuredContent!.Value;
    }

    private static JsonElement GetTextJson(CallToolResult result)
    {
        var text = result.Content.OfType<TextContentBlock>().Single().Text;
        using var document = JsonDocument.Parse(text);
        return document.RootElement.Clone();
    }

    private static JsonElement GetToolError(CallToolResult result)
    {
        using var document = JsonDocument.Parse(result.Content.OfType<TextContentBlock>().Single().Text);
        return document.RootElement.Clone();
    }

    private static TestRepository CreateRepository()
    {
        var applicationObject = new HeadlessApplication { ApplicationName = "Seed application", Precision = 1.5e-28 };
        var description = new ApplicationDescription(applicationObject)
        {
            ApplicationType = applicationObject.GetType().Name,
            SupportedPlatforms = new[] { "HEADLESS" }
        };
        var homeScreen = new ApplicationScreen("Home");
        homeScreen.AvailableControls.Add("headless-control");
        description.Screens.Add(homeScreen);

        var control = new ControlDescription(new HeadlessIdentity
        {
            ApplicationId = description.ApplicationId,
            Selector = "#seed"
        })
        {
            ApplicationId = description.ApplicationId,
            ControlId = "headless-control",
            ControlName = "Seed control",
            GroupName = "Default",
            Version = new Version(1, 0)
        };
        var applications = new List<ApplicationDescription> { description };
        var controls = new List<ControlDescription> { control };
        var dataManager = Substitute.For<IApplicationDataManager>();
        dataManager.GetAllApplications().Returns(_ => applications.ToArray());
        dataManager.GetSavedApplication(Arg.Any<string>()).Returns(call => applications.FirstOrDefault(application =>
            !application.IsDeleted && string.Equals(application.ApplicationId, call.ArgAt<string>(0), StringComparison.Ordinal)));
        dataManager.AddApplicationAsync(Arg.Any<ApplicationDescription>()).Returns(call =>
        {
            applications.Add(call.Arg<ApplicationDescription>());
            return Task.CompletedTask;
        });
        dataManager.GetAllVersionsOfControl(Arg.Any<string>(), Arg.Any<string>()).Returns(call => controls
            .Where(saved => saved.ApplicationId == call.ArgAt<string>(0) && saved.ControlId == call.ArgAt<string>(1)).ToArray());

        var typeProvider = Substitute.For<ITypeProvider>();
        typeProvider.GetKnownTypes().Returns(new List<Type> { typeof(HeadlessApplication), typeof(HeadlessSingleIdentityApplication) });
        var registry = new ApplicationTypeRegistry(typeProvider);
        var schemas = new ApplicationSchemaService(registry);
        var queries = new ApplicationRepositoryQueryService(dataManager, registry, schemas);
        var creation = new ApplicationCreationService(registry, schemas, dataManager);
        dataManager.GetApplicationForReconciliationAsync(Arg.Any<string>()).Returns(call =>
            Task.FromResult(applications.SingleOrDefault(item => item.ApplicationId == call.Arg<string>())));
        dataManager.AddApplicationScreen(Arg.Any<ApplicationDescription>(), Arg.Any<ApplicationScreen>()).Returns(call =>
        {
            var application = applications.Single(item => item.ApplicationId == call.Arg<ApplicationDescription>().ApplicationId);
            application.Screens.Add(call.Arg<ApplicationScreen>());
            return Task.CompletedTask;
        });
        dataManager.AddControlToScreenAsync(Arg.Any<ControlDescription>(), Arg.Any<string>()).Returns(call =>
        {
            var savedControl = call.Arg<ControlDescription>();
            var application = applications.Single(item => item.ApplicationId == savedControl.ApplicationId);
            var screenId = call.ArgAt<string>(1);
            var screen = application.Screens.Single(item => item.ScreenId == screenId);
            if (!screen.AvailableControls.Contains(savedControl.ControlId))
                screen.AvailableControls.Add(savedControl.ControlId);
            controls.Add(savedControl);
            return Task.CompletedTask;
        });
        var coordinator = new ApplicationWriteCoordinator();
        var controlRegistration = new ApplicationControlRegistrationService(dataManager, coordinator);
        var screenCreation = new ApplicationScreenCreationService(dataManager, coordinator);
        dataManager.AddApplicationScreen(Arg.Any<ApplicationDescription>(),
            Arg.Is<ApplicationScreen>(screen => screen.ScreenName == "UnknownOutcome"))
            .Returns(_ => Task.FromException(new IOException("Synthetic persistence failure.")));
        dataManager.ReconcileApplicationScreenAddAsync(Arg.Any<string>(), Arg.Any<string>())
            .Returns(_ => Task.FromResult(new ApplicationScreenSaveReconciliation(
                ApplicationScreenSaveOutcome.Unknown, false, "Repository lookup unavailable.")));
        dataManager.UpdateApplicationAsync(Arg.Any<ApplicationDescription>()).Returns(call =>
        {
            var saved = call.Arg<ApplicationDescription>();
            applications[applications.FindIndex(item => item.ApplicationId == saved.ApplicationId)] = saved;
            return Task.CompletedTask;
        });
        var updates = new ApplicationUpdateService(dataManager, registry, schemas, new FixtureSerializer(), coordinator);
        return new TestRepository(registry, schemas, queries, creation, updates, screenCreation,
            controlRegistration, controls, description, homeScreen);
    }

    private static Task<McpEndpoint> StartEndpoint(McpEndpointOptions options, TestRepository repository) =>
        McpEndpoint.StartAsync(options,
            configureServices: services => services.AddApplicationMcpServices(repository.Registry,
                repository.SchemaService, repository.QueryService, repository.CreationService, repository.UpdateService,
                repository.ScreenCreationService, repository.ControlRegistrationService),
            configureAdditionalTools: serverBuilder => serverBuilder.AddApplicationMcpTools());

    private static int GetAvailablePort()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        return ((IPEndPoint)listener.LocalEndpoint).Port;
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

    private sealed record TestRepository(ApplicationTypeRegistry Registry, ApplicationSchemaService SchemaService,
        ApplicationRepositoryQueryService QueryService, ApplicationCreationService CreationService, ApplicationUpdateService UpdateService,
        ApplicationScreenCreationService ScreenCreationService, IApplicationControlRegistrationService ControlRegistrationService,
        List<ControlDescription> Controls,
        ApplicationDescription SeedApplication, ApplicationScreen HomeScreen);

    private sealed class FixtureSerializer : ISerializer
    {
        private readonly JsonSerializerSettings settings = new() { TypeNameHandling = TypeNameHandling.Auto };
        public string Serialize<T>(T model, List<Type>? knownTypes = null) => JsonConvert.SerializeObject(model, settings);
        public T DeserializeContent<T>(string content, List<Type>? knownTypes = null) where T : new() =>
            JsonConvert.DeserializeObject<T>(content, settings)!;
        public void Serialize<T>(string path, T model, List<Type>? knownTypes = null) => throw new NotSupportedException();
        public T Deserialize<T>(string path, List<Type>? knownTypes = null) where T : new() => throw new NotSupportedException();
    }
}

[DataContract]
[ControlIdentityType(typeof(HeadlessIdentity))]
[ControlIdentityType(typeof(HeadlessSecondaryIdentity))]
public sealed class HeadlessApplication : Pixel.Automation.Core.Application
{
    [DataMember]
    public double Precision { get; set; } = 1.5e-28;
}

[DataContract]
public sealed class HeadlessIdentity : ControlIdentity
{
    [DataMember]
    public string Selector { get; set; } = string.Empty;

    public override object Clone() => new HeadlessIdentity { Name = Name, Selector = Selector };
}

[DataContract]
public sealed class HeadlessSecondaryIdentity : ControlIdentity
{
    [DataMember]
    public string Selector { get; set; } = string.Empty;

    [DataMember]
    [RegularExpression("\\d+")]
    public string? ChildCode { get; set; }

    public override object Clone() => new HeadlessSecondaryIdentity { Name = Name, Selector = Selector, ChildCode = ChildCode };
}

[DataContract]
[ControlIdentityType(typeof(HeadlessIdentity))]
public sealed class HeadlessSingleIdentityApplication : Pixel.Automation.Core.Application
{
}
