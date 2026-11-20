using System.Diagnostics;
using System.Text.Json;

namespace Pixel.Automation.Authoring;

public sealed record CatalogDiscoveryResult(
    AuthoringContext Context,
    int ApplicationsEnumerated,
    int ApplicationsParsed,
    int CaptureFilesEnumerated,
    int CaptureFilesParsed,
    int CacheEntriesWritten,
    bool CacheFileWritten,
    IReadOnlyList<string> MissingApplicationIds,
    long ElapsedMilliseconds);

/// <summary>Incremental, installation-relative catalog metadata cache.</summary>
public static class CatalogDiscoveryService
{
    private const int CacheFormatVersion = 1;

    public static CatalogDiscoveryResult Discover(string pixelHome, string applicationsDirectory,
        string? cacheFile = null, IReadOnlyCollection<string>? applicationIds = null, bool forceRefresh = false)
    {
        var timer = Stopwatch.StartNew();
        var requested = NormalizeScope(applicationIds); // Validate IDs before any ID-derived path is built.
        var context = new AuthoringContext
        {
            PixelHome = Path.GetFullPath(pixelHome),
            ApplicationsDirectory = Path.GetFullPath(applicationsDirectory)
        };
        if (!Directory.Exists(context.PixelHome) || !Directory.Exists(context.ApplicationsDirectory))
            throw new AuthoringException("CONTEXT_DIRECTORY", "Pixel installation and application directories must exist.");
        context.ValidateWorkspaceBoundary();
        var inventoryRelative = AuthoringContext.Relative(context.PixelHome, context.ApplicationsDirectory);
        GuardCachePath(cacheFile);
        var manifest = LoadManifest(cacheFile, inventoryRelative);
        var appFiles = requested == null
            ? AuthoringContext.EnumerateFilesWithoutLinks(context.ApplicationsDirectory, "*.app")
                .OrderBy(path => path, StringComparer.OrdinalIgnoreCase)
                .Select(path =>
                {
                    var id = NormalizeNativeIdIfGuid(Path.GetFileNameWithoutExtension(path));
                    return new AppFileCandidate(path, id, id == null ? null : LoadApplicationCache(cacheFile, context, id));
                }).ToArray()
            : ResolveScopedAppFiles(context, requested, cacheFile);

        var appsParsed = 0;
        var capturesEnumerated = 0;
        var capturesParsed = 0;
        var entriesWritten = 0;
        var found = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var candidate in appFiles)
        {
            var expectedId = candidate.ApplicationId;
            if (candidate.Path == null)
                throw new AuthoringException("CATALOG_APPLICATION_UNAVAILABLE", $"Requested application '{expectedId}' is missing from the configured inventory.");
            var full = Path.GetFullPath(candidate.Path);
            EnsureContainedBeforeRead(context.ApplicationsDirectory, full);
            var filenameId = Path.GetFileNameWithoutExtension(full);
            var directoryId = Path.GetFileName(Path.GetDirectoryName(full));
            if (requested != null && (!string.Equals(expectedId, filenameId, StringComparison.OrdinalIgnoreCase) ||
                                      !string.Equals(expectedId, directoryId, StringComparison.OrdinalIgnoreCase)))
                throw new AuthoringException("CATALOG_APPLICATION_ID_MISMATCH",
                    $"Application file '{full}' is not stored under any requested native application ID.");
            var cached = candidate.Cache;
            var relative = AuthoringContext.Relative(context.PixelHome, full);
            var stamp = Stamp(full);
            var changed = cached == null || !PathsEqual(cached.ApplicationPath, relative) ||
                          cached.FileSize != stamp.Size || cached.LastWriteUtcTicks != stamp.LastWriteUtcTicks;
            CachedApplication app;
            if (cached != null && !changed && !forceRefresh) app = Copy(cached);
            else
            {
                app = ParseApplication(full, relative, stamp);
                appsParsed++;
            }

            // The embedded ID is authoritative. Reject a file placed under a different native ID
            // before its metadata can enter a cache or a context can be published.
            if (!Guid.TryParse(app.ApplicationId, out var embeddedGuid) ||
                !string.Equals(embeddedGuid.ToString("D"), filenameId, StringComparison.OrdinalIgnoreCase) ||
                !string.Equals(filenameId, directoryId, StringComparison.OrdinalIgnoreCase) ||
                (requested != null && !requested.Contains(embeddedGuid.ToString("D"), StringComparer.OrdinalIgnoreCase)))
                throw new AuthoringException("CATALOG_APPLICATION_ID_MISMATCH",
                    $"Application file '{full}' declares native ID '{app.ApplicationId}', which does not match its native folder/file ID or requested scope.");
            app.ApplicationId = embeddedGuid.ToString("D");
            found.Add(app.ApplicationId);

            if (requested != null && app.IsDeleted)
                throw new AuthoringException("CATALOG_APPLICATION_UNAVAILABLE", $"Requested application '{app.ApplicationId}' is soft-deleted in '{full}'.");
            if (requested != null && !app.IsSupported)
                throw new AuthoringException("CATALOG_APPLICATION_UNAVAILABLE", $"Requested application '{app.ApplicationId}' is unsupported (native type '{app.Type}').");

            if (!app.IsDeleted && app.IsSupported)
            {
                app.Captures = ReadCaptures(context, full, app, cached?.Captures ?? [], forceRefresh,
                    ref capturesEnumerated, ref capturesParsed);
                AddToContext(context, app);
            }
            if (WriteApplicationCache(cacheFile, app)) entriesWritten++;
        }

