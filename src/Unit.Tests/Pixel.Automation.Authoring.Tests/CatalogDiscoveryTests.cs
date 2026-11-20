using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using NUnit.Framework;
using Pixel.Automation.Authoring;

namespace Pixel.Automation.Authoring.Tests;

public sealed class CatalogDiscoveryTests
{
    [Test]
    public void WarmLargeInventoryParsesNoCapturesAndWritesNoCacheEntries()
    {
        var home = CreateWorkspace();
        try
        {
            var screenId = Guid.NewGuid().ToString();
            for (var appIndex = 0; appIndex < 24; appIndex++)
            {
                var appId = Guid.NewGuid().ToString();
                var controlIds = Enumerable.Range(0, 10).Select(_ => Guid.NewGuid().ToString()).ToArray();
                WriteApplication(home, appId, $"App {appIndex}", new()
                {
                    [screenId] = controlIds.ToList()
                });
                foreach (var controlId in controlIds) WriteCapture(home, appId, controlId, "1.0", "Button");
            }

            var cache = Path.Combine(home, "agent-temp", "catalog", "catalog-cache.json");
            var cold = CatalogDiscoveryService.Discover(home, Path.Combine(home, "Applications"), cache);
            var warm = CatalogDiscoveryService.Discover(home, Path.Combine(home, "Applications"), cache);
            Assert.That(cold.CaptureFilesEnumerated, Is.EqualTo(240));
            Assert.That(cold.CaptureFilesParsed, Is.EqualTo(240));
            Assert.That(cold.CacheFileWritten, Is.True);
            Assert.That(warm.CaptureFilesEnumerated, Is.EqualTo(240));
            Assert.That(warm.CaptureFilesParsed, Is.Zero);
            Assert.That(warm.ApplicationsParsed, Is.Zero);
            Assert.That(warm.CacheEntriesWritten, Is.Zero);
            Assert.That(warm.CacheFileWritten, Is.False);
            Assert.That(warm.Context.Controls, Has.Count.EqualTo(240));
            TestContext.Out.WriteLine($"large inventory cold: capturesEnumerated={cold.CaptureFilesEnumerated}, filesParsed={cold.ApplicationsParsed + cold.CaptureFilesParsed}, elapsedMs={cold.ElapsedMilliseconds}");
            TestContext.Out.WriteLine($"large inventory warm: capturesEnumerated={warm.CaptureFilesEnumerated}, filesParsed={warm.ApplicationsParsed + warm.CaptureFilesParsed}, elapsedMs={warm.ElapsedMilliseconds}, cacheEntriesWritten={warm.CacheEntriesWritten}");
        }
        finally { Directory.Delete(home, true); }
    }

