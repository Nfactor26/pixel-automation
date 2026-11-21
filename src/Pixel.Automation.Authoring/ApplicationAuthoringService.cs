using Pixel.Automation.Core.Models;
using Pixel.Automation.RunTime.Serialization;
using Pixel.Automation.Web.Playwright.Components;
using NativeSerializer = Pixel.Automation.Authoring.InstallationAwareNativeSerializer;

namespace Pixel.Automation.Authoring;

public sealed record ApplicationEnsureRequest(string Alias, string Plugin, string ApplicationName, string TargetUrl, string Browser, IReadOnlyList<string> Screens);
public sealed record ApplicationEnsureResult(string Alias, string ApplicationId, string ApplicationFile, IReadOnlyDictionary<string, string> Screens, bool Created);

/// <summary>Creates or resolves native local application definitions without registering a project application pool.</summary>
public sealed class ApplicationAuthoringService(string applicationsDirectory, string? aliasRegistryPath = null)
{
    private string AliasRegistryPath => aliasRegistryPath ?? Path.Combine(applicationsDirectory, ".authoring-aliases.json");
    public ApplicationEnsureResult Ensure(ApplicationEnsureRequest request, string? workspaceAlias = null, string? nativeApplicationId = null)
    {
        ValidateNoLinks(Path.GetFullPath(applicationsDirectory));
        if (string.IsNullOrWhiteSpace(request.Alias)) throw new AuthoringException("APPLICATION_ALIAS", "Application alias is required.");
        if (request.Plugin != "playwright") throw new AuthoringException("APPLICATION_PLUGIN", "T04 currently supports the playwright plugin.");
        if (!Uri.TryCreate(request.TargetUrl, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https"))
            throw new AuthoringException("APPLICATION_LAUNCH", "targetUrl must be an absolute http or https URL.");
        if (!Enum.TryParse<Pixel.Automation.Web.Common.Browsers>(request.Browser, true, out var browser) ||
            !Enum.IsDefined(browser) || !new[] { "Chrome", "Edge", "FireFox", "WebKit" }.Contains(request.Browser, StringComparer.OrdinalIgnoreCase))
            throw new AuthoringException("APPLICATION_LAUNCH", $"Unsupported browser '{request.Browser}'.");
        if (request.Screens.Count == 0 || request.Screens.Any(string.IsNullOrWhiteSpace) || request.Screens.Distinct(StringComparer.OrdinalIgnoreCase).Count() != request.Screens.Count)
            throw new AuthoringException("APPLICATION_SCREENS", "Supply unique, non-empty screen names.");

        var serializer = new NativeSerializer();
        var aliasesFile = AliasRegistryPath;
        ValidateNoLinks(aliasesFile);
        var aliases = ReadAliases(applicationsDirectory, File.Exists(aliasesFile) ? aliasesFile : Path.Combine(applicationsDirectory, ".authoring-aliases.json"));
        var workspaceId = workspaceAlias is null ? null
            : aliases.TryGetValue(workspaceAlias, out var id) ? id
            : FindByName(workspaceAlias)?.ApplicationId ?? throw new AuthoringException("APPLICATION_BINDING", $"Workspace alias '{workspaceAlias}' was not found in the application inventory.");
        var workspaceApp = workspaceId is null ? null
            : ReadBoundApplication(applicationsDirectory, workspaceId, $"Workspace alias '{workspaceAlias}'");
        var nativeApp = nativeApplicationId is null ? null
            : ReadBoundApplication(applicationsDirectory, nativeApplicationId, $"Native application ID '{nativeApplicationId}'");
        if (workspaceApp is not null && nativeApp is not null &&
            !SameId(workspaceApp.ApplicationId, nativeApp.ApplicationId))
            throw new AuthoringException("APPLICATION_BINDING_CONFLICT", "workspaceAlias and nativeApplicationId resolve to different applications.");

        var hasAlias = aliases.TryGetValue(request.Alias, out var boundId);
        var selected = workspaceApp ?? nativeApp ?? (hasAlias ? null : FindByName(request.ApplicationName));
        if (hasAlias)
        {
            var boundApp = ReadBoundApplication(applicationsDirectory, boundId!, $"Logical alias '{request.Alias}'");
            if (selected is not null && !SameId(boundApp.ApplicationId, selected.ApplicationId))
                throw new AuthoringException("APPLICATION_BINDING_CONFLICT", $"Logical alias '{request.Alias}' is already bound to another application.");
            selected = boundApp;
        }
        if (selected is not null)
        {
            var selectedId = hasAlias ? boundId! : selected.ApplicationId;
            var boundFile = ApplicationPath(applicationsDirectory, selectedId);
            if (selected.ApplicationDetails is not WebApplication web || !SameLaunchUrl(web.TargetUri, uri) || web.PreferredBrowser != browser)
                throw new AuthoringException("APPLICATION_CONFLICT", $"Alias '{request.Alias}' exists with a different plugin or launch settings.");

            var previousScreenCount = selected.Screens.Count;
            foreach (var screen in request.Screens)
                if (!selected.Screens.Any(s => string.Equals(s.ScreenName, screen, StringComparison.OrdinalIgnoreCase)))
                    selected.Screens.Add(new ApplicationScreen(screen));

            var result = Result(request.Alias, selected, boundFile, false);
            if (selected.Screens.Count != previousScreenCount)
                serializer.Serialize(boundFile, selected);
            if (!hasAlias || !File.Exists(aliasesFile))
            {
                aliases[request.Alias] = selectedId;
                WriteAliases(aliasesFile, aliases);
            }
            return result;
        }
        ApplicationDescription? FindByName(string name)
        {
            ApplicationDescription? match = null;
            foreach (var directory in Directory.Exists(applicationsDirectory) ? Directory.GetDirectories(applicationsDirectory) : [])
            {
                ValidateNoLinks(directory);
                var file = Directory.GetFiles(directory, "*.app", SearchOption.TopDirectoryOnly).SingleOrDefault();
                if (file is null) continue;
                ValidateNoLinks(file);
                var existing = serializer.Deserialize<ApplicationDescription>(file);
                if (string.Equals(existing.ApplicationName, name, StringComparison.OrdinalIgnoreCase))
                {
                    if (match != null) throw new AuthoringException("APPLICATION_BINDING_CONFLICT", $"Multiple applications match '{name}'. Supply the native application ID.");
                    match = ReadBoundApplication(applicationsDirectory, existing.ApplicationId, name);
                }
            }
            return match;
        }

        var details = new WebApplication { ApplicationName = request.ApplicationName, TargetUri = uri, PreferredBrowser = browser };
        var application = new ApplicationDescription(details) { ApplicationType = nameof(WebApplication), SupportedPlatforms = ["WINDOWS", "LINUX", "OSX"] };
        foreach (var screen in request.Screens) application.Screens.Add(new ApplicationScreen(screen));
        var appDir = Path.Combine(applicationsDirectory, application.ApplicationId);
        Directory.CreateDirectory(Path.Combine(appDir, "Controls"));
        var appFile = Path.Combine(appDir, application.ApplicationId + ".app");
        serializer.Serialize(appFile, application);
        aliases.Add(request.Alias, application.ApplicationId);
        WriteAliases(aliasesFile, aliases);
        return Result(request.Alias, application, appFile, true);
    }

    public static string? ResolveNativeId(string applicationsDirectory, string alias)
    {
        ValidateNoLinks(Path.GetFullPath(applicationsDirectory));
        var file = Path.Combine(applicationsDirectory, ".authoring-aliases.json");
        var aliases = ReadAliases(applicationsDirectory, file);
        if (!aliases.TryGetValue(alias, out var id)) return null;
        return ReadBoundApplication(applicationsDirectory, id, $"Application alias '{alias}'").ApplicationId;
    }

    private static ApplicationDescription ReadBoundApplication(string inventory, string id, string binding)
    {
        if (!Guid.TryParseExact(id, "D", out _))
            throw new AuthoringException("APPLICATION_BINDING", $"{binding} is not a valid native application ID.");
        var appPath = ApplicationPath(inventory, id);
        ValidateNoLinks(appPath);
        if (!File.Exists(appPath))
            throw new AuthoringException("APPLICATION_BINDING", $"{binding} points to missing native application '{id}' at '{appPath}'.");
        var application = new NativeSerializer().Deserialize<ApplicationDescription>(appPath);
        if (application is null || !SameId(application.ApplicationId, id))
            throw new AuthoringException("APPLICATION_BINDING_CONFLICT", $"Native application at '{appPath}' does not match ID '{id}'.");
        return application;
    }

    private static Dictionary<string, string> ReadAliases(string inventory, string registryPath)
    {
        ValidateNoLinks(registryPath);
        var aliases = File.Exists(registryPath)
            ? System.Text.Json.JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(registryPath)) ?? []
            : [];
        ValidateAliasRegistry(aliases, inventory);
        return aliases;
    }

    private static void WriteAliases(string registryPath, Dictionary<string, string> aliases) =>
        SpecJson.Write(registryPath, aliases);

    private static string ApplicationPath(string inventory, string id) => Path.Combine(inventory, id, id + ".app");

    private static bool SameId(string left, string right) => string.Equals(left, right, StringComparison.OrdinalIgnoreCase);

    private static void ValidateAliasRegistry(Dictionary<string, string> aliases, string inventory)
    {
        foreach (var id in aliases.Values)
        {
            if (!Guid.TryParse(id, out _) || Path.IsPathRooted(id) || id.Contains('/') || id.Contains('\\') || id is "." or "..")
                throw new AuthoringException("APPLICATION_REGISTRY_INVALID", $"Registry application ID '{id}' is not a valid native ID.");
            var appDirectory = Path.GetFullPath(Path.Combine(inventory, id));
            var relative = Path.GetRelativePath(Path.GetFullPath(inventory), appDirectory);
            if (relative == ".." || relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal) || Path.IsPathRooted(relative))
                throw new AuthoringException("APPLICATION_REGISTRY_INVALID", "Alias registry path escapes the application inventory.");
            ValidateNoLinks(appDirectory);
            var appFile = Path.Combine(appDirectory, id + ".app");
            ValidateNoLinks(appFile);
        }
    }