        var missing = requested == null ? [] : requested.Where(id => !found.Contains(id)).ToList();
        context.Applications = context.Applications.OrderBy(app => app.Id, StringComparer.OrdinalIgnoreCase).ToList();
        context.Controls = context.Controls.OrderBy(control => control.ApplicationId, StringComparer.OrdinalIgnoreCase)
            .ThenBy(control => control.Id, StringComparer.OrdinalIgnoreCase)
            .ThenBy(control => control.Version, StringComparer.OrdinalIgnoreCase).ToList();
        context.ValidateWorkspaceBoundary();
        var manifestWritten = WriteManifestIfChanged(cacheFile, inventoryRelative);
        timer.Stop();
        return new(context, appFiles.Length, appsParsed, capturesEnumerated, capturesParsed,
            entriesWritten, manifestWritten, missing, timer.ElapsedMilliseconds);
    }

    private static string[]? NormalizeScope(IReadOnlyCollection<string>? ids)
    {
        if (ids == null) return null;
        var values = new List<string>(ids.Count);
        foreach (var raw in ids)
        {
            if (string.IsNullOrWhiteSpace(raw) || !Guid.TryParse(raw.Trim(), out var parsed))
                throw new AuthoringException("CATALOG_SCOPE_INVALID", $"Application ID '{raw}' is not a native GUID.");
            values.Add(parsed.ToString("D"));
        }
        if (values.Count == 0 || values.Distinct(StringComparer.OrdinalIgnoreCase).Count() != values.Count)
            throw new AuthoringException("CATALOG_SCOPE_INVALID", "Specify one or more distinct native GUIDs in --application-ids.");
        return values.ToArray();
    }

    private static string? NormalizeNativeIdIfGuid(string value) => Guid.TryParse(value, out var id) ? id.ToString("D") : null;

    private static AppFileCandidate[] ResolveScopedAppFiles(AuthoringContext context, string[] ids, string? cacheFile)
    {
        var result = new List<AppFileCandidate>();
        foreach (var id in ids)
        {
            var cached = LoadApplicationCache(cacheFile, context, id); // Only the selected app cache is opened.
            var path = cached == null ? Path.Combine(context.ApplicationsDirectory, id, id + ".app") :
                ResolveRelative(context.PixelHome, cached.ApplicationPath);
            if (!File.Exists(path)) { result.Add(new(null, id, cached)); continue; }
            EnsureContainedBeforeRead(context.ApplicationsDirectory, path);
            result.Add(new(path, id, cached));
        }
        return result.ToArray();
    }

    private static CachedApplication ParseApplication(string path, string relativePath, StampInfo stamp)
    {
        using var document = JsonDocument.Parse(File.ReadAllText(path));
        var root = document.RootElement;
        var details = root.GetProperty("ApplicationDetails");
        var type = details.GetProperty("$type").GetString() ?? "";
        var id = details.GetProperty("ApplicationId").GetString() ?? "";
        if (string.IsNullOrWhiteSpace(id))
            throw new AuthoringException("CATALOG_APPLICATION_INVALID", $"Application file '{path}' has no native application ID.");
        var screens = root.TryGetProperty("Screens", out var screenArray) && screenArray.ValueKind == JsonValueKind.Array
            ? screenArray.EnumerateArray().Select(screen => new CachedScreen
            {
                Name = screen.GetProperty("ScreenName").GetString() ?? "",
                Id = screen.GetProperty("ScreenId").GetString() ?? "",
                AvailableControls = screen.TryGetProperty("AvailableControls", out var available) && available.ValueKind == JsonValueKind.Array
                    ? available.EnumerateArray().Select(item => item.GetString() ?? "").ToList() : []
            }).ToList() : [];
        return new CachedApplication
        {
            ApplicationId = id, ApplicationPath = relativePath, FileSize = stamp.Size,
            LastWriteUtcTicks = stamp.LastWriteUtcTicks, Name = details.GetProperty("ApplicationName").GetString() ?? "",
            Type = type, IsDeleted = root.TryGetProperty("IsDeleted", out var deleted) && deleted.ValueKind == JsonValueKind.True,
            IsSupported = type.Contains("Pixel.Automation.Web.Playwright.Components.WebApplication,") ||
                          type.Contains("Pixel.Automation.UIA.Components.WinApplication,"), Screens = screens
        };
    }

    private static List<CachedCapture> ReadCaptures(AuthoringContext context, string appFile, CachedApplication app,
        IReadOnlyList<CachedCapture> previous, bool force, ref int enumerated, ref int parsed)
    {
        var directory = Path.Combine(Path.GetDirectoryName(appFile)!, "Controls");
        if (!Directory.Exists(directory) || AuthoringContext.IsReparsePoint(directory)) return [];
        var oldByPath = previous.ToDictionary(item => item.CapturePath, StringComparer.OrdinalIgnoreCase);
        var result = new List<CachedCapture>();
        foreach (var file in AuthoringContext.EnumerateFilesWithoutLinks(directory, "*.dat").OrderBy(path => path, StringComparer.OrdinalIgnoreCase))
        {
            enumerated++;
            var full = Path.GetFullPath(file);
            EnsureContainedBeforeRead(context.ApplicationsDirectory, full);
            var relative = AuthoringContext.Relative(context.PixelHome, full);
            var stamp = Stamp(full);
            if (!force && oldByPath.TryGetValue(relative, out var old) && old.FileSize == stamp.Size && old.LastWriteUtcTicks == stamp.LastWriteUtcTicks)
                result.Add(old);
            else { result.Add(ParseCapture(full, relative, stamp)); parsed++; }
        }
        foreach (var capture in result)
            AuthoringContext.ValidateCapturePath(context.ApplicationsDirectory, ResolveRelative(context.PixelHome, capture.CapturePath),
                app.ApplicationId, capture.ControlId, capture.Version, app.ApplicationId + "/" + capture.ControlId + "@" + capture.Version);
        return result;
    }

    private static CachedCapture ParseCapture(string path, string relativePath, StampInfo stamp)
    {
        using var document = JsonDocument.Parse(File.ReadAllText(path));
        var root = document.RootElement;
        var details = root.TryGetProperty("ControlDetails", out var nativeDetails) ? nativeDetails : default;
        var type = details.ValueKind == JsonValueKind.Object && details.TryGetProperty("$type", out var typeElement)
            ? typeElement.GetString() ?? "unknown" : "unknown";
        return new CachedCapture
        {
            CapturePath = relativePath, FileSize = stamp.Size, LastWriteUtcTicks = stamp.LastWriteUtcTicks,
            ControlId = root.GetProperty("ControlId").GetString() ?? "", Version = root.GetProperty("Version").GetString() ?? "",
            Name = root.GetProperty("ControlName").GetString() ?? "", Type = type,
            IsDeleted = root.TryGetProperty("IsDeleted", out var deleted) && deleted.ValueKind == JsonValueKind.True
        };
    }

    private static void AddToContext(AuthoringContext context, CachedApplication app)
    {
        var appPath = ResolveRelative(context.PixelHome, app.ApplicationPath);
        context.Applications.Add(new(app.ApplicationId, app.ApplicationId, app.Name, appPath)
        { Screens = app.Screens.Select(screen => new ScreenResource(screen.Name, screen.Id)).ToList(), Type = app.Type });
        foreach (var capture in app.Captures.Where(item => !item.IsDeleted))
        {
            var screen = app.Screens.FirstOrDefault(item => item.AvailableControls.Contains(capture.ControlId, StringComparer.Ordinal));
            context.Controls.Add(new(app.ApplicationId + "/" + capture.ControlId + "@" + capture.Version,
                app.ApplicationId, capture.ControlId, capture.Name, capture.Version, ResolveRelative(context.PixelHome, capture.CapturePath))
            { ScreenId = screen?.Id, Type = capture.Type });
        }
    }

    private static Manifest LoadManifest(string? path, string relativeInventory)
    {
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path)) return new() { ApplicationsDirectory = relativeInventory };
        GuardNoLinks(path);
        Manifest manifest;
        try { manifest = SpecJson.Read<Manifest>(path); }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException or AuthoringException)
        { throw new AuthoringException("CATALOG_CACHE_INVALID", $"Cannot load catalog cache manifest '{path}': {ex.GetBaseException().Message}"); }
        if (manifest.FormatVersion != CacheFormatVersion)
            throw new AuthoringException("CATALOG_CACHE_VERSION", $"Catalog cache format {manifest.FormatVersion} is unsupported; expected {CacheFormatVersion}. Rebuild the catalog cache.");
        if (!PathsEqual(manifest.ApplicationsDirectory, relativeInventory))
            throw new AuthoringException("CATALOG_CACHE_INVENTORY_MISMATCH", $"Catalog cache inventory '{manifest.ApplicationsDirectory}' does not match configured inventory '{relativeInventory}'. Use a separate catalog directory or rebuild its cache.");
        return manifest;
    }

    private static CachedApplication? LoadApplicationCache(string? manifestPath, AuthoringContext context, string id)
    {
        if (string.IsNullOrWhiteSpace(manifestPath)) return null;
        var path = AppCachePath(manifestPath, id);
        GuardNoLinks(path);
        if (!File.Exists(path)) return null;
        CachedApplication app;
        try { app = SpecJson.Read<CachedApplication>(path); }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException or AuthoringException)
        { throw new AuthoringException("CATALOG_CACHE_INVALID", $"Cannot load metadata cache for application '{id}': {ex.GetBaseException().Message}"); }
        if (!string.Equals(app.ApplicationId, id, StringComparison.OrdinalIgnoreCase) || app.Screens == null || app.Captures == null)
            throw new AuthoringException("CATALOG_CACHE_INVALID", $"Per-application cache '{path}' has invalid ownership or metadata.");
        var appPath = ResolveRelative(context.PixelHome, app.ApplicationPath);
        if (!IsLexicallyWithin(context.ApplicationsDirectory, appPath) || !Path.GetExtension(appPath).Equals(".app", StringComparison.OrdinalIgnoreCase))
            throw new AuthoringException("CATALOG_CACHE_INVALID", $"Cached application path '{app.ApplicationPath}' is outside the configured inventory.");
        var capturePaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var capture in app.Captures)
        {
            var capturePath = ResolveRelative(context.PixelHome, capture.CapturePath);
            if (!capturePaths.Add(capture.CapturePath) || !IsLexicallyWithin(context.ApplicationsDirectory, capturePath))
                throw new AuthoringException("CATALOG_CACHE_INVALID", $"Cached capture path '{capture.CapturePath}' is invalid or outside the configured inventory.");
            AuthoringContext.ValidateCapturePath(context.ApplicationsDirectory, capturePath, app.ApplicationId,
                capture.ControlId, capture.Version, app.ApplicationId + "/" + capture.ControlId + "@" + capture.Version);
        }
        return app;
    }

    private static void EnsureContainedBeforeRead(string inventory, string path)
    {
        if (!IsWithin(inventory, path))
            throw new AuthoringException("CATALOG_PATH_OUTSIDE_INVENTORY", $"Application resource '{path}' is outside configured inventory '{inventory}'.");
    }

    private static string AppCachePath(string manifestPath, string id) =>
        Path.Combine(Path.GetDirectoryName(Path.GetFullPath(manifestPath))!, "catalog-cache-apps", id + ".json");

    private static void GuardCachePath(string? manifestPath)
    {
        if (string.IsNullOrWhiteSpace(manifestPath)) return;
        GuardNoLinks(manifestPath);
        GuardNoLinks(Path.Combine(Path.GetDirectoryName(Path.GetFullPath(manifestPath))!, "catalog-cache-apps"));
    }

    private static void GuardNoLinks(string path)
    {
        for (var current = Path.GetFullPath(path); !string.IsNullOrEmpty(current); current = Path.GetDirectoryName(current)!)
        {
            if ((File.Exists(current) || Directory.Exists(current)) &&
                (File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0)
                throw new AuthoringException("CATALOG_OUTPUT_LINK_NOT_ALLOWED", $"Catalog path '{current}' is a symbolic link or junction.");
            var parent = Path.GetDirectoryName(current);
            if (parent == current) break;
        }
    }

    private static bool WriteApplicationCache(string? manifestPath, CachedApplication app)
    {
        if (string.IsNullOrWhiteSpace(manifestPath)) return false;
        var path = AppCachePath(manifestPath, app.ApplicationId);
        GuardNoLinks(path);
        return WriteIfChanged(path, SpecJson.Serialize(app));
    }

    private static bool WriteManifestIfChanged(string? path, string inventoryRelative)
    {
        if (string.IsNullOrWhiteSpace(path)) return false;
        GuardNoLinks(path);
        return WriteIfChanged(path, SpecJson.Serialize(new Manifest { ApplicationsDirectory = inventoryRelative }));
    }

    private static bool WriteIfChanged(string path, string json)
    {
        if (File.Exists(path) && string.Equals(File.ReadAllText(path), json, StringComparison.Ordinal)) return false;
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        var temp = path + ".tmp-" + Guid.NewGuid().ToString("N");
        File.WriteAllText(temp, json);
        if (File.Exists(path)) File.Move(temp, path, overwrite: true); else File.Move(temp, path);
        return true;
    }

    private static string ResolveRelative(string root, string relative)
    {
        if (string.IsNullOrWhiteSpace(relative) || Path.IsPathRooted(relative))
            throw new AuthoringException("CATALOG_CACHE_INVALID", $"Cached path '{relative}' must be relative to PixelHome.");
        var full = Path.GetFullPath(Path.Combine(root, relative.Replace('/', Path.DirectorySeparatorChar)));
        if (!IsLexicallyWithin(root, full)) throw new AuthoringException("CATALOG_CACHE_INVALID", $"Cached path '{relative}' escapes PixelHome.");
        return full;
    }

    private static bool IsWithin(string root, string path)
    {
        var fullRoot = Path.GetFullPath(root); var fullPath = Path.GetFullPath(path);
        if (!IsLexicallyWithin(fullRoot, fullPath)) return false;
        var current = fullPath;
        while (IsLexicallyWithin(fullRoot, current))
        {
            if ((File.Exists(current) || Directory.Exists(current)) && (File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0)
                throw new AuthoringException("WORKSPACE_LINK_NOT_ALLOWED", $"Catalog resource path '{current}' contains a symbolic link or junction.");
            if (string.Equals(current.TrimEnd(Path.DirectorySeparatorChar), fullRoot.TrimEnd(Path.DirectorySeparatorChar), StringComparison.OrdinalIgnoreCase)) break;
            current = Path.GetDirectoryName(current)!;
        }
        return true;
    }
    private static bool IsLexicallyWithin(string root, string path)
    {
        var relative = Path.GetRelativePath(Path.GetFullPath(root), Path.GetFullPath(path));
        return !Path.IsPathRooted(relative) && relative != ".." && !relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal);
    }
    private static StampInfo Stamp(string path) { var info = new FileInfo(path); return new(info.Length, info.LastWriteTimeUtc.Ticks); }
    private static CachedApplication Copy(CachedApplication app) => new()
    {
        ApplicationId = app.ApplicationId, ApplicationPath = app.ApplicationPath, FileSize = app.FileSize,
        LastWriteUtcTicks = app.LastWriteUtcTicks, Name = app.Name, Type = app.Type, IsDeleted = app.IsDeleted,
        IsSupported = app.IsSupported, Screens = app.Screens, Captures = app.Captures
    };
    private static bool PathsEqual(string left, string right) => string.Equals(NormalizePath(left), NormalizePath(right), StringComparison.OrdinalIgnoreCase);
    private static string NormalizePath(string path)
    {
        var normalized = path.Replace('\\', '/');
        while (normalized.StartsWith("./", StringComparison.Ordinal)) normalized = normalized[2..];
        return normalized;
    }

    private sealed record StampInfo(long Size, long LastWriteUtcTicks);
    private sealed record AppFileCandidate(string? Path, string? ApplicationId, CachedApplication? Cache);
    private sealed class Manifest { public int FormatVersion { get; set; } = CacheFormatVersion; public string ApplicationsDirectory { get; set; } = ""; }
    private sealed class CachedApplication
    {
        public string ApplicationId { get; set; } = ""; public string ApplicationPath { get; set; } = "";
        public long FileSize { get; set; } public long LastWriteUtcTicks { get; set; } public string Name { get; set; } = "";
        public string Type { get; set; } = ""; public bool IsDeleted { get; set; } public bool IsSupported { get; set; }
        public List<CachedScreen> Screens { get; set; } = []; public List<CachedCapture> Captures { get; set; } = [];
    }
    private sealed class CachedScreen { public string Name { get; set; } = ""; public string Id { get; set; } = ""; public List<string> AvailableControls { get; set; } = []; }
    private sealed class CachedCapture
    {
        public string CapturePath { get; set; } = ""; public long FileSize { get; set; } public long LastWriteUtcTicks { get; set; }
        public string ControlId { get; set; } = ""; public string Version { get; set; } = ""; public string Name { get; set; } = "";
        public string Type { get; set; } = "unknown"; public bool IsDeleted { get; set; }
    }
}
