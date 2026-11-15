using NUnit.Framework;
using Pixel.Automation.Authoring;
using Pixel.Automation.Core.Models;
using Pixel.Automation.RunTime.Serialization;
using Pixel.Automation.Web.Playwright.Components;
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace Pixel.Automation.Authoring.Tests;

[TestFixture]
public sealed class ApplicationAuthoringTests
{
    private string _root = null!;
    private ApplicationAuthoringService _service = null!;
    [SetUp] public void SetUp() { _root = Path.Combine(Path.GetTempPath(), "pixel-app-authoring-" + Guid.NewGuid().ToString("N")); _service = new(_root); }
    [TearDown] public void TearDown() { if (Directory.Exists(_root)) Directory.Delete(_root, true); }
    private static ApplicationEnsureRequest Request(string url = "https://billing.test") => new("billing-portal", "playwright", "Billing Portal", url, "Chrome", ["Invoices", "Admin"]);

    [Test] public void EnsureWritesNativeAppAndNamedScreensAndReusesIds()
    {
        var first = _service.Ensure(Request()); var second = _service.Ensure(Request());
        Assert.That(first.Created, Is.True); Assert.That(second.Created, Is.False);
        Assert.That(second.ApplicationId, Is.EqualTo(first.ApplicationId)); Assert.That(second.Screens, Is.EqualTo(first.Screens));
        var saved = new JsonSerializer().Deserialize<ApplicationDescription>(first.ApplicationFile);
        Assert.That(saved.ApplicationDetails, Is.TypeOf<WebApplication>());
        Assert.That(saved.Screens.Select(s => s.ScreenName), Is.EqualTo(new[] { "Invoices", "Admin" }));
        Assert.That(ApplicationAuthoringService.ResolveNativeId(_root, "billing-portal"), Is.EqualTo(first.ApplicationId));
    }

    [Test] public void EnsureRejectsPluginAndLaunchConflicts()
    {
        _service.Ensure(Request());
        Assert.Throws<AuthoringException>(() => _service.Ensure(Request("https://other.test")));
        Assert.Throws<AuthoringException>(() => _service.Ensure(Request() with { Plugin = "uia" }));
        Assert.Throws<AuthoringException>(() => _service.Ensure(Request() with { Browser = "999" }));
        Assert.Throws<AuthoringException>(() => _service.Ensure(Request("https://billing.test/#different")));
    }

    [TestCase("path", "https://billing.test/Invoices", "https://billing.test/invoices")]
    [TestCase("query", "https://billing.test/Invoices?tab=One", "https://billing.test/Invoices?tab=one")]
    [TestCase("fragment", "https://billing.test/Invoices#One", "https://billing.test/Invoices#one")]
    public void EnsureRejectsCaseOnlyUrlChangesWithoutChangingNativeApplication(string component, string originalUrl, string changedUrl)
    {
        var first = _service.Ensure(Request(originalUrl));
        var before = File.ReadAllBytes(first.ApplicationFile);
        var error = Assert.Throws<AuthoringException>(() => _service.Ensure(Request(changedUrl)));
        Assert.That(error!.Diagnostic.Code, Is.EqualTo("APPLICATION_CONFLICT"), component);
        Assert.That(File.ReadAllBytes(first.ApplicationFile), Is.EqualTo(before), component);
    }

    [Test] public void EnsureAddsNewScreensWithoutChangingExistingIds()
    {
        var first = _service.Ensure(Request()); var updated = _service.Ensure(Request() with { Screens = ["Invoices", "Payments"] });
        Assert.That(updated.ApplicationId, Is.EqualTo(first.ApplicationId));
        Assert.That(updated.Screens["Invoices"], Is.EqualTo(first.Screens["Invoices"]));
        Assert.That(updated.Screens.ContainsKey("Payments"), Is.True);
    }

