namespace Pixel.Automation.Authoring;

public sealed class AuthoringAliasRegistry
{
    public int SchemaVersion { get; set; } = 1;
    public Dictionary<string, string> Applications { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, List<string>> Controls { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    public static AuthoringAliasRegistry Load(string path) => File.Exists(path)
        ? SpecJson.Read<AuthoringAliasRegistry>(path)
        : new AuthoringAliasRegistry();

    public void Save(string path) => SpecJson.Write(path, this);

    public void Apply(StepRequest request)
    {
        foreach (var (alias, appId) in Applications) request.ApplicationAliases[alias] = appId;
        foreach (var (alias, targets) in Controls)
        {
            if (!request.ControlAliases.TryGetValue(alias, out var requestTargets))
                request.ControlAliases[alias] = requestTargets = [];
            foreach (var target in targets)
                if (!requestTargets.Contains(target, StringComparer.OrdinalIgnoreCase)) requestTargets.Add(target);
        }
    }

    public void SetApplication(string alias, string applicationId, AuthoringContext context)
    {
        if (string.IsNullOrWhiteSpace(alias) || !context.Applications.Any(app => app.Id.Equals(applicationId, StringComparison.OrdinalIgnoreCase)))
            throw new AuthoringException("APPLICATION_ALIAS_TARGET", "Alias must map to a non-empty name and an existing captured application ID.");
        Applications[alias.Trim()] = applicationId;
    }

    public void SetControl(string alias, string target, AuthoringContext context)
    {
        if (string.IsNullOrWhiteSpace(alias) || !context.Controls.Any(control =>
            control.Alias.Equals(target, StringComparison.OrdinalIgnoreCase) || control.Id.Equals(target, StringComparison.OrdinalIgnoreCase)))
            throw new AuthoringException("CONTROL_ALIAS_TARGET", "Alias must map to a non-empty name and an existing captured control alias or ID.");
        if (!Controls.TryGetValue(alias.Trim(), out var targets)) Controls[alias.Trim()] = targets = [];
        if (!targets.Contains(target, StringComparer.OrdinalIgnoreCase)) targets.Add(target);
    }

    public bool Remove(string kind, string alias) => kind switch
    {
        "application" => Applications.Remove(alias),
        "control" => Controls.Remove(alias),
        _ => throw new ArgumentException("Alias kind must be application or control.", nameof(kind))
    };
}
