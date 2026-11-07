using Pixel.Automation.Authoring;
using System.Text.Json;
try
{
    if (args.Length == 0 || args[0] is "--help" or "-h")
    {
        Console.WriteLine("""
Pixel offline authoring (does not execute automation)
 catalog --pixel-home DIR --applications DIR --out DIR
 resolve-controls --request FILE --context DIR --out DIR [--top-k N]
 prepare-chat-turn --request FILE --context DIR --aliases FILE --out DIR [--top-k N]
 compile-plan --plan FILE --out SPEC.json
 set-authoring-alias --kind application|control --name ALIAS --target CAPTURED_ID --context DIR --aliases FILE
 remove-authoring-alias --kind application|control --name ALIAS --aliases FILE
 validate --spec FILE --context DIR --out DIR
 export --spec FILE --context DIR --out NEW_DIR
 verify --project DIR --out DIR
Context DIR contains context.json created by catalog. resolve-controls returns a bounded candidate set per ordered user step; read resolution.json status and ask for clarification when required.
""");
        return 0;
    }
    if (args.Length % 2 != 1) throw new ArgumentException("Options require --name value pairs.");
    var options = new Dictionary<string, string>();
    for (int i = 1; i < args.Length; i += 2)
        if (!args[i].StartsWith("--") || !options.TryAdd(args[i], args[i + 1]))
            throw new ArgumentException("Invalid or duplicate option: " + args[i]);
    string Required(string key) => options.TryGetValue("--" + key, out var value) ? value : throw new ArgumentException("Missing --" + key);
    var command = args[0];
    var allowed = command switch
    {
        "catalog" => new[] { "--pixel-home", "--applications", "--out" },
        "resolve-controls" => new[] { "--request", "--context", "--out", "--top-k" },
        "prepare-chat-turn" => new[] { "--request", "--context", "--aliases", "--out", "--top-k" },
        "compile-plan" => new[] { "--plan", "--out" },
        "set-authoring-alias" => new[] { "--kind", "--name", "--target", "--context", "--aliases" },
        "remove-authoring-alias" => new[] { "--kind", "--name", "--aliases" },
        "validate" or "export" => new[] { "--spec", "--context", "--out" },
        "verify" => new[] { "--project", "--out" },
        _ => throw new ArgumentException("Unknown command: " + command)
    };
    if (options.Keys.Except(allowed).Any()) throw new ArgumentException("Unrecognized option.");
    if (command is not ("set-authoring-alias" or "remove-authoring-alias") && !options.ContainsKey("--out"))
        throw new ArgumentException("Missing --out");
    var output = options.TryGetValue("--out", out var outDirectory) ? Path.GetFullPath(outDirectory) : "";
    if (command == "catalog")
    {
        var context = AuthoringContext.Discover(Required("pixel-home"), Required("applications"));
        SpecJson.Write(Path.Combine(output, "context.json"), context);
        SpecJson.Write(Path.Combine(output, "catalog.json"), new ComponentCatalog().Describe());
        Console.WriteLine($"Discovered {context.Applications.Count} applications and {context.Controls.Count} control versions.");
        return 0;
    }
    if (command == "resolve-controls")
    {
        var request = SpecJson.Read<StepRequest>(Required("request"));
        var context = SpecJson.Read<AuthoringContext>(Path.Combine(Required("context"), "context.json"));
        var topK = 3;
        if (options.TryGetValue("--top-k", out var topKValue) &&
            (!int.TryParse(topKValue, out topK) || topK is < 1 or > 10))
            throw new ArgumentException("--top-k must be an integer from 1 to 10.");
        var resolution = new ControlCandidateResolver(context, topK).Resolve(request);
        SpecJson.Write(Path.Combine(output, "resolution.json"), resolution);
        Console.WriteLine($"Control resolution: {resolution.Status}; {resolution.ModelContextControls.Count} candidate controls; clarification required: {resolution.ClarificationRequired}.");
        return 0;
    }
    if (command is "set-authoring-alias" or "remove-authoring-alias")
    {
        var aliases = AuthoringAliasRegistry.Load(Required("aliases"));
        var kind = Required("kind");
        var name = Required("name");
        if (command == "set-authoring-alias")
        {
            var context = SpecJson.Read<AuthoringContext>(Path.Combine(Required("context"), "context.json"));
            var target = Required("target");
            if (kind == "application") aliases.SetApplication(name, target, context);
            else if (kind == "control") aliases.SetControl(name, target, context);
            else throw new ArgumentException("--kind must be application or control.");
            aliases.Save(Required("aliases"));
            Console.WriteLine($"Saved {kind} alias '{name}'.");
        }
        else
        {
            if (!aliases.Remove(kind, name)) throw new AuthoringException("ALIAS_NOT_FOUND", $"No {kind} alias named '{name}' exists.");
            aliases.Save(Required("aliases"));
            Console.WriteLine($"Removed {kind} alias '{name}'.");
        }
        return 0;
    }
    if (command == "prepare-chat-turn")
    {
        var request = SpecJson.Read<StepRequest>(Required("request"));
        var context = SpecJson.Read<AuthoringContext>(Path.Combine(Required("context"), "context.json"));
        var aliases = AuthoringAliasRegistry.Load(Required("aliases"));
        var topK = 3;
        if (options.TryGetValue("--top-k", out var topKValue) &&
            (!int.TryParse(topKValue, out topK) || topK is < 1 or > 10))
            throw new ArgumentException("--top-k must be an integer from 1 to 10.");
        var turn = new ChatRequestCoordinator(context, new ControlCandidateResolver(context, topK)).Prepare(request, aliases);
        SpecJson.Write(Path.Combine(output, "chat-turn.json"), turn);
        Console.WriteLine($"Chat turn: {turn.Status}; clarification required: {turn.ClarificationRequired}; controls for model: {turn.ModelInput?.Controls.Count ?? 0}.");
        return 0;
    }
    if (command == "compile-plan")
    {
        var planPath = Required("plan");
        using var planDocument = JsonDocument.Parse(File.ReadAllText(planPath));
        var planJson = planDocument.RootElement.TryGetProperty("plan", out var envelopePlan)
            ? envelopePlan.GetRawText() : planDocument.RootElement.GetRawText();
        var plan = JsonSerializer.Deserialize<WorkflowPlan>(planJson, SpecJson.Options)
            ?? throw new AuthoringException("EMPTY_PLAN", $"Empty workflow plan: {planPath}");
        var spec = WorkflowPlanCompiler.Compile(plan);
        SpecJson.Write(output, spec);
        Console.WriteLine($"Compiled workflow plan with {spec.Fixtures.Count} fixture(s) to {output}.");
        return 0;
    }
    AuthoringReport report;
    if (command == "verify")
    {
        ProjectExporter.VerifyNative(Required("project"));
        report = new();
    }
    else
    {
        var spec = SpecJson.Read<AutomationSpec>(Required("spec"));
        var context = SpecJson.Read<AuthoringContext>(Path.Combine(Required("context"), "context.json"));
        var exporter = new ProjectExporter();
        report = command == "validate" ? exporter.Validate(spec, context) : exporter.Export(spec, context, output);
    }
    // Do not create a rejected export's destination to store its diagnostics.
    var reportFile = command == "export" ? output + ".report.json" : Path.Combine(output, "report.json");
    SpecJson.Write(reportFile, report);
    Console.WriteLine(JsonSerializer.Serialize(report, SpecJson.Options));
    return report.Success ? 0 : report.Diagnostics.Any(d => d.Code == "AUTHORING_FAILURE") ? 1 : 2;
}
catch (AuthoringException ex) { Console.Error.WriteLine(JsonSerializer.Serialize(ex.Diagnostic, SpecJson.Options)); return 2; }
catch (Exception ex) when (ex is ArgumentException or JsonException) { Console.Error.WriteLine(ex.Message); return 2; }
catch (Exception ex) { Console.Error.WriteLine(ex.ToString()); return 1; }