    [Test]
    public void RefreshesCaptureLifecycleMetadataAndRecomputesScreenMembership()
    {
        var home = CreateWorkspace();
        try
        {
            var appId = Guid.NewGuid().ToString();
            var controlId = Guid.NewGuid().ToString();
            var screenA = Guid.NewGuid().ToString();
            var screenB = Guid.NewGuid().ToString();
            var cache = Path.Combine(home, "catalog", "catalog-cache.json");
            WriteApplication(home, appId, "Sample", new() { [screenA] = [controlId], [screenB] = [] });
            var capturePath = WriteCapture(home, appId, controlId, "1.0", "ButtonA");
            var first = CatalogDiscoveryService.Discover(home, Path.Combine(home, "Applications"), cache);
            Assert.That(first.Context.Controls.Single().ScreenId, Is.EqualTo(screenA));

            // App changes invalidate screen membership but reuse unchanged capture JSON.
            WriteApplication(home, appId, "Sample", new() { [screenA] = [], [screenB] = [controlId] });
            var moved = CatalogDiscoveryService.Discover(home, Path.Combine(home, "Applications"), cache);
            Assert.That(moved.ApplicationsParsed, Is.EqualTo(1));
            Assert.That(moved.CaptureFilesParsed, Is.Zero);
            Assert.That(moved.Context.Controls.Single().ScreenId, Is.EqualTo(screenB));

            // A metadata edit is reparsed when its path, size, or last-write time changes.
            var oldTime = File.GetLastWriteTimeUtc(capturePath);
            WriteCapture(home, appId, controlId, "1.0", "ButtonLongName");
            File.SetLastWriteTimeUtc(capturePath, oldTime.AddSeconds(3));
            var edited = CatalogDiscoveryService.Discover(home, Path.Combine(home, "Applications"), cache);
            Assert.That(edited.CaptureFilesParsed, Is.EqualTo(1));
            Assert.That(edited.Context.Controls.Single().Name, Is.EqualTo("ButtonLongName"));

            var addedId = Guid.NewGuid().ToString();
            WriteCapture(home, appId, addedId, "1.0", "Added");
            var added = CatalogDiscoveryService.Discover(home, Path.Combine(home, "Applications"), cache);
            Assert.That(added.CaptureFilesEnumerated, Is.EqualTo(2));
            Assert.That(added.CaptureFilesParsed, Is.EqualTo(1));
            Assert.That(added.Context.Controls.Select(control => control.Id), Does.Contain(addedId));

            File.Delete(capturePath);
            var deleted = CatalogDiscoveryService.Discover(home, Path.Combine(home, "Applications"), cache);
            Assert.That(deleted.Context.Controls.Select(control => control.Id), Is.EqualTo(new[] { addedId }));
            Assert.That(deleted.CaptureFilesParsed, Is.Zero);

            // Rename a capture using its new native ID and native path.
            var renamedId = Guid.NewGuid().ToString();
            WriteApplication(home, appId, "Sample", new() { [screenA] = [], [screenB] = [renamedId] });
            var addedPath = CapturePath(home, appId, addedId, "1.0");
            File.Delete(addedPath);
            WriteCapture(home, appId, renamedId, "1.0", "Renamed");
            var renamed = CatalogDiscoveryService.Discover(home, Path.Combine(home, "Applications"), cache);
            Assert.That(renamed.Context.Controls.Select(control => control.Id), Is.EqualTo(new[] { renamedId }));
            Assert.That(renamed.CaptureFilesParsed, Is.EqualTo(1));

            var softDeleted = WriteCapture(home, appId, renamedId, "1.0", "Renamed", deleted: true);
            var withoutDeletedCapture = CatalogDiscoveryService.Discover(home, Path.Combine(home, "Applications"), cache);
            Assert.That(withoutDeletedCapture.Context.Controls, Is.Empty);
            Assert.That(withoutDeletedCapture.CaptureFilesParsed, Is.EqualTo(1));
            File.Delete(softDeleted);

            WriteApplication(home, appId, "Sample", new() { [screenA] = [], [screenB] = [renamedId] }, deleted: true);
            var withoutDeletedApp = CatalogDiscoveryService.Discover(home, Path.Combine(home, "Applications"), cache);
            Assert.That(withoutDeletedApp.Context.Applications, Is.Empty);
            File.Delete(ApplicationPath(home, appId));
            var removedApp = CatalogDiscoveryService.Discover(home, Path.Combine(home, "Applications"), cache);
            Assert.That(removedApp.Context.Applications, Is.Empty);
            Assert.That(File.Exists(AppCachePath(cache, appId)), Is.True);
        }
        finally { Directory.Delete(home, true); }
    }

