namespace Pixel.Automation.Authoring;

/// <summary>Applies required project defaults before validation or native export.</summary>
public static class AutomationSpecDefaults
{
    private static DataSourceSpec EmptyDataSource() => new()
    {
        Key = "empty",
        Name = "Empty Data Source",
        RowType = "Pixel.Automation.Core.TestData.EmptyModel",
        Kind = "code",
        Code = "using System.Collections.Generic; using Pixel.Automation.Core.TestData; IEnumerable<EmptyModel> GetDataRows() { yield return new EmptyModel(); }"
    };

    /// <summary>True only for the compiler-inserted empty source; scaffolds may omit it but cannot carry test data.</summary>
    public static bool IsCanonicalEmptyDataSource(DataSourceSpec? source)
    {
        var canonical = EmptyDataSource();
        return source != null && source.Key == canonical.Key && source.Name == canonical.Name &&
            source.RowType == canonical.RowType && source.Kind == canonical.Kind && source.Code == canonical.Code &&
            source.Csv == null && source.Fields == null && source.Rows == null &&
            source.HasHeader == canonical.HasHeader && source.Delimiter == canonical.Delimiter;
    }

    public static List<DataSourceSpec> EnsureDefaultEmptyDataSource(IEnumerable<DataSourceSpec>? sources)
    {
        var result = sources?.ToList() ?? [];
        var matches = result.Select((source, index) => (source, index))
            .Where(item => string.Equals(item.source.Key, "empty", StringComparison.OrdinalIgnoreCase))
            .ToArray();
        if (matches.Length > 1)
            throw new AuthoringException("DEFAULT_EMPTY_SOURCE_DUPLICATE", "The reserved default data source key 'empty' can appear only once.");

        var canonical = EmptyDataSource();
        if (matches.Length == 1)
            result[matches[0].index] = canonical;
        else
            result.Insert(0, canonical);
        return result;
    }

    public static AutomationSpec WithDefaults(AutomationSpec source) => new()
    {
        SchemaVersion = source.SchemaVersion,
        Name = source.Name,
        Namespace = source.Namespace,
        Version = source.Version,
        Applications = source.Applications,
        DataModels = source.DataModels,
        DataSources = EnsureDefaultEmptyDataSource(source.DataSources),
        ScenarioEdits = source.ScenarioEdits,
        ScenarioChecks = source.ScenarioChecks,
        Initialization = source.Initialization,
        Setup = source.Setup,
        Teardown = source.Teardown,
        Fixtures = source.Fixtures
    };
}
