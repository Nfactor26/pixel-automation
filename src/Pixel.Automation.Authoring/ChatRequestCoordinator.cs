namespace Pixel.Automation.Authoring;

public sealed class ChatTurnPreparation
{
    public int SchemaVersion { get; set; } = 1;
    public string Status { get; set; } = "clarify";
    public bool ClarificationRequired { get; set; }
    public ControlResolutionReport Resolution { get; set; } = new();
    public ModelAuthoringInput? ModelInput { get; set; }
}

public sealed class ModelAuthoringInput
{
    public int SchemaVersion { get; set; } = 1;
    public List<InstructionStep> Steps { get; set; } = [];
    public string? DataNotes { get; set; }
    public List<ApplicationResource> Applications { get; set; } = [];
    public List<ResolvedControlCandidate> Controls { get; set; } = [];
}

/// <summary>Prepares chat input only after captured-resource resolution succeeds.</summary>
public sealed class ChatRequestCoordinator(AuthoringContext context, ControlCandidateResolver resolver)
{
    public ChatTurnPreparation Prepare(StepRequest request, AuthoringAliasRegistry aliases)
    {
        aliases.Apply(request);
        var resolution = resolver.Resolve(request);
        var result = new ChatTurnPreparation
        {
            Status = resolution.Status,
            ClarificationRequired = resolution.ClarificationRequired,
            Resolution = resolution
        };
        if (resolution.ClarificationRequired) return result;

        var applicationIds = resolution.ModelContextControls.Select(c => c.ApplicationId)
            .Concat(ResolveHintedApplication(request))
            .Distinct(StringComparer.OrdinalIgnoreCase).ToHashSet(StringComparer.OrdinalIgnoreCase);
        result.ModelInput = new ModelAuthoringInput
        {
            Steps = request.Steps.OrderBy(s => s.Order).ToList(),
            DataNotes = request.DataNotes,
            Applications = context.Applications.Where(app => applicationIds.Contains(app.Id)).ToList(),
            Controls = resolution.ModelContextControls
        };
        return result;
    }

    private IEnumerable<string> ResolveHintedApplication(StepRequest request)
    {
        var hint = request.ApplicationHint;
        if (string.IsNullOrWhiteSpace(hint)) return [];
        var app = context.Applications.SingleOrDefault(a =>
            a.Id.Equals(hint, StringComparison.OrdinalIgnoreCase) ||
            a.Alias.Equals(hint, StringComparison.OrdinalIgnoreCase) ||
            a.Name.Equals(hint, StringComparison.OrdinalIgnoreCase) ||
            request.ApplicationAliases.Any(pair => pair.Key.Equals(hint, StringComparison.OrdinalIgnoreCase) && pair.Value.Equals(a.Id, StringComparison.OrdinalIgnoreCase)));
        return app == null ? [] : [app.Id];
    }
}