    [Test]
    public void ForcedRefreshReparsesSameSizeSameTimestampCapture()
    {
        var home = CreateWorkspace();
        try
        {
            var appId = Guid.NewGuid().ToString();
            var controlId = Guid.NewGuid().ToString();
            WriteApplication(home, appId, "Sample", new());
            var capture = WriteCapture(home, appId, controlId, "1.0", "NameA");
            var cache = Path.Combine(home, "catalog", "catalog-cache.json");
            CatalogDiscoveryService.Discover(home, Path.Combine(home, "Applications"), cache);
            var timestamp = File.GetLastWriteTimeUtc(capture);
            var fileSize = new FileInfo(capture).Length;
            WriteCapture(home, appId, controlId, "1.0", "NameB");
            Assert.That(new FileInfo(capture).Length, Is.EqualTo(fileSize));
            File.SetLastWriteTimeUtc(capture, timestamp);
            Assert.That(File.GetLastWriteTimeUtc(capture), Is.EqualTo(timestamp));

            var unchangedMetadata = CatalogDiscoveryService.Discover(home, Path.Combine(home, "Applications"), cache);
            Assert.That(unchangedMetadata.CaptureFilesParsed, Is.Zero);
            Assert.That(unchangedMetadata.Context.Controls.Single().Name, Is.EqualTo("NameA"));
            var forced = CatalogDiscoveryService.Discover(home, Path.Combine(home, "Applications"), cache, forceRefresh: true);
            Assert.That(forced.CaptureFilesParsed, Is.EqualTo(1));
            Assert.That(forced.Context.Controls.Single().Name, Is.EqualTo("NameB"));
        }
        finally { Directory.Delete(home, true); }
    }

    [Test]
    public void ScopedCliRefreshLeavesOtherAppCacheUntouchedAndContextCanResolveBothAfterRelocation()
    {
        var home = CreateWorkspace();
        var relocated = home + "-moved";
        try
        {
            var appA = Guid.NewGuid().ToString();
            var appB = Guid.NewGuid().ToString();
            var controlA = Guid.NewGuid().ToString();
            var controlB = Guid.NewGuid().ToString();
            WriteApplication(home, appA, "A", new());
            WriteApplication(home, appB, "B", new());
            var captureA = WriteCapture(home, appA, controlA, "1.0", "A1");
            WriteCapture(home, appB, controlB, "1.0", "B1");
            var catalog = Path.Combine(home, "agent-temp", "catalog");
            var cold = RunCli("catalog", ["--pixel-home", home, "--applications", Path.Combine(home, "Applications"), "--out", catalog]);
            Assert.That(cold.ExitCode, Is.Zero, cold.Output);
            Assert.That(cold.Output, Does.Contain("captureFilesEnumerated=2").And.Contain("captures=2"));
            var contextPath = Path.Combine(catalog, "context.json");
            var cachePath = Path.Combine(catalog, "catalog-cache.json");
            var initialContextTime = File.GetLastWriteTimeUtc(contextPath);
            var warm = RunCli("catalog", ["--pixel-home", home, "--applications", Path.Combine(home, "Applications"), "--out", catalog]);
            Assert.That(warm.ExitCode, Is.Zero, warm.Output);
            Assert.That(warm.Output, Does.Contain("captureFilesEnumerated=2").And.Contain("filesParsed=0")
                .And.Contain("cacheEntriesWritten=0").And.Contain("contextWritten=False"));
            Assert.That(File.GetLastWriteTimeUtc(contextPath), Is.EqualTo(initialContextTime));

            var appCacheB = AppCachePath(cachePath, appB);
            var beforeB = File.ReadAllBytes(appCacheB);
            var unreadableB = Encoding.UTF8.GetBytes("invalid cache; scoped A refresh must not open this file");
            File.WriteAllBytes(appCacheB, unreadableB);
            var oldTime = File.GetLastWriteTimeUtc(captureA);
            WriteCapture(home, appA, controlA, "1.0", "A1-edited");
            File.SetLastWriteTimeUtc(captureA, oldTime.AddSeconds(3));
            var scoped = RunCli("catalog", ["--pixel-home", home, "--applications", Path.Combine(home, "Applications"),
                "--out", catalog, "--application-ids", appA, "--force-refresh", "true"]);
            Assert.That(scoped.ExitCode, Is.Zero, scoped.Output);
            Assert.That(scoped.Output, Does.Contain("captureFilesEnumerated=1").And.Contain("captures=1"));
            var scopedContext = SpecJson.Read<AuthoringContext>(contextPath);
            Assert.That(scopedContext.Applications.Select(app => app.Id), Is.EqualTo(new[] { appA }));
            Assert.That(File.ReadAllBytes(appCacheB), Is.EqualTo(unreadableB), "A scoped refresh must neither read nor rewrite the unselected app's metadata.");
            File.WriteAllBytes(appCacheB, beforeB);

            var both = RunCli("catalog", ["--pixel-home", home, "--applications", Path.Combine(home, "Applications"),
                "--out", catalog, "--application-ids", appA + "," + appB]);
            Assert.That(both.ExitCode, Is.Zero, both.Output);
            var bothContext = SpecJson.Read<AuthoringContext>(contextPath);
            Assert.That(bothContext.Applications.Select(app => app.Id), Is.EquivalentTo(new[] { appA, appB }));
            Assert.That(bothContext.Controls.Single(control => control.ApplicationId == appA).File, Does.Contain(home));
            Assert.That(File.ReadAllText(AppCachePath(cachePath, appA)), Does.Not.Contain(home), "The on-disk cache stores paths relative to PixelHome.");

            Directory.Move(home, relocated);
            var relocatedCatalog = Path.Combine(relocated, "agent-temp", "catalog");
            var relocatedRun = RunCli("catalog", ["--pixel-home", relocated, "--applications", Path.Combine(relocated, "Applications"),
                "--out", relocatedCatalog, "--application-ids", appA + "," + appB]);
            Assert.That(relocatedRun.ExitCode, Is.Zero, relocatedRun.Output);
            Assert.That(relocatedRun.Output, Does.Contain("filesParsed=0").And.Contain("contextWritten=True"));
            var relocatedContext = SpecJson.Read<AuthoringContext>(Path.Combine(relocatedCatalog, "context.json"));
            Assert.That(relocatedContext.Controls.Select(control => control.File), Has.All.Contains(relocated));
        }
        finally
        {
            if (Directory.Exists(home)) Directory.Delete(home, true);
            if (Directory.Exists(relocated)) Directory.Delete(relocated, true);
        }
    }

