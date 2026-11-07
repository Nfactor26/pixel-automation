using System.Text.RegularExpressions;

namespace Pixel.Automation.Authoring;

public sealed class StepRequest
{
    public int SchemaVersion { get; set; } = 1;
    public string? ApplicationHint { get; set; }
    public Dictionary<string, string> ApplicationAliases { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, List<string>> ControlAliases { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public List<InstructionStep> Steps { get; set; } = [];
    public string? DataNotes { get; set; }
}

public sealed class InstructionStep
{
    public string InstructionId { get; set; } = "";
    public int Order { get; set; }
    public string Text { get; set; } = "";
    public string ControlIntent { get; set; } = "auto";
}

public sealed class ControlResolutionReport
{
    public int SchemaVersion { get; set; } = 1;
    public string Status { get; set; } = "clarify";
    public bool ClarificationRequired { get; set; }
    public string ApplicationStatus { get; set; } = "all-captured-applications";
    public List<object> ApplicationChoices { get; set; } = [];
    public List<InstructionResolution> Steps { get; set; } = [];
    public List<ResolvedControlCandidate> ModelContextControls { get; set; } = [];
}

public sealed class InstructionResolution
{
    public string InstructionId { get; set; } = "";
    public int Order { get; set; }
    public string Query { get; set; } = "";
    public string Status { get; set; } = "not-found";
    public string? Clarification { get; set; }
    public List<ResolvedControlCandidate> Candidates { get; set; } = [];
}

public sealed class ResolvedControlCandidate
{
    public string Alias { get; set; } = "";
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string Version { get; set; } = "";
    public string ApplicationAlias { get; set; } = "";
    public string ApplicationId { get; set; } = "";
    public string ApplicationName { get; set; } = "";
    public double MatchScore { get; set; }
}

/// <summary>Local, deterministic lexical retrieval over captured controls. Never invents aliases or locators.</summary>
public sealed class ControlCandidateResolver
{
    private static readonly HashSet<string> Ignored = new(StringComparer.OrdinalIgnoreCase)
    {
        "a", "an", "and", "are", "as", "at", "be", "button", "by", "captured", "check", "click", "control",
        "current", "data", "element", "else", "enabled", "fail", "failure", "field", "fill", "for", "from", "get",
        "has", "have", "hidden", "if", "in", "input", "is", "it", "label", "lbl", "locator", "of", "on",
        "otherwise", "press", "read", "repeat", "row", "set", "text", "the", "then", "to", "type", "value",
        "verify", "wait", "whether", "with", "visible", "textbox", "test", "txt", "btn", "once", "each"
    };

    private readonly AuthoringContext context;
    private readonly int topK;

    public ControlCandidateResolver(AuthoringContext context, int topK = 3)
    {
        this.context = context;
        if (topK is < 1 or > 10) throw new ArgumentOutOfRangeException(nameof(topK), "topK must be between 1 and 10.");
        this.topK = topK;
    }

    public ControlResolutionReport Resolve(StepRequest request)
    {
        Validate(request, context);
        var report = new ControlResolutionReport();
        var apps = ResolveApplications(request, report);
        if (report.ApplicationStatus == "not-found" || report.ApplicationStatus == "ambiguous")
        {
            report.ClarificationRequired = true;
            report.Status = "clarify";
            return report;
        }

        var appIds = apps.Select(a => a.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var resources = context.Controls.Where(c => appIds.Contains(c.ApplicationId))
            .Select(control => (Control: control, NameTerms: Terms(control.Name)))
            .ToArray();
        var aliases = request.ControlAliases
            .SelectMany(pair => pair.Value.Select(target => (Target: target, Terms: Terms(pair.Key))))
            .GroupBy(x => x.Target, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(group => group.Key, group => group.Select(x => x.Terms).ToArray(), StringComparer.OrdinalIgnoreCase);
        foreach (var step in request.Steps.OrderBy(s => s.Order))
        {
            var queryTerms = Terms(step.Text);
            var ranked = resources
                .Select(resource => new
                {
                    Control = resource.Control,
                    Score = Math.Max(Score(queryTerms, resource.NameTerms), AliasScore(queryTerms, aliases, resource.Control))
                })
                .Where(item => item.Score > 0)
                .OrderByDescending(item => item.Score)
                .ThenBy(item => item.Control.Name, StringComparer.OrdinalIgnoreCase)
                .ThenBy(item => item.Control.ApplicationId, StringComparer.OrdinalIgnoreCase)
                .ThenBy(item => item.Control.Version, StringComparer.OrdinalIgnoreCase)
                .Take(topK)
                .ToArray();
            var result = new InstructionResolution
            {
                InstructionId = step.InstructionId,
                Order = step.Order,
                Query = step.Text
            };
            if (step.ControlIntent.Equals("none", StringComparison.OrdinalIgnoreCase) ||
                (step.ControlIntent.Equals("auto", StringComparison.OrdinalIgnoreCase) && ranked.Length == 0 && !MayRequireControl(step.Text)))
            {
                result.Status = "no-control-reference";
                report.Steps.Add(result);
                continue;
            }
            if (ranked.Length == 0)
            {
                result.Status = "not-found";
                result.Clarification = "No captured control name matched this step with enough confidence. Ask the user to select or capture the control.";
            }
            else
            {
                var lead = ranked[0];
                var margin = ranked.Length > 1 ? lead.Score - ranked[1].Score : lead.Score;
                var clearMatch = lead.Score >= 0.80 && margin >= 0.15;
                result.Status = clearMatch ? "matched" : "ambiguous";
                if (!clearMatch)
                    result.Clarification = lead.Score < 0.55
                        ? "The captured-name overlap is weak. Ask the user to confirm the control or provide its captured name."
                        : "Several captured controls are plausible. Ask the user to choose; do not select one automatically.";
                var plausible = ranked.Where(x => x.Score >= Math.Max(0.4, lead.Score - 0.3)).DefaultIfEmpty(lead).ToArray();
                result.Candidates = (clearMatch ? new[] { lead } : plausible)
                    .Select(x => ToCandidate(x.Control, x.Score)).ToList();
            }
            report.Steps.Add(result);
        }

        report.ModelContextControls = report.Steps.SelectMany(s => s.Candidates)
            .DistinctBy(c => c.Alias, StringComparer.OrdinalIgnoreCase)
            .ToList();
        report.ClarificationRequired = report.Steps.Any(s => s.Status is "not-found" or "ambiguous");
        report.Status = report.ClarificationRequired ? "clarify" : "resolved";
        return report;
    }

    private List<ApplicationResource> ResolveApplications(StepRequest request, ControlResolutionReport report)
    {
        var hint = request.ApplicationHint;
        if (string.IsNullOrWhiteSpace(hint))
        {
            report.ApplicationStatus = "all-captured-applications";
            return context.Applications;
        }
        var exact = context.Applications.Where(a =>
            EqualsText(a.Alias, hint) || EqualsText(a.Id, hint) || EqualsText(a.Name, hint) ||
            request.ApplicationAliases.Any(pair => EqualsText(pair.Key, hint) && EqualsText(a.Id, pair.Value))).ToList();
        if (exact.Count == 1)
        {
            report.ApplicationStatus = "matched";
            return exact;
        }
        if (exact.Count > 1)
        {
            report.ApplicationStatus = "ambiguous";
            report.ApplicationChoices = exact.Select(ToApplicationChoice).ToList();
            return [];
        }
        report.ApplicationStatus = "not-found";
        report.ApplicationChoices = context.Applications.Select(ToApplicationChoice).ToList();
        return [];
    }

    private static object ToApplicationChoice(ApplicationResource app) => new { app.Alias, app.Id, app.Name };

    private ResolvedControlCandidate ToCandidate(ControlResource control, double score)
    {
        var app = context.Applications.Single(a => a.Id.Equals(control.ApplicationId, StringComparison.OrdinalIgnoreCase));
        return new ResolvedControlCandidate
        {
            Alias = control.Alias,
            Id = control.Id,
            Name = control.Name,
            Version = control.Version,
            ApplicationAlias = app.Alias,
            ApplicationId = app.Id,
            ApplicationName = app.Name,
            MatchScore = Math.Round(score, 3)
        };
    }

    private static double Score(HashSet<string> query, HashSet<string> name)
    {
        if (query.Count == 0 || name.Count == 0) return 0;
        var overlap = query.Intersect(name, StringComparer.OrdinalIgnoreCase).Count();
        // The step contains action, data, and assertion words in addition to a control
        // reference. Score how much of the captured name is present, not what fraction
        // of the whole sentence happens to be a name.
        return (double)overlap / name.Count;
    }

    private static double AliasScore(HashSet<string> query, Dictionary<string, HashSet<string>[]> aliases, ControlResource control)
    {
        if (aliases.TryGetValue(control.Alias, out var byAlias))
            return byAlias.Select(aliasTerms => Score(query, aliasTerms)).DefaultIfEmpty(0).Max();
        if (aliases.TryGetValue(control.Id, out var byId))
            return byId.Select(aliasTerms => Score(query, aliasTerms)).DefaultIfEmpty(0).Max();
        return 0;
    }

    private static HashSet<string> Terms(string text)
    {
        var separated = Regex.Replace(text, "([a-z0-9])([A-Z])", "$1 $2");
        return Regex.Matches(separated.ToLowerInvariant(), "[a-z0-9]+")
            .Select(m => m.Value)
            .Select(token => token == "exactly" ? "exact" : token)
            .Where(token => token.Length > 1 && !Ignored.Contains(token))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
    }

    private static bool EqualsText(string left, string right) => left.Equals(right.Trim(), StringComparison.OrdinalIgnoreCase);

    private static bool MayRequireControl(string text) => Regex.IsMatch(text,
        @"\b(captured|button|field|control|element|input|textbox|checkbox|click|fill|type|wait|assert|verify|select|hover|press|check)\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private static void Validate(StepRequest request, AuthoringContext context)
    {
        if (request.SchemaVersion != 1) throw new AuthoringException("STEP_REQUEST_VERSION", "Only step request schema version 1 is supported.");
        if (request.Steps.Count == 0) throw new AuthoringException("STEP_REQUEST_EMPTY", "At least one ordered user step is required.");
        if (request.Steps.Any(s => string.IsNullOrWhiteSpace(s.InstructionId) || string.IsNullOrWhiteSpace(s.Text) || s.Order < 1))
            throw new AuthoringException("STEP_REQUEST_INVALID", "Every step needs a non-empty instructionId, text, and positive order.");
        if (request.Steps.Any(s => s.ControlIntent is not ("auto" or "required" or "none")))
            throw new AuthoringException("STEP_REQUEST_INVALID", "controlIntent must be auto, required, or none.");
        if (request.Steps.Select(s => s.Order).Distinct().Count() != request.Steps.Count ||
            request.Steps.Select(s => s.InstructionId).Distinct(StringComparer.Ordinal).Count() != request.Steps.Count)
            throw new AuthoringException("STEP_REQUEST_DUPLICATE", "Step orders and instruction IDs must be unique.");
        if (request.Steps.Select(s => s.Order).Order().Where((order, index) => order != index + 1).Any())
            throw new AuthoringException("STEP_REQUEST_ORDER", "Step order values must be contiguous starting at 1.");
        var applicationIds = context.Applications.Select(a => a.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (request.ApplicationAliases.Any(alias => !applicationIds.Contains(alias.Value)))
            throw new AuthoringException("APPLICATION_ALIAS_TARGET", "Every application alias must map to a captured application ID.");
        var controlIds = context.Controls.SelectMany(c => new[] { c.Alias, c.Id }).ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (request.ControlAliases.Any(pair => string.IsNullOrWhiteSpace(pair.Key) || pair.Value.Count == 0 || pair.Value.Any(target => !controlIds.Contains(target))))
            throw new AuthoringException("CONTROL_ALIAS_TARGET", "Every control alias must map to one or more exact captured control aliases or IDs.");
    }
}
