using System.Reflection;
using System.Text.Json;
using System.Text.Json.Serialization;
using Pixel.Automation.Core.Attributes;
using Pixel.Automation.Core.Interfaces;
using Pixel.Automation.Core.Models;
using Pixel.Automation.Web.Playwright.Components;

namespace Pixel.Automation.Authoring;

public sealed class AuthoringContext
{
    public string PixelHome { get; set; } = "";
    public string ApplicationsDirectory { get; set; } = "";
    public List<ApplicationResource> Applications { get; set; } = [];
    public List<ControlResource> Controls { get; set; } = [];
    // Kept for source compatibility with callers that construct contexts in-process.
    // New catalogs omit this property, and legacy cached values are never authoritative.
    [JsonIgnore]
    public EditorReferences References { get; set; } = new();

    public ApplicationResource Application(string alias) => Applications.SingleOrDefault(a => a.Alias == alias)
        ?? throw new AuthoringException("APPLICATION_NOT_FOUND", $"Unknown application alias: {alias}");
    public ControlResource Control(string alias) => Controls.SingleOrDefault(c => c.Alias == alias)
        ?? throw new AuthoringException("CONTROL_NOT_FOUND", $"Unknown control alias: {alias}");

    public static AuthoringContext Discover(string pixelHome, string applicationsDirectory)
    {
        var context = new AuthoringContext
        {
            PixelHome = Path.GetFullPath(pixelHome),
            ApplicationsDirectory = Path.GetFullPath(applicationsDirectory)
        };
        if (!Directory.Exists(context.PixelHome) || !Directory.Exists(context.ApplicationsDirectory))
            throw new AuthoringException("CONTEXT_DIRECTORY", "Pixel installation and application directories must exist.");
        context.ValidateWorkspaceBoundary();
        foreach (var file in EnumerateFilesWithoutLinks(context.ApplicationsDirectory, "*.app"))
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(file));
            var root = doc.RootElement;
            if (root.TryGetProperty("IsDeleted", out var deleted) && deleted.GetBoolean()) continue;
            var app = root.GetProperty("ApplicationDetails");
            var applicationType = app.GetProperty("$type").GetString()!;
            if (!applicationType.Contains("Pixel.Automation.Web.Playwright.Components.WebApplication,") &&
                !applicationType.Contains("Pixel.Automation.UIA.Components.WinApplication,")) continue;
            var id = app.GetProperty("ApplicationId").GetString()!;
            var screens = root.TryGetProperty("Screens", out var screenArray) && screenArray.ValueKind == JsonValueKind.Array
                ? screenArray.EnumerateArray().Select(s => new ScreenResource(s.GetProperty("ScreenName").GetString()!, s.GetProperty("ScreenId").GetString()!)).ToList()
                : [];
            context.Applications.Add(new(id, id, app.GetProperty("ApplicationName").GetString()!, file)
                { Screens = screens, Type = applicationType });
            var controlsPath = Path.Combine(Path.GetDirectoryName(file)!, "Controls");
            if (!Directory.Exists(controlsPath)) continue;
            foreach (var controlFile in EnumerateFilesWithoutLinks(controlsPath, "*.dat"))
            {
                using var controlDoc = JsonDocument.Parse(File.ReadAllText(controlFile));
                var control = controlDoc.RootElement;
                if (control.TryGetProperty("IsDeleted", out var removed) && removed.GetBoolean()) continue;
                var controlId = control.GetProperty("ControlId").GetString()!;
                var version = control.GetProperty("Version").GetString()!;
                ValidateCapturePath(context.ApplicationsDirectory, controlFile, id, controlId, version,
                    id + "/" + controlId + "@" + version);
                var nativeDetails = control.TryGetProperty("ControlDetails", out var details) ? details : default;
                var nativeType = nativeDetails.ValueKind == JsonValueKind.Object && nativeDetails.TryGetProperty("$type", out var nativeTypeElement)
                    ? nativeTypeElement.GetString() ?? "unknown" : "unknown";
                var screen = screens.FirstOrDefault(s =>
                {
                    var nativeScreen = screenArray.EnumerateArray().FirstOrDefault(item => item.GetProperty("ScreenId").GetString() == s.Id);
                    return nativeScreen.ValueKind == JsonValueKind.Object && nativeScreen.TryGetProperty("AvailableControls", out var available) &&
                        available.EnumerateArray().Any(controlIdElement => controlIdElement.GetString() == controlId);
                });
                context.Controls.Add(new(id + "/" + controlId + "@" + version, id, controlId,
                    control.GetProperty("ControlName").GetString()!, version, controlFile)
                {
                    ScreenId = screen?.Id,
                    Type = nativeType
                });
            }
        }
        return context;
    }

    /// <summary>Builds the defaults for a newly created project from the selected installation and only its selected applications.</summary>
    public ProjectReferences CreateDefaultProjectReferences(IEnumerable<string> applicationAliases, string projectNamespace)
    {
        var settingsFile = Path.Combine(Path.GetFullPath(PixelHome), "appsettings.json");
        if (!File.Exists(settingsFile))
            throw new AuthoringException("RUNTIME_SETTINGS", "Runtime appsettings.json is required to create project references.");
        using var settings = JsonDocument.Parse(File.ReadAllText(settingsFile), new JsonDocumentOptions
            { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip });
        var scope = settings.RootElement;
        if (scope.TryGetProperty("applicationSettings", out var applicationSettings)
            && applicationSettings.TryGetProperty("defaultEditorReferences", out _)) scope = applicationSettings;
        if (!scope.TryGetProperty("defaultEditorReferences", out var configured))
            throw new AuthoringException("RUNTIME_SETTINGS", "Runtime settings must declare defaultEditorReferences.");

        var editor = new EditorReferences
        {
            CommonEditorReferences = ResolveConfiguredReferences(configured, PixelHome, "defaultEditorReferences")
        };
        if (scope.TryGetProperty("defaultCodeReferences", out configured))
            editor.CodeEditorReferences = ResolveConfiguredReferences(configured, PixelHome, "defaultCodeReferences");
        if (scope.TryGetProperty("defaultScriptReferences", out configured))
        {
            var defaults = ResolveConfiguredReferences(configured, PixelHome, "defaultScriptReferences");
            editor.ScriptEditorReferences = defaults.ToList();
            editor.ScriptEngineReferences = defaults.ToList();
        }

        foreach (var name in new[] { "Pixel.Automation.IO.Components.dll", "Pixel.Automation.Scripting.Components.dll" })
        {
            var path = ResolveInstalledReference(PixelHome, name);
            AddUnique(editor.ScriptEditorReferences, path);
            AddUnique(editor.ScriptEngineReferences, path);
        }

        var imports = new HashSet<string>(["System", "System.Collections.Generic", "System.Linq",
            "System.Text.RegularExpressions", "System.Threading.Tasks"], StringComparer.Ordinal);
        if (scope.TryGetProperty("defaultScriptImports", out configured))
            foreach (var item in ReadStringArray(configured, "defaultScriptImports")) imports.Add(item);

        foreach (var alias in applicationAliases.Distinct(StringComparer.Ordinal))
        {
            var application = Application(alias);
            var entityType = application.Type.Contains("Pixel.Automation.UIA.Components.WinApplication,")
                ? typeof(Pixel.Automation.UIA.Components.WinApplicationEntity)
                : typeof(WebApplicationEntity);
            var providerType = entityType.GetCustomAttribute<ImportReferencesFromAttribute>()?.ReferencesProvider
                ?? throw new AuthoringException("SCRIPT_REFERENCES_PROVIDER", $"{entityType.Name} has no script references provider.");
            var provider = Activator.CreateInstance(providerType, nonPublic: true) as IScriptReferencesProvider
                ?? throw new AuthoringException("SCRIPT_REFERENCES_PROVIDER", $"Could not create script references provider '{providerType.FullName}'.");
            foreach (var reference in provider.GetAssemblyReferences())
            {
                var path = ResolveInstalledReference(PixelHome, Path.GetFileName(reference));
                AddUnique(editor.ScriptEditorReferences, path);
                AddUnique(editor.ScriptEngineReferences, path);
            }
            foreach (var import in provider.GetImports()) imports.Add(import);
        }

        editor.ScriptImports = imports.Append(projectNamespace).Distinct(StringComparer.Ordinal).ToArray();
        // ReferenceManager.CreateDefault copies these configured values verbatim.
        editor.WhiteListedReferences = scope.TryGetProperty("whiteListedReferences", out configured)
            ? ReadStringArray(configured, "whiteListedReferences")
            : [];
        editor.CodeEditorReferences = editor.CodeEditorReferences.Concat(editor.ScriptEditorReferences)
            .Distinct(StringComparer.OrdinalIgnoreCase).ToList();

        var references = new ProjectReferences { EditorReferences = editor };
        references.TestDataSources.Add(new KeyCollectionPair<string>("Group-1"));
        return references;
    }

    public static string Relative(string root, string path) => Path.GetRelativePath(root, path).Replace('\\', '/');

    private static IEnumerable<string> EnumerateFilesWithoutLinks(string directory, string pattern)
    {
        if (!Directory.Exists(directory) || IsReparsePoint(directory)) yield break;
        var pending = new Stack<string>();
        pending.Push(directory);
        while (pending.Count > 0)
        {
            var current = pending.Pop();
            if (IsReparsePoint(current)) continue;
            foreach (var file in Directory.EnumerateFiles(current, pattern, SearchOption.TopDirectoryOnly))
                if (!IsReparsePoint(file)) yield return file;
            foreach (var child in Directory.EnumerateDirectories(current, "*", SearchOption.TopDirectoryOnly))
                if (!IsReparsePoint(child)) pending.Push(child);
        }
    }

    private static bool IsReparsePoint(string path) => (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0;

    /// <summary>Ensures every selected application and capture can be referenced portably from this workspace.</summary>
    public void ValidateWorkspaceBoundary()
    {
        // Pure compiler/exporter tests may validate specs without any workspace resources.
        if (string.IsNullOrWhiteSpace(PixelHome) && string.IsNullOrWhiteSpace(ApplicationsDirectory)
            && Applications.Count == 0 && Controls.Count == 0) return;
        if (string.IsNullOrWhiteSpace(PixelHome) || string.IsNullOrWhiteSpace(ApplicationsDirectory))
            throw new AuthoringException("WORKSPACE_ROOT_REQUIRED", "Set PixelHome and ApplicationsDirectory to the selected local workspace and its application inventory.");
        var workspace = Path.GetFullPath(PixelHome);
        var inventory = Path.GetFullPath(ApplicationsDirectory);
        var expectedInventory = ResolveApplicationInventory(workspace);
        if (!string.Equals(inventory.TrimEnd(Path.DirectorySeparatorChar), expectedInventory.TrimEnd(Path.DirectorySeparatorChar), StringComparison.OrdinalIgnoreCase))
            throw new AuthoringException("RUNTIME_INVENTORY_PATH", $"Selected runtime loads applications from '{expectedInventory}'. Configure the inventory at that path.");
        if (!IsWithin(workspace, inventory))
            throw new AuthoringException("INVENTORY_OUTSIDE_WORKSPACE", $"Application inventory '{inventory}' must be inside selected workspace '{workspace}'. Set --applications to a directory under --pixel-home.");
        foreach (var resource in Applications.Select(a => (a.File, Kind: "application", Alias: a.Alias))
                     .Concat(Controls.Select(c => (c.File, Kind: "capture", Alias: c.Alias))))
        {
            if (!IsWithin(inventory, Path.GetFullPath(resource.File)))
                throw new AuthoringException("RESOURCE_OUTSIDE_INVENTORY", $"The {resource.Kind} resource '{resource.Alias}' points outside configured inventory '{inventory}'. Regenerate the catalog with resources staged inside the selected workspace.");
        }
        foreach (var control in Controls)
            ValidateCapturePath(inventory, control.File, control.ApplicationId, control.Id, control.Version, control.Alias);
    }

    private static void ValidateCapturePath(string inventory, string file, string applicationId, string controlId, string version, string alias)
    {
        var expected = Path.Combine(inventory, applicationId, "Controls", controlId, version, controlId + ".dat");
        if (!string.Equals(Path.GetFullPath(file), Path.GetFullPath(expected), StringComparison.OrdinalIgnoreCase))
            throw new AuthoringException("CAPTURE_PATH_MISMATCH", $"Capture '{alias}' must be stored at runtime path '{expected}'.");
    }

    private static bool IsWithin(string root, string path)
    {
        var fullRoot = Path.GetFullPath(root);
        var current = new DirectoryInfo(Path.GetFullPath(path));
        while (current != null && IsWithinLexically(fullRoot, current.FullName))
        {
            if ((current.Attributes & FileAttributes.ReparsePoint) != 0)
                throw new AuthoringException("WORKSPACE_LINK_NOT_ALLOWED", $"Workspace path '{current.FullName}' is a symbolic link or junction. Use a physical directory under the selected workspace.");
            current = current.Parent;
        }
        var relative = Path.GetRelativePath(fullRoot, path);
        return relative != ".." && !relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal)
            && !Path.IsPathRooted(relative);
    }

    private static bool IsWithinLexically(string root, string path)
    {
        var relative = Path.GetRelativePath(root, path);
        return relative != ".." && !relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal)
            && !Path.IsPathRooted(relative);
    }

    /// <summary>Resolves the application inventory configured by this Pixel runtime.</summary>
    public static string ResolveApplicationInventory(string pixelHome)
    {
        var settingsPath = Path.Combine(pixelHome, "appsettings.json");
        using var settings = JsonDocument.Parse(File.ReadAllText(settingsPath), new JsonDocumentOptions
            { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip });
        var root = settings.RootElement;
        if (root.TryGetProperty("applicationSettings", out var applicationSettings)) root = applicationSettings;
        var directory = root.TryGetProperty("applicationDirectory", out var configured)
            ? configured.GetString() : "Applications";
        if (string.IsNullOrWhiteSpace(directory)) directory = "Applications";
        return Path.GetFullPath(Path.Combine(pixelHome, directory));
    }

    private static List<string> ResolveConfiguredReferences(JsonElement configured, string pixelHome, string settingName)
    {
        var values = ReadStringArray(configured, settingName);
        return values.Select(value =>
        {
            var root = Path.GetFullPath(pixelHome);
            if (Path.IsPathRooted(value) && !Path.IsPathFullyQualified(value))
                throw new AuthoringException("RUNTIME_REFERENCE_PATH", $"Configured {settingName} reference uses a rooted but not fully qualified path: '{value}'. Use a PixelHome-relative path or a fully qualified path inside PixelHome.");
            var path = Path.GetFullPath(Path.IsPathRooted(value) ? value : Path.Combine(root, value));
            var relative = Path.GetRelativePath(root, path);
            if (Path.IsPathRooted(relative) || relative == ".." || relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal))
                throw new AuthoringException("RUNTIME_REFERENCE_PATH", $"Configured {settingName} reference escapes PixelHome: '{value}'.");
            if (!File.Exists(path))
                throw new AuthoringException("MISSING_RUNTIME_REFERENCE", $"Configured {settingName} reference is missing: {path}");
            return Relative(root, path);
        }).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
    }

    private static string[] ReadStringArray(JsonElement configured, string settingName)
    {
        if (configured.ValueKind != JsonValueKind.Array)
            throw new AuthoringException("RUNTIME_SETTINGS", $"Runtime setting '{settingName}' must be an array.");
        return configured.EnumerateArray().Select(value => value.GetString() ??
            throw new AuthoringException("RUNTIME_SETTINGS", $"Runtime setting '{settingName}' must contain only strings.")).ToArray();
    }

    private static string ResolveInstalledReference(string pixelHome, string fileName)
    {
        var match = EnumerateFilesWithoutLinks(pixelHome, fileName)
            .OrderBy(path => Path.GetFileName(Path.GetDirectoryName(path)) == Path.GetFileNameWithoutExtension(fileName) ||
                             Path.GetFileName(Path.GetDirectoryName(path)) == "Pixel.Automation.Web.Playwright.Components" ? 0 : 1)
            .ThenBy(path => path.Length).FirstOrDefault();
        if (match == null)
            throw new AuthoringException("MISSING_RUNTIME_REFERENCE", $"Installation is missing {fileName}.");
        return Relative(pixelHome, match);
    }

    private static void AddUnique(ICollection<string> references, string reference)
    {
        if (!references.Contains(reference, StringComparer.OrdinalIgnoreCase)) references.Add(reference);
    }
}

public sealed record ApplicationResource(string Alias, string Id, string Name, string File)
{
    public List<ScreenResource> Screens { get; init; } = [];
    public string Type { get; init; } = "";
}
public sealed record ScreenResource(string Name, string Id);
public sealed record ControlResource(string Alias, string ApplicationId, string Id, string Name, string Version, string File)
{
    public string? ScreenId { get; init; }
    public string Type { get; init; } = "unknown";
}