    [Test]
    public void CacheRejectsUnsupportedFormatAndDifferentInventory()
    {
        var home = CreateWorkspace();
        try
        {
            var cache = Path.Combine(home, "catalog", "catalog-cache.json");
            Directory.CreateDirectory(Path.GetDirectoryName(cache)!);
            File.WriteAllText(cache, """{"formatVersion":99,"applicationsDirectory":"Applications"}""");
            var versionError = Assert.Throws<AuthoringException>(() =>
                CatalogDiscoveryService.Discover(home, Path.Combine(home, "Applications"), cache));
            Assert.That(versionError!.Diagnostic.Code, Is.EqualTo("CATALOG_CACHE_VERSION"));

            File.WriteAllText(cache, """{"formatVersion":1,"applicationsDirectory":"OldInventory"}""");
            var inventoryError = Assert.Throws<AuthoringException>(() =>
                CatalogDiscoveryService.Discover(home, Path.Combine(home, "Applications"), cache));
            Assert.That(inventoryError!.Diagnostic.Code, Is.EqualTo("CATALOG_CACHE_INVENTORY_MISMATCH"));
        }
        finally { Directory.Delete(home, true); }
    }

    [Test]
    public void ScopedIdsAreValidatedBeforePathConstructionAndMetadataMismatchCannotPublishContext()
    {
        var home = CreateWorkspace();
        try
        {
            var appId = Guid.NewGuid().ToString("D");
            var impostorId = Guid.NewGuid().ToString("D");
            WriteApplication(home, appId, "Sample", new());
            var catalog = Path.Combine(home, "agent-temp", "catalog");
            var invalid = RunCli("catalog", ["--pixel-home", home, "--applications", Path.Combine(home, "Applications"),
                "--out", catalog, "--application-ids", "..\\outside"]);
            Assert.That(invalid.ExitCode, Is.Not.Zero);
            Assert.That(invalid.Output, Does.Contain("CATALOG_SCOPE_INVALID"));
            Assert.That(Directory.Exists(Path.Combine(home, "outside")), Is.False);

            var nativePath = ApplicationPath(home, appId);
            var nativeJson = JsonNode.Parse(File.ReadAllText(nativePath))!.AsObject();
            nativeJson["ApplicationDetails"]!["ApplicationId"] = impostorId;
            File.WriteAllText(nativePath, nativeJson.ToJsonString());
            var mismatch = RunCli("catalog", ["--pixel-home", home, "--applications", Path.Combine(home, "Applications"),
                "--out", catalog, "--application-ids", appId]);
            Assert.That(mismatch.ExitCode, Is.Not.Zero);
            Assert.That(mismatch.Output, Does.Contain("CATALOG_APPLICATION_ID_MISMATCH"));
            Assert.That(File.Exists(Path.Combine(catalog, "context.json")), Is.False,
                "A native filename/metadata mismatch must not publish a context.");
        }
        finally { Directory.Delete(home, true); }
    }

