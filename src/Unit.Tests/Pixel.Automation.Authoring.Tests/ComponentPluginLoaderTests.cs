using System.Runtime.Loader;
using NUnit.Framework;
using Pixel.Automation.Authoring;
using Pixel.Automation.Core;
using Pixel.Automation.Core.Components.Decisions;

namespace Pixel.Automation.Authoring.Tests;

[TestFixture]
public sealed class ComponentPluginLoaderTests
{
    [Test]
    public void LoadsAllowlistedActorsAndCloudDependenciesFromDisposablePixelHome()
    {
        var checkout = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", ".."));
        var sourceHome = Path.Combine(checkout, ".builds", "Debug", "Designer", "net10.0-windows");
        Assert.That(File.Exists(Path.Combine(sourceHome, "Plugins.json")), Is.True,
            $"Expected the built Designer installation at '{sourceHome}'.");
        var scratch = Path.Combine(checkout, ".builds", "plugin-loader-" + Guid.NewGuid().ToString("N"));
        var home = Path.Combine(scratch, "Pixel Designer With Spaces");
        try
        {
            Directory.CreateDirectory(Path.Combine(home, "Plugins"));
            Directory.CreateDirectory(Path.Combine(home, "Applications"));
            File.Copy(Path.Combine(sourceHome, "Plugins.json"), Path.Combine(home, "Plugins.json"));
            CopyRootDependencies(sourceHome, home);
            File.WriteAllText(Path.Combine(home, "appsettings.json"), "{\"applicationSettings\":{\"applicationDirectory\":\"Applications\"}}");
            foreach (var plugin in ComponentPluginLoader.SupportedPlugins)
                CopyDirectory(Path.Combine(sourceHome, "Plugins", plugin), Path.Combine(home, "Plugins", plugin));

            // This manifest-listed but unsupported-by-authoring plugin is deliberately unusable.
            var ignored = "Pixel.Automation.Image.Matching.Components";
            var ignoredDirectory = Path.Combine(home, "Plugins", ignored);
            Directory.CreateDirectory(ignoredDirectory);
            File.WriteAllText(Path.Combine(ignoredDirectory, ignored + ".dll"), "not an assembly");

            var loaded = ComponentPluginLoader.Load(home);
            Assert.That(loaded.Diagnostics, Is.Empty, string.Join(Environment.NewLine, loaded.Diagnostics.Select(item => item.Message)));
            Assert.That(loaded.Assemblies.Select(assembly => assembly.GetName().Name),
                Is.EquivalentTo(ComponentPluginLoader.SupportedPlugins));
            var baseAssemblies = ComponentCatalog.Assemblies
                .Where(assembly => !ComponentPluginLoader.SupportedPlugins.Contains(assembly.GetName().Name,
                    StringComparer.OrdinalIgnoreCase));
            var catalog = new ComponentCatalog(baseAssemblies.Concat(loaded.Assemblies));
            var actors = new[]
            {
                "Pixel.Automation.Window.Management.Components.GetForegroundWindowActorComponent",
                "Pixel.Automation.Windows.Shell.OpenExplorerWindowActorComponent",
                "Pixel.Automation.CloudFile.GetSyncStatusActorComponent",
                "Pixel.Automation.Assertions.Components.AssertIsVisibleActorComponent"
            };
            foreach (var actorName in actors)
            {
                var actor = catalog.Resolve(actorName);
                Assert.That(typeof(Component).IsAssignableFrom(actor), Is.True, actorName);
                Assert.That(actor.Assembly.Location.StartsWith(home, StringComparison.OrdinalIgnoreCase), Is.True, actorName);
                var baseTypes = new List<Type>();
                for (var current = actor; current != null; current = current.BaseType) baseTypes.Add(current);
                Assert.That(baseTypes, Does.Contain(typeof(Component)), actorName + " must share the CLI's Pixel.Core Component type.");
            }
            Assert.That(loaded.Assemblies.Any(assembly => assembly.GetName().Name == ignored), Is.False);

            var cliOut = Path.Combine(scratch, "cli-catalog");
            var cli = RunCatalogCli(home, Path.Combine(home, "Applications"), cliOut);
            Assert.That(cli.ExitCode, Is.Zero, cli.Output);
            using (var catalogDocument = System.Text.Json.JsonDocument.Parse(File.ReadAllText(Path.Combine(cliOut, "catalog.json"))))
            {
                var discovered = catalogDocument.RootElement.GetProperty("components").EnumerateArray()
                    .Select(item => item.GetProperty("key").GetString()).ToHashSet(StringComparer.Ordinal);
                foreach (var actorName in actors) Assert.That(discovered, Does.Contain(actorName));
            }

            var cloudContext = loaded.LoadContext!;
            foreach (var dependency in new[] { "Microsoft.Windows.SDK.NET", "WinRT.Runtime", "Vanara.Core" })
            {
                var assembly = cloudContext.LoadFromAssemblyName(new System.Reflection.AssemblyName(dependency));
                Assert.That(assembly.Location.StartsWith(home, StringComparison.OrdinalIgnoreCase), Is.True, dependency);
                Assert.That(assembly.Location.StartsWith(AppContext.BaseDirectory, StringComparison.OrdinalIgnoreCase), Is.False, dependency);
            }
        }
        finally
        {
            try { if (Directory.Exists(scratch)) Directory.Delete(scratch, recursive: true); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }

    [Test]
    public void ReportsMissingAndPlatformIncompatiblePluginsWithoutBlockingCoreCatalog()
    {
        var scratch = Path.Combine(Path.GetTempPath(), "authoring-plugin-diagnostics-" + Guid.NewGuid().ToString("N"));
        var home = Path.Combine(scratch, "PixelHome");
        var plugins = Path.Combine(home, "Plugins");
        Directory.CreateDirectory(plugins);
        try
        {
            var supported = ComponentPluginLoader.SupportedPlugins[0];
            var incompatible = ComponentPluginLoader.SupportedPlugins[1];
            var manifest = $$"""
                [
                  { "Name": "{{supported}}", "Type": 1, "SupportedPlatforms": ["WINDOWS"] },
                  { "Name": "{{incompatible}}", "Type": 1, "SupportedPlatforms": ["LINUX"] }
                ]
                """;
            File.WriteAllText(Path.Combine(home, "Plugins.json"), manifest);

            var loaded = ComponentPluginLoader.Load(home);
            Assert.That(loaded.Assemblies, Is.Empty);
            Assert.That(loaded.Diagnostics.Any(item => item.Plugin == supported && item.Path.EndsWith(supported + ".dll", StringComparison.OrdinalIgnoreCase) &&
                item.Code == "AUTHORING_PLUGIN_UNAVAILABLE"), Is.True);
            Assert.That(loaded.Diagnostics.Any(item => item.Plugin == incompatible && item.Code == "AUTHORING_PLUGIN_PLATFORM_UNSUPPORTED" &&
                item.Message.Contains(incompatible, StringComparison.Ordinal) && item.Message.Contains("PixelHome", StringComparison.Ordinal)), Is.True);
            var coreAssemblies = ComponentCatalog.Assemblies.Where(assembly =>
                !ComponentPluginLoader.SupportedPlugins.Contains(assembly.GetName().Name, StringComparer.OrdinalIgnoreCase));
            var coreCatalog = new ComponentCatalog(coreAssemblies.Concat(loaded.Assemblies));
            Assert.That(coreCatalog.Resolve(typeof(IfEntity).FullName!), Is.EqualTo(typeof(IfEntity)),
                "An absent optional installation plugin must not disable the core catalog.");
        }
        finally { if (Directory.Exists(scratch)) Directory.Delete(scratch, recursive: true); }
    }

    [Test]
    public void MissingInstallationDependencyDoesNotFallBackToCliBundledCopy()
    {
        var checkout = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", ".."));
        var sourceHome = Path.Combine(checkout, ".builds", "Debug", "Designer", "net10.0-windows");
        var scratch = Path.Combine(checkout, ".builds", "plugin-loader-missing-dependency-" + Guid.NewGuid().ToString("N"));
        var home = Path.Combine(scratch, "PixelHome");
        try
        {
            Directory.CreateDirectory(Path.Combine(home, "Plugins"));
            File.Copy(Path.Combine(sourceHome, "Plugins.json"), Path.Combine(home, "Plugins.json"));
            CopyRootDependencies(sourceHome, home);
            foreach (var plugin in ComponentPluginLoader.SupportedPlugins)
                CopyDirectory(Path.Combine(sourceHome, "Plugins", plugin), Path.Combine(home, "Plugins", plugin));

            var cloudPlugin = ComponentPluginLoader.SupportedPlugins.Single(name => name == "Pixel.Automation.CloudFile");
            var missingDependencyPath = Path.Combine(home, "Plugins", cloudPlugin, "Microsoft.Windows.SDK.NET.dll");
            Assert.That(File.Exists(missingDependencyPath), Is.True);
            var bundledCopy = Path.Combine(AppContext.BaseDirectory, "Microsoft.Windows.SDK.NET.dll");
            Assert.That(File.Exists(bundledCopy), Is.True, "The test requires the CLI-bundled dependency to remain available as a fallback trap.");
            File.Delete(missingDependencyPath);

            var loaded = ComponentPluginLoader.Load(home);
            var cloudDiagnostic = loaded.Diagnostics.SingleOrDefault(item => item.Plugin == cloudPlugin &&
                item.Code == "AUTHORING_PLUGIN_LOAD_FAILED");
            Assert.That(cloudDiagnostic, Is.Not.Null, string.Join(Environment.NewLine, loaded.Diagnostics.Select(item => item.Message)));
            Assert.That(cloudDiagnostic!.Message, Does.Contain("Microsoft.Windows.SDK.NET"));
            Assert.That(cloudDiagnostic.Path, Is.EqualTo(missingDependencyPath));
            Assert.That(loaded.Assemblies.Any(assembly => assembly.GetName().Name == cloudPlugin), Is.False);
            var dependencyLoad = Assert.Throws<FileNotFoundException>(() => loaded.LoadContext!.LoadFromAssemblyName(
                new System.Reflection.AssemblyName("Microsoft.Windows.SDK.NET")));
            Assert.That(dependencyLoad!.Message, Does.Contain("Microsoft.Windows.SDK.NET"));
            var coreAssemblies = ComponentCatalog.Assemblies.Where(assembly =>
                !ComponentPluginLoader.SupportedPlugins.Contains(assembly.GetName().Name, StringComparer.OrdinalIgnoreCase));
            var coreCatalog = new ComponentCatalog(coreAssemblies.Concat(loaded.Assemblies));
            Assert.That(coreCatalog.Resolve(typeof(IfEntity).FullName!), Is.EqualTo(typeof(IfEntity)),
                "A missing optional plugin dependency must not block the core catalog.");
        }
        finally
        {
            try { if (Directory.Exists(scratch)) Directory.Delete(scratch, recursive: true); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }

    [Test]
    public void StringTypeManifestEntryIsDiagnosedWithoutBlockingHealthyPluginOrCore()
    {
        var checkout = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", ".."));
        var sourceHome = Path.Combine(checkout, ".builds", "Debug", "Designer", "net10.0-windows");
        var scratch = Path.Combine(checkout, ".builds", "plugin-loader-malformed-manifest-" + Guid.NewGuid().ToString("N"));
        var home = Path.Combine(scratch, "PixelHome");
        try
        {
            Directory.CreateDirectory(Path.Combine(home, "Plugins"));
            CopyRootDependencies(sourceHome, home);
            var healthy = "Pixel.Automation.Window.Management.Components";
            var malformed = "Pixel.Automation.Windows.Shell";
            CopyDirectory(Path.Combine(sourceHome, "Plugins", healthy), Path.Combine(home, "Plugins", healthy));
            CopyDirectory(Path.Combine(sourceHome, "Plugins", malformed), Path.Combine(home, "Plugins", malformed));
            var manifestPath = Path.Combine(home, "Plugins.json");
            File.WriteAllText(manifestPath, $$"""
                [
                  { "Name": "{{healthy}}", "Type": 1, "SupportedPlatforms": ["WINDOWS"] },
                  { "Name": "{{malformed}}", "Type": "1", "SupportedPlatforms": ["WINDOWS"] }
                ]
                """);

            var loaded = ComponentPluginLoader.Load(home);
            var malformedDiagnostic = loaded.Diagnostics.SingleOrDefault(item => item.Plugin == malformed &&
                item.Code == "AUTHORING_PLUGIN_MANIFEST_INVALID");
            Assert.That(malformedDiagnostic, Is.Not.Null, string.Join(Environment.NewLine, loaded.Diagnostics.Select(item => item.Message)));
            Assert.That(malformedDiagnostic!.Path, Is.EqualTo(manifestPath));
            Assert.That(malformedDiagnostic.Message, Does.Contain(malformed).And.Contain(manifestPath));
            Assert.That(loaded.Assemblies.Select(assembly => assembly.GetName().Name), Does.Contain(healthy));
            Assert.That(loaded.Assemblies.Select(assembly => assembly.GetName().Name), Does.Not.Contain(malformed));
            var coreAssemblies = ComponentCatalog.Assemblies.Where(assembly =>
                !ComponentPluginLoader.SupportedPlugins.Contains(assembly.GetName().Name, StringComparer.OrdinalIgnoreCase));
            var catalog = new ComponentCatalog(coreAssemblies.Concat(loaded.Assemblies));
            Assert.That(catalog.Resolve("Pixel.Automation.Window.Management.Components.GetForegroundWindowActorComponent"), Is.Not.Null);
            Assert.That(catalog.Resolve(typeof(IfEntity).FullName!), Is.EqualTo(typeof(IfEntity)));
        }
        finally
        {
            try { if (Directory.Exists(scratch)) Directory.Delete(scratch, recursive: true); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }

    [Test]
    public void CorruptPluginDependencyMetadataDoesNotBlockHealthyCliCatalog()
    {
        var checkout = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", ".."));
        var sourceHome = Path.Combine(checkout, ".builds", "Debug", "Designer", "net10.0-windows");
        var scratch = Path.Combine(checkout, ".builds", "plugin-loader-corrupt-deps-" + Guid.NewGuid().ToString("N"));
        var home = Path.Combine(scratch, "PixelHome");
        var applications = Path.Combine(home, "Applications");
        try
        {
            Directory.CreateDirectory(Path.Combine(home, "Plugins"));
            Directory.CreateDirectory(applications);
            CopyRootDependencies(sourceHome, home);
            File.WriteAllText(Path.Combine(home, "appsettings.json"), "{\"applicationSettings\":{\"applicationDirectory\":\"Applications\"}}");
            var healthy = "Pixel.Automation.Window.Management.Components";
            var broken = "Pixel.Automation.Windows.Shell";
            CopyDirectory(Path.Combine(sourceHome, "Plugins", healthy), Path.Combine(home, "Plugins", healthy));
            CopyDirectory(Path.Combine(sourceHome, "Plugins", broken), Path.Combine(home, "Plugins", broken));
            File.WriteAllText(Path.Combine(home, "Plugins.json"), $$"""
                [
                  { "Name": "{{healthy}}", "Type": 1, "SupportedPlatforms": ["WINDOWS"] },
                  { "Name": "{{broken}}", "Type": 1, "SupportedPlatforms": ["WINDOWS"] }
                ]
                """);
            var brokenMetadata = Path.Combine(home, "Plugins", broken, broken + ".deps.json");
            File.WriteAllText(brokenMetadata, "{ corrupt dependency metadata");

            var cli = RunCatalogCli(home, applications, Path.Combine(scratch, "catalog-output"));
            Assert.That(cli.ExitCode, Is.Zero, cli.Output);
            Assert.That(cli.Output, Does.Contain("AUTHORING_PLUGIN_LOAD_FAILED").And.Contain(broken).And.Contain(brokenMetadata));
            using var catalogDocument = System.Text.Json.JsonDocument.Parse(
                File.ReadAllText(Path.Combine(scratch, "catalog-output", "catalog.json")));
            var discovered = catalogDocument.RootElement.GetProperty("components").EnumerateArray()
                .Select(item => item.GetProperty("key").GetString()).ToHashSet(StringComparer.Ordinal);
            Assert.That(discovered, Does.Contain("Pixel.Automation.Window.Management.Components.GetForegroundWindowActorComponent"));
            Assert.That(discovered, Does.Contain(typeof(IfEntity).FullName));
        }
        finally
        {
            try { if (Directory.Exists(scratch)) Directory.Delete(scratch, recursive: true); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }

    private static void CopyDirectory(string source, string destination)
    {
        Directory.CreateDirectory(destination);
        foreach (var file in Directory.GetFiles(source))
            File.Copy(file, Path.Combine(destination, Path.GetFileName(file)));
        foreach (var child in Directory.GetDirectories(source))
            CopyDirectory(child, Path.Combine(destination, Path.GetFileName(child)));
    }

    private static void CopyRootDependencies(string sourceHome, string destinationHome)
    {
        foreach (var file in Directory.GetFiles(sourceHome, "*.dll", SearchOption.TopDirectoryOnly))
            File.Copy(file, Path.Combine(destinationHome, Path.GetFileName(file)));
    }

    private static (int ExitCode, string Output) RunCatalogCli(string pixelHome, string applications, string output)
    {
        var start = new System.Diagnostics.ProcessStartInfo("dotnet")
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false
        };
        start.ArgumentList.Add(Path.Combine(AppContext.BaseDirectory, "Pixel.Automation.Authoring.Cli.dll"));
        start.ArgumentList.Add("catalog");
        start.ArgumentList.Add("--pixel-home"); start.ArgumentList.Add(pixelHome);
        start.ArgumentList.Add("--applications"); start.ArgumentList.Add(applications);
        start.ArgumentList.Add("--out"); start.ArgumentList.Add(output);
        using var process = System.Diagnostics.Process.Start(start)!;
        var stdout = process.StandardOutput.ReadToEndAsync();
        var stderr = process.StandardError.ReadToEndAsync();
        Assert.That(process.WaitForExit(60_000), Is.True, "The catalog CLI should complete within one minute.");
        Task.WaitAll(stdout, stderr);
        return (process.ExitCode, stdout.Result + stderr.Result);
    }
}