    [Test] public void EscapingRegistryIdIsRejectedWithoutChangingExternalApplication()
    {
        var application = _service.Ensure(Request());
        var outside = Path.Combine(Path.GetTempPath(), "pixel-external-" + Guid.NewGuid().ToString("N"));
        var externalApp = outside + ".app";
        try
        {
            File.Copy(application.ApplicationFile, externalApp);
            var before = File.ReadAllBytes(externalApp);
            File.WriteAllText(Path.Combine(_root, ".authoring-aliases.json"), System.Text.Json.JsonSerializer.Serialize(new Dictionary<string, string> { [application.Alias] = outside }));
            var inventoryBefore = Snapshot(_root);
            var error = Assert.Throws<AuthoringException>(() => _service.Ensure(Request() with { Screens = ["Injected"] }));
            Assert.That(error!.Diagnostic.Code, Is.EqualTo("APPLICATION_REGISTRY_INVALID"));
            Assert.That(Snapshot(_root), Is.EqualTo(inventoryBefore));
            Assert.That(File.ReadAllBytes(externalApp), Is.EqualTo(before));
        }
        finally { if (File.Exists(externalApp)) File.Delete(externalApp); }
    }

    [Test]
    public void ApplicationEnsureCliUsesRuntimeInventoryWithJsonCommentsAndTrailingComma()
    {
        var workspace = Path.Combine(Path.GetTempPath(), "pixel-cli-runtime-apps-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(workspace);
        try
        {
            File.WriteAllText(Path.Combine(workspace, "appsettings.json"), """
                {
                  // Runtime inventory override
                  "applicationSettings": { "applicationDirectory": "RuntimeApps", },
                }
                """);
            var runtimeApps = Path.Combine(workspace, "RuntimeApps");
            var success = RunEnsureCli(workspace, runtimeApps, "cli-portal");
            Assert.That(success.ExitCode, Is.Zero, success.Output);
            Assert.That(Directory.GetFiles(runtimeApps, "*.app", SearchOption.AllDirectories), Has.Length.EqualTo(1));

            var defaultApps = Path.Combine(workspace, "Applications");
            var rejected = RunEnsureCli(workspace, defaultApps, "cli-other");
            Assert.That(rejected.ExitCode, Is.EqualTo(2), rejected.Output);
            Assert.That(rejected.Output, Does.Contain("RUNTIME_INVENTORY_PATH"));
            Assert.That(Directory.Exists(defaultApps), Is.False);
        }
        finally { if (Directory.Exists(workspace)) Directory.Delete(workspace, true); }
    }

    [Test]
    public void CliBindingsResolveWorkspaceAliasAndNativeIdAndRejectConflictWithoutWrites()
    {
        var workspace = Path.Combine(Path.GetTempPath(), "pixel-cli-binding-" + Guid.NewGuid().ToString("N"));
        var applications = Path.Combine(workspace, "Applications");
        Directory.CreateDirectory(applications);
        File.WriteAllText(Path.Combine(workspace, "appsettings.json"), "{}");
        try
        {
            const string stagingUrl = "https://billing.test";
            var registry = Path.Combine(applications, ".authoring-aliases.json");
            var workspaceKey = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(workspace)))[..16];
            var cache = Path.Combine(Path.GetTempPath(), "PixelAutomation", "Authoring", workspaceKey, ".authoring-aliases.json");

            string[] Args(string alias, string[] selectors, string url = stagingUrl,
                string name = "CLI Portal", string plugin = "playwright", string screens = "Home", string? output = null) =>
                ["application-ensure", "--pixel-home", workspace, "--applications", applications,
                 "--alias", alias, "--plugin", plugin, "--name", name, "--url", url, "--browser", "Chrome",
                 "--screens", screens, "--out", output ?? Path.Combine(workspace, alias + ".json"), .. selectors];

            ApplicationEnsureResult ReadResult(string alias) =>
                SpecJson.Read<ApplicationEnsureResult>(Path.Combine(workspace, alias + ".json"));

            void AssertSuccess(string[] args)
            {
                var result = RunCli(workspace, args);
                Assert.That(result.ExitCode, Is.Zero, result.Output);
            }

            string AssertRejected(string expectedCode, string[] args)
            {
                var before = Snapshot(applications);
                var result = RunCli(workspace, args);
                Assert.That(result.ExitCode, Is.EqualTo(2), result.Output);
                using var diagnostic = System.Text.Json.JsonDocument.Parse(result.Output);
                Assert.That(diagnostic.RootElement.GetProperty("code").GetString(), Is.EqualTo(expectedCode));
                Assert.That(Snapshot(applications), Is.EqualTo(before));
                return diagnostic.RootElement.GetProperty("message").GetString()!;
            }

            void AssertSameIds(string alias, ApplicationEnsureResult original)
            {
                var result = ReadResult(alias);
                Assert.That(result.Alias, Is.EqualTo(alias));
                Assert.That(result.Created, Is.False);
                Assert.That(result.ApplicationId, Is.EqualTo(original.ApplicationId));
                Assert.That(result.Screens["Home"], Is.EqualTo(original.Screens["Home"]));
            }

            AssertSuccess(Args("billing-staging", []));
            var staging = ReadResult("billing-staging");
            Assert.That(File.Exists(registry), Is.False);
            Assert.That(File.Exists(cache), Is.True);
            AssertSuccess(Args("billing-portal", ["--workspace-alias", "billing-staging", "--native-application-id", staging.ApplicationId]));
            AssertSameIds("billing-portal", staging);

            AssertSuccess(Args("billing-qa", [], url: "https://qa.test", name: "QA Portal"));
            var qa = ReadResult("billing-qa");
            AssertRejected("APPLICATION_BINDING_CONFLICT",
                Args("billing-conflict", ["--workspace-alias", "billing-staging", "--native-application-id", qa.ApplicationId]));
            AssertRejected("APPLICATION_BINDING",
                Args("alias-as-native-id", ["--native-application-id", "billing-staging"]));

            var nativeSelector = new[] { "--native-application-id", staging.ApplicationId };
            AssertRejected("APPLICATION_CONFLICT", Args("billing-bad-launch", nativeSelector, url: "https://different.test"));
            AssertRejected("APPLICATION_PLUGIN", Args("billing-bad-plugin", nativeSelector, plugin: "uia"));
            AssertRejected("APPLICATION_SCREENS", Args("billing-bad-screens", nativeSelector, screens: "Home,Home"));

            File.Delete(cache);
            var staleId = Guid.NewGuid().ToString();
            File.WriteAllText(registry, System.Text.Json.JsonSerializer.Serialize(new Dictionary<string, string> { ["stale"] = staleId }));
            var staleMessage = AssertRejected("APPLICATION_BINDING", Args("stale-lookup", ["--workspace-alias", "stale"]));
            Assert.That(staleMessage, Does.Contain("'stale'").And.Contain(staleId + ".app"));

            File.Delete(registry);
            Assert.That(File.Exists(registry), Is.False);
            AssertSuccess(Args("billing-by-name", []));
            AssertSameIds("billing-by-name", staging);
            File.Delete(cache);
            AssertSuccess(Args("billing-native", nativeSelector));
            AssertSameIds("billing-native", staging);

            var nativeFileBefore = Snapshot(applications);
            AssertRejected("REPORT_DESTINATION_INVALID", Args("out-to-native", nativeSelector,
                output: staging.ApplicationFile));
            Assert.That(Snapshot(applications), Is.EqualTo(nativeFileBefore));
            AssertRejected("REPORT_DESTINATION_INVALID", Args("out-to-registry", [],
                output: registry));
            Assert.That(Snapshot(applications), Is.EqualTo(nativeFileBefore));
            AssertRejected("REPORT_DESTINATION_INVALID", Args("out-to-directory", nativeSelector,
                screens: "Home,Invoices", output: workspace));
            Assert.That(Snapshot(applications), Is.EqualTo(nativeFileBefore));

            var parentFile = Path.Combine(workspace, "report-parent-file");
            File.WriteAllText(parentFile, "sentinel");
            AssertRejected("REPORT_DESTINATION_INVALID", Args("out-parent-file", nativeSelector,
                screens: "Home,Invoices", output: Path.Combine(parentFile, "report.json")));
            Assert.That(Snapshot(applications), Is.EqualTo(nativeFileBefore));

            var nestedParentPath = Path.Combine(parentFile, "nested", "deeper", "report.json");
            var parentHash = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(parentFile)));
            AssertRejected("REPORT_DESTINATION_INVALID", Args("out-nested-parent-file", nativeSelector,
                screens: "Home,Invoices", output: nestedParentPath));
            Assert.That(Snapshot(applications), Is.EqualTo(nativeFileBefore));
            Assert.That(Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(parentFile))), Is.EqualTo(parentHash));

            var settingsFile = Path.Combine(workspace, "appsettings.json");
            File.WriteAllText(settingsFile, "{}");
            var settingsHash = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(settingsFile)));
            foreach (var (alias, path) in new[]
            {
                ("out-device-app", @"\\?\" + staging.ApplicationFile),
                ("out-device-settings", @"\\?\" + settingsFile),
                ("out-settings-stream", settingsFile + "::$DATA")
            })
            {
                AssertRejected("REPORT_DESTINATION_INVALID", Args(alias, nativeSelector,
                    screens: "Home,Invoices", output: path));
                Assert.That(Snapshot(applications), Is.EqualTo(nativeFileBefore));
                Assert.That(Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(settingsFile))), Is.EqualTo(settingsHash));
            }

            var extendedRoots = Args("out-extended-roots", nativeSelector,
                screens: "Home,Invoices", output: settingsFile);
            extendedRoots[2] = @"\\?\" + workspace;
            extendedRoots[4] = @"\\?\" + applications;
            AssertRejected("REPORT_DESTINATION_INVALID", extendedRoots);
            Assert.That(Snapshot(applications), Is.EqualTo(nativeFileBefore));
            Assert.That(Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(settingsFile))), Is.EqualTo(settingsHash));

            var hardLinkReport = Path.Combine(workspace, "hard-linked-report.json");
            Assert.That(CreateHardLink(hardLinkReport, staging.ApplicationFile, IntPtr.Zero), Is.True,
                $"Could not create the hard-link regression fixture (Win32 {Marshal.GetLastWin32Error()}).");
            AssertRejected("REPORT_DESTINATION_INVALID", Args("out-hardlink", nativeSelector,
                screens: "Home,Invoices", output: hardLinkReport));
            Assert.That(Snapshot(applications), Is.EqualTo(nativeFileBefore));

            var reportInNewDirectory = Path.Combine(workspace, "new-reports", "normal.json");
            AssertSuccess(Args("out-normal-report", nativeSelector, output: reportInNewDirectory));
            Assert.That(File.Exists(reportInNewDirectory), Is.True);
            File.Delete(cache);
        }
        finally { if (Directory.Exists(workspace)) Directory.Delete(workspace, true); }
    }

    private static (int ExitCode, string Output) RunCli(string workspace, IEnumerable<string> args)
    {
        var start = new ProcessStartInfo("dotnet")
        {
            WorkingDirectory = workspace,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false
        };
        start.ArgumentList.Add(Path.Combine(AppContext.BaseDirectory, "Pixel.Automation.Authoring.Cli.dll"));
        foreach (var arg in args) start.ArgumentList.Add(arg);
        using var process = Process.Start(start)!;
        var stdoutTask = process.StandardOutput.ReadToEndAsync();
        var stderrTask = process.StandardError.ReadToEndAsync();
        if (!process.WaitForExit(30_000))
        {
            process.Kill(entireProcessTree: true);
            Assert.Fail("The authoring CLI did not exit within 30 seconds.");
        }
        Task.WaitAll(stdoutTask, stderrTask);
        return (process.ExitCode, stdoutTask.Result + stderrTask.Result);
    }

    private static (int ExitCode, string Output) RunEnsureCli(string workspace, string applications, string alias)
        => RunCli(workspace, ["application-ensure", "--pixel-home", workspace, "--applications", applications,
            "--alias", alias, "--plugin", "playwright", "--name", "CLI Portal", "--url", "https://billing.test",
            "--browser", "Chrome", "--screens", "Home", "--out", Path.Combine(workspace, alias + ".json")]);

    private static string[] Snapshot(string directory) => Directory.Exists(directory)
        ? Directory.GetFiles(directory, "*", SearchOption.AllDirectories).OrderBy(p => p, StringComparer.OrdinalIgnoreCase).Select(p => Path.GetRelativePath(directory, p) + ":" + Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(p)))).ToArray()
        : [];

    [DllImport("kernel32.dll", EntryPoint = "CreateHardLinkW", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CreateHardLink(string newFileName, string existingFileName, IntPtr securityAttributes);

    [Test] public void RegistryNativeIdMismatchIsRejectedBeforeScreenWrite()
    {
        var application = _service.Ensure(Request());
        var json = File.ReadAllText(application.ApplicationFile);
        File.WriteAllText(application.ApplicationFile, json.Replace(application.ApplicationId, Guid.NewGuid().ToString()));
        var before = File.ReadAllBytes(application.ApplicationFile);
        Assert.Throws<AuthoringException>(() => _service.Ensure(Request() with { Screens = ["Late"] }));
        Assert.That(File.ReadAllBytes(application.ApplicationFile), Is.EqualTo(before));
    }
}