    [Test]
    public void ExplicitMultiAppScopeRejectsDeletedApplicationAndPreservesPublishedContext()
    {
        var home = CreateWorkspace();
        try
        {
            var appA = Guid.NewGuid().ToString("D");
            var deletedApp = Guid.NewGuid().ToString("D");
            WriteApplication(home, appA, "Available", new());
            WriteApplication(home, deletedApp, "Deleted", new(), deleted: true);
            var catalog = Path.Combine(home, "agent-temp", "catalog");
            var full = RunCli("catalog", ["--pixel-home", home, "--applications", Path.Combine(home, "Applications"), "--out", catalog]);
            Assert.That(full.ExitCode, Is.Zero, full.Output);
            var contextPath = Path.Combine(catalog, "context.json");
            var originalContext = File.ReadAllBytes(contextPath);
            Assert.That(SpecJson.Read<AuthoringContext>(contextPath).Applications.Select(item => item.Id), Is.EqualTo(new[] { appA }),
                "Full inventory discovery continues to omit deleted applications.");

            var scoped = RunCli("catalog", ["--pixel-home", home, "--applications", Path.Combine(home, "Applications"),
                "--out", catalog, "--application-ids", appA + "," + deletedApp]);
            Assert.That(scoped.ExitCode, Is.Not.Zero);
            Assert.That(scoped.Output, Does.Contain("CATALOG_APPLICATION_UNAVAILABLE").And.Contain(deletedApp).And.Contain("soft-deleted"));
            Assert.That(File.ReadAllBytes(contextPath), Is.EqualTo(originalContext), "Failed scope must preserve the previous context byte-for-byte.");
        }
        finally { Directory.Delete(home, true); }
    }

    [Test]
    public void CatalogCliRejectsLinkedPerApplicationCacheDirectoryBeforeWriting()
    {
        var home = CreateWorkspace();
        var junction = Path.Combine(home, "agent-temp", "catalog", "catalog-cache-apps");
        try
        {
            var appId = Guid.NewGuid().ToString("D");
            WriteApplication(home, appId, "Sample", new());
            var catalog = Path.GetDirectoryName(junction)!;
            Directory.CreateDirectory(catalog);
            var target = Path.Combine(home, "external-cache-target");
            Directory.CreateDirectory(target);
            using var create = Process.Start(new ProcessStartInfo("cmd.exe", $"/c mklink /J \"{junction}\" \"{target}\"")
                { UseShellExecute = false, CreateNoWindow = true })!;
            create.WaitForExit();
            Assert.That(create.ExitCode, Is.Zero, "The test requires a local NTFS junction.");

            var result = RunCli("catalog", ["--pixel-home", home, "--applications", Path.Combine(home, "Applications"),
                "--out", catalog, "--application-ids", appId]);
            Assert.That(result.ExitCode, Is.Not.Zero);
            Assert.That(result.Output, Does.Contain("CATALOG_OUTPUT_LINK_NOT_ALLOWED"));
            Assert.That(Directory.GetFiles(target), Is.Empty, "The redirected cache target must not receive application metadata.");
            Assert.That(File.Exists(Path.Combine(catalog, "context.json")), Is.False);
        }
        finally
        {
            if (Directory.Exists(junction)) Directory.Delete(junction);
            if (Directory.Exists(home)) Directory.Delete(home, true);
        }
    }

