namespace Pixel.Automation.Authoring;

internal static class ProvenanceMetadata
{
    public static Dictionary<string, StepOrigin> Read(string project, string version,
        IReadOnlySet<string> nativeComponentIds)
    {
        var versionDirectory = Path.Combine(project, version);
        var migrated = File.Exists(Path.Combine(versionDirectory, ".pixel-authoring-metadata-migrated"));
        var paths = new[]
        {
            Path.Combine(project, "provenance.json"),
            Path.Combine(versionDirectory, "provenance.json"),
            Path.Combine(versionDirectory, "Temp", "provenance.json")
        };
        var result = new Dictionary<string, StepOrigin>(StringComparer.Ordinal);
        foreach (var path in paths.Skip(migrated ? 2 : 0).Where(File.Exists))
            foreach (var pair in SpecJson.Read<Dictionary<string, StepOrigin>>(path))
                if ((pair.Value.Version == null || pair.Value.Version == version) &&
                    nativeComponentIds.Contains(pair.Value.ComponentId))
                    result[pair.Key] = pair.Value;
        return result;
    }
}