    private static ApplicationEnsureResult Result(string alias, ApplicationDescription app, string file, bool created) =>
        new(alias, app.ApplicationId, file, app.Screens.ToDictionary(s => s.ScreenName, s => s.ScreenId), created);

    public static void ValidateNoLinks(string path)
    {
        if (File.Exists(path) && (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
            throw new AuthoringException("WORKSPACE_LINK_NOT_ALLOWED", $"Application authoring file '{path}' is a symbolic link or junction.");
        var current = new DirectoryInfo(Path.GetFullPath(path));
        while (current != null)
        {
            if (current.Exists && (current.Attributes & FileAttributes.ReparsePoint) != 0)
                throw new AuthoringException("WORKSPACE_LINK_NOT_ALLOWED", $"Application authoring path '{current.FullName}' contains a symbolic link or junction.");
            current = current.Parent;
        }
    }

    private static bool SameLaunchUrl(Uri? existing, Uri requested) => existing is not null &&
        string.Equals(existing.Scheme, requested.Scheme, StringComparison.OrdinalIgnoreCase) &&
        string.Equals(existing.Host, requested.Host, StringComparison.OrdinalIgnoreCase) && existing.Port == requested.Port &&
        string.Equals(existing.UserInfo, requested.UserInfo, StringComparison.Ordinal) &&
        string.Equals(existing.AbsolutePath, requested.AbsolutePath, StringComparison.Ordinal) &&
        string.Equals(existing.Query, requested.Query, StringComparison.Ordinal) &&
        string.Equals(existing.Fragment, requested.Fragment, StringComparison.Ordinal);
}