    private static string CreateWorkspace()
    {
        var home = Path.Combine(Path.GetTempPath(), "pixel-catalog-cache-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(home, "Applications"));
        File.WriteAllText(Path.Combine(home, "appsettings.json"), """{"applicationSettings":{"applicationDirectory":"Applications"}}""");
        return home;
    }

    private static string ApplicationPath(string home, string id) =>
        Path.Combine(home, "Applications", id, id + ".app");

    private static string CapturePath(string home, string appId, string controlId, string version) =>
        Path.Combine(home, "Applications", appId, "Controls", controlId, version, controlId + ".dat");

    private static string AppCachePath(string manifest, string appId) =>
        Path.Combine(Path.GetDirectoryName(manifest)!, "catalog-cache-apps", appId + ".json");

    private static void WriteApplication(string home, string id, string name,
        Dictionary<string, List<string>> screenControls, bool deleted = false)
    {
        var screens = new JsonArray();
        foreach (var (screenId, controls) in screenControls)
            screens.Add(new JsonObject
            {
                ["ScreenName"] = "Screen " + screenId,
                ["ScreenId"] = screenId,
                ["AvailableControls"] = new JsonArray(controls.Select(controlId => (JsonNode?)JsonValue.Create(controlId)).ToArray())
            });
        var root = new JsonObject
        {
            ["IsDeleted"] = deleted,
            ["ApplicationDetails"] = new JsonObject
            {
                ["$type"] = "Pixel.Automation.Web.Playwright.Components.WebApplication, Pixel.Automation.Web.Playwright.Components",
                ["ApplicationId"] = id,
                ["ApplicationName"] = name
            },
            ["Screens"] = screens
        };
        var path = ApplicationPath(home, id);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, root.ToJsonString());
    }

    private static string WriteCapture(string home, string appId, string controlId, string version, string name, bool deleted = false)
    {
        var path = CapturePath(home, appId, controlId, version);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var root = new JsonObject
        {
            ["IsDeleted"] = deleted,
            ["ControlId"] = controlId,
            ["Version"] = version,
            ["ControlName"] = name,
            ["ControlDetails"] = new JsonObject { ["$type"] = "Pixel.Test.ControlDetails, Pixel.Test" }
        };
        File.WriteAllText(path, root.ToJsonString());
        return path;
    }

    private static (int ExitCode, string Output) RunCli(string command, IEnumerable<string> arguments)
    {
        var start = new ProcessStartInfo("dotnet")
        {
            RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false
        };
        start.ArgumentList.Add(Path.Combine(AppContext.BaseDirectory, "Pixel.Automation.Authoring.Cli.dll"));
        start.ArgumentList.Add(command);
        foreach (var argument in arguments) start.ArgumentList.Add(argument);
        using var process = Process.Start(start)!;
        var stdout = process.StandardOutput.ReadToEndAsync();
        var stderr = process.StandardError.ReadToEndAsync();
        if (!process.WaitForExit(30_000))
        {
            process.Kill(entireProcessTree: true);
            Assert.Fail("The authoring CLI did not exit within 30 seconds.");
        }
        Task.WaitAll(stdout, stderr);
        return (process.ExitCode, stdout.Result + stderr.Result);
    }
}
