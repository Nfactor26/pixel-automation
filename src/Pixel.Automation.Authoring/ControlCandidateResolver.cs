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
    public Dictionary<string, string> ControlVersionPins { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, string> NativeControlVersionPins { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public string? ScreenHint { get; set; }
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
    public string? DiagnosticCode { get; set; }
    public List<ResolvedControlCandidate> Candidates { get; set; } = [];
    public CaptureRequest? CaptureRequest { get; set; }
}

public sealed class CaptureRequest
{
    public string Application { get; set; } = "";
    public string? Screen { get; set; }
    public string TargetDescription { get; set; } = "";
    public string BlockedStepKey { get; set; } = "";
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
    public string ControlType { get; set; } = "unknown";
    public string? ScreenName { get; set; }
    public string? ScreenId { get; set; }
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
        (ApplicationResource App, ScreenResource Screen)? selectedScreen = null;
        if (!string.IsNullOrWhiteSpace(request.ScreenHint))
        {
            var screens = apps.SelectMany(app => app.Screens.Select(screen => (App: app, Screen: screen))).ToArray();
            var exact = screens.Where(x => x.Screen.Id.Equals(request.ScreenHint.Trim(), StringComparison.Ordinal) ||
                x.Screen.Name.Equals(request.ScreenHint.Trim(), StringComparison.Ordinal)).ToArray();
            var matches = exact.Length > 0 ? exact : screens.Where(x => EqualsText(x.Screen.Name, request.ScreenHint) || EqualsText(x.Screen.Id, request.ScreenHint)).ToArray();
            if (matches.Length != 1)
            {
                report.ApplicationStatus = matches.Length == 0 ? "screen-not-found" : "screen-ambiguous";
                report.ClarificationRequired = true;
                report.Status = "clarify";
                report.Steps.AddRange(request.Steps.OrderBy(step => step.Order).Select(step => new InstructionResolution
                {
                    InstructionId = step.InstructionId, Order = step.Order, Query = step.Text,
                    Status = "screen-not-found", DiagnosticCode = matches.Length == 0 ? "SCREEN_NOT_FOUND" : "SCREEN_AMBIGUOUS",
                    Clarification = matches.Length == 0 ? $"Screen '{request.ScreenHint}' is not present. Choose an application screen by name or ID." : $"Screen '{request.ScreenHint}' matches multiple screens. Choose the screen by ID."
                }));
                return report;
            }
            selectedScreen = matches[0];
            apps = [selectedScreen.Value.App];
        }

        var appIds = apps.Select(a => a.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var allResources = context.Controls.Select(control => (Control: control, NameTerms: Terms(control.Name))).ToArray();
        var resources = allResources.Where(c => appIds.Contains(c.Control.ApplicationId)).ToArray();
        if (!string.IsNullOrWhiteSpace(request.ScreenHint))
        {
            resources = resources.Where(resource => selectedScreen!.Value.App.Id.Equals(resource.Control.ApplicationId, StringComparison.OrdinalIgnoreCase) &&
                selectedScreen.Value.Screen.Id.Equals(resource.Control.ScreenId, StringComparison.OrdinalIgnoreCase)).ToArray();
        }
        var aliases = request.ControlAliases
            .SelectMany(pair => pair.Value.Select(target => (Target: target, Terms: Terms(pair.Key))))
            .GroupBy(x => x.Target, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(group => group.Key, group => group.Select(x => x.Terms).ToArray(), StringComparer.OrdinalIgnoreCase);
        foreach (var step in request.Steps.OrderBy(s => s.Order))
        {
            var queryTerms = Terms(step.Text);
            var rankedAll = resources
                .GroupBy(resource => $"{resource.Control.ApplicationId}/{resource.Control.Id}", StringComparer.OrdinalIgnoreCase)
                .Select(group =>
                {
                    var captures = group.Select(resource => new
                    {
                        Control = resource.Control,
                        Score = Math.Max(Score(queryTerms, resource.NameTerms), AliasScore(queryTerms, aliases, resource.Control))
                    }).ToArray();
                    var appId = captures[0].Control.ApplicationId;
                    var controlId = captures[0].Control.Id;
                    var pin = request.NativeControlVersionPins.GetValueOrDefault($"{appId}/{controlId}");
                    var selected = pin == null
                        ? captures.OrderByDescending(item => ParseNativeVersion(item.Control.Version)).First()
                        : captures.FirstOrDefault(item => item.Control.Version.Equals(pin, StringComparison.OrdinalIgnoreCase)) ?? captures.OrderByDescending(item => item.Score).First();
                    return new
                    {
                        Key = group.Key, Capture = selected, Score = captures.Max(item => item.Score), Captures = captures,
                        PinMissing = pin != null && !captures.Any(item => item.Control.Version.Equals(pin, StringComparison.OrdinalIgnoreCase))
                    };
                })
                .Where(identity => identity.Score > 0)
                .OrderByDescending(item => item.Score)
                .ToArray();
            var nativeProjectPin = rankedAll.Length == 0 ? null : request.NativeControlVersionPins.GetValueOrDefault(rankedAll[0].Key);
            var ranked = rankedAll.Take(topK).ToArray();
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
            if (ranked.Length == 0 || rankedAll[0].Score < 0.80)
            {
                var wrongApplication = allResources.Where(r => !appIds.Contains(r.Control.ApplicationId))
                    .Select(r => (r.Control, Score: Score(queryTerms, r.NameTerms)))
                    .Where(r => r.Score >= 0.8).OrderByDescending(r => r.Score).FirstOrDefault();
                if (wrongApplication.Control is not null && wrongApplication.Score >= 0.8)
                {
                    result.Status = "wrong-application";
                    result.DiagnosticCode = "CONTROL_WRONG_APPLICATION";
                    result.Clarification = $"Control '{wrongApplication.Control.Name}' belongs to a different application than the selected application. Select the correct application before continuing.";
                    report.Steps.Add(result);
                    continue;
                }
                result.Status = "not-found";
                result.Clarification = "No captured control name matched this step with enough confidence. Ask the user to select or capture the control.";
                if (step.ControlIntent.Equals("required", StringComparison.OrdinalIgnoreCase) || MayRequireControl(step.Text))
                {
                    var app = selectedScreen?.App ?? (apps.Count == 1 ? apps[0] : null);
                    var screen = selectedScreen?.Screen;
                    if (screen is null && app is not null && app.Screens.Count == 1) screen = app.Screens[0];
                    result.Status = "capture-required";
                    result.DiagnosticCode = "CONTROL_CAPTURE_REQUIRED";
                    result.CaptureRequest = new CaptureRequest
                    {
                        Application = app?.Alias ?? request.ApplicationHint ?? "application selection required",
                        Screen = screen?.Name,
                        TargetDescription = step.Text,
                        BlockedStepKey = step.InstructionId
                    };
                    if (screen is null)
                        result.Clarification = "The target screen is not specified. Select the application screen before capturing this control.";
                }
            }
            else
            {
                var identity = rankedAll[0];
                var lead = identity;
                var margin = rankedAll.Length > 1 ? lead.Score - rankedAll[1].Score : lead.Score;
                var clearMatch = lead.Score >= 0.80 && margin >= 0.15;
                if (!clearMatch)
                {
                    result.Status = "ambiguous";
                    result.Clarification = "Several captured controls are plausible. Ask the user to choose; do not select one automatically.";
                    result.Candidates = rankedAll.Where(x => x.Score >= Math.Max(0.4, lead.Score - 0.3)).Take(topK)
                        .Select(x => ToCandidate(x.Capture.Control, x.Score)).ToList();
                    report.Steps.Add(result);
                    continue;
                }
                if (identity.PinMissing)
                {
                    var missingPin = request.NativeControlVersionPins[identity.Key];
                    result.Status = "version-conflict";
                    result.DiagnosticCode = "CONTROL_VERSION_CONFLICT";
                    result.Clarification = $"Application '{identity.Capture.Control.ApplicationId}', control '{identity.Capture.Control.Id}' is pinned to version '{missingPin}', but that capture is missing or deleted. Restore it or explicitly revise the project pin.";
                    result.Candidates = [ToCandidate(identity.Capture.Control, identity.Score)];
                    report.Steps.Add(result);
                    continue;
                }
                var pinAliases = identity.Captures.Select(c => c.Control.Alias).ToHashSet(StringComparer.OrdinalIgnoreCase);
                var applicablePins = request.ControlVersionPins.Where(pin =>
                    pin.Key.Equals(step.InstructionId, StringComparison.OrdinalIgnoreCase) ||
                    pin.Key.Equals(lead.Capture.Control.Id, StringComparison.OrdinalIgnoreCase) ||
                    pin.Key.Equals(lead.Key, StringComparison.OrdinalIgnoreCase) ||
                    pinAliases.Contains(pin.Key)).ToArray();
                var requiredVersion = nativeProjectPin;
                if (requiredVersion is not null && !identity.Captures.Any(c => c.Control.Version.Equals(requiredVersion, StringComparison.OrdinalIgnoreCase)))
                {
                    result.Status = "version-conflict";
                    result.DiagnosticCode = "CONTROL_VERSION_CONFLICT";
                    result.Clarification = $"Project pins version '{requiredVersion}', which is not present in the captured inventory for control '{identity.Key}'.";
                    result.Candidates = [ToCandidate(identity.Capture.Control, identity.Score)];
                    report.Steps.Add(result);
                    continue;
                }
                var selectedCapture = requiredVersion is null ? identity.Capture : identity.Captures.First(c => c.Control.Version.Equals(requiredVersion, StringComparison.OrdinalIgnoreCase));
                var conflictingPin = applicablePins.FirstOrDefault(pin => !pin.Value.Equals(selectedCapture.Control.Version, StringComparison.OrdinalIgnoreCase));
                if (conflictingPin.Key is not null)
                {
                    result.Status = "version-conflict";
                    result.DiagnosticCode = "CONTROL_VERSION_CONFLICT";
                    result.Clarification = $"Pinned control version '{conflictingPin.Value}' from '{conflictingPin.Key}' conflicts with captured version '{selectedCapture.Control.Version}' for step '{step.InstructionId}'. Update the pin or restore the pinned capture.";
                    result.Candidates = [ToCandidate(selectedCapture.Control, selectedCapture.Score)];
                    report.Steps.Add(result);
                    continue;
                }
                result.Status = "matched";
                result.Candidates = [ToCandidate(selectedCapture.Control, selectedCapture.Score)];
            }
            report.Steps.Add(result);
        }

        report.ModelContextControls = report.Steps.SelectMany(s => s.Candidates)
            .DistinctBy(c => c.Alias, StringComparer.OrdinalIgnoreCase)
            .ToList();
        report.ClarificationRequired = report.Steps.Any(s => s.Status is "not-found" or "ambiguous" or "capture-required" or "version-conflict" or "wrong-application");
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

    private static Version ParseNativeVersion(string value) => Version.TryParse(value, out var version) ? version : new Version(0, 0);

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
            ControlType = control.Type,
            ScreenId = control.ScreenId,
            ScreenName = app.Screens.FirstOrDefault(s => s.Id == control.ScreenId)?.Name,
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
