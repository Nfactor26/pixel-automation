using Pixel.Automation.Authoring;
using System.Text.Json;
try
{
    if (args.Length == 0 || args[0] is "--help" or "-h")
    {
        Console.WriteLine("""
Pixel local authoring
 catalog --pixel-home DIR --applications DIR --out DIR [--application-ids ID[,ID...]] [--force-refresh true]
 application-ensure --pixel-home DIR --applications DIR --alias ALIAS --plugin playwright --name NAME --url URL --browser BROWSER --screens comma,separated,names --out FILE [--workspace-alias ALIAS] [--native-application-id ID]
 resolve-controls --request FILE --context DIR --out DIR [--top-k N]
 prepare-chat-turn --request FILE --context DIR --aliases FILE --out DIR [--top-k N]
 compile-plan --plan FILE [--pixel-home DIR] --out SPEC.json
 set-authoring-alias --kind application|control --name ALIAS --target CAPTURED_ID --context DIR --aliases FILE
 remove-authoring-alias --kind application|control --name ALIAS --aliases FILE
 validate --spec FILE --context DIR --out DIR
 export --spec FILE --context DIR --out NEW_DIR
 scaffold --spec FILE --context DIR --out NEW_DIR
 project-plan --project DIR --version VERSION --spec FILE --context DIR [--fixture NATIVE_ID] --out NEW_FILE
 project-apply --project DIR --version VERSION --spec FILE --context DIR [--fixture NATIVE_ID] --plan FILE --out NEW_FILE
 project-update-plan --project DIR --version VERSION --spec FILE --context DIR [--fixture ID --test ID] --out NEW_FILE
 project-update-apply --project DIR --version VERSION --spec FILE --context DIR [--fixture ID --test ID] --plan FILE --out NEW_FILE
 project-recover --project DIR
 project-inspect --project DIR --version VERSION [--context DIR | --pixel-home DIR] --out FILE
 spec-read --project DIR --version VERSION --fixture-id ID [--case-id ID] --out FILE
 fixture-spec-plan --project DIR --version VERSION --markdown FILE --spec FILE --context DIR --out FILE
 fixture-spec-apply --project DIR --version VERSION --markdown FILE --spec FILE --context DIR --plan FILE --out FILE
 fixture-lifecycle-plan --project DIR --version VERSION --fixture-id ID --scope SCOPE --markdown FILE --spec FILE --context DIR --out FILE
 fixture-lifecycle-apply --project DIR --version VERSION --fixture-id ID --scope SCOPE --markdown FILE --spec FILE --context DIR --plan FILE --out FILE
 case-spec-plan --project DIR --version VERSION --fixture-id ID --markdown FILE --spec FILE --context DIR --out FILE
 case-spec-apply --project DIR --version VERSION --fixture-id ID --markdown FILE --spec FILE --context DIR --plan FILE --out FILE
 case-attach-plan --project DIR --version VERSION --fixture-id ID --case-id ID --markdown FILE --spec FILE --context DIR --out FILE
 case-attach-apply --project DIR --version VERSION --fixture-id ID --case-id ID --markdown FILE --spec FILE --context DIR --plan FILE --out FILE
 case-edit-plan --project DIR --version VERSION --fixture-id ID --case-id ID --markdown FILE --spec FILE --context DIR --out FILE
 case-edit-apply --project DIR --version VERSION --fixture-id ID --case-id ID --markdown FILE --spec FILE --context DIR --plan FILE --out FILE
 case-regenerate-plan --project DIR --version VERSION --fixture-id ID --case-id ID --markdown FILE --spec FILE --context DIR --out FILE
 case-regenerate-apply --project DIR --version VERSION --fixture-id ID --case-id ID --markdown FILE --spec FILE --context DIR --plan FILE --out FILE
 verify --project DIR [--context DIR | --pixel-home DIR] --out DIR
run-local --project DIR --version VERSION [--fixture ID_OR_NAME] [--case ID_OR_NAME] --runner DIR [--applications INVENTORY] --workspace NEW_DIR --out RESULT.json
Context DIR contains context.json created by catalog. scaffold creates a valid native project root and application pool with no fixtures; it is not a runnable suite.
resolve-controls returns a bounded candidate set per ordered user step; read resolution.json status and ask for clarification when required.
run-local copies the selected project version and runner into an isolated workspace. Optional --applications selects a separate capture inventory; only referenced apps are copied into the workspace. The workspace is retained with runner logs and evidence.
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
        "catalog" => new[] { "--pixel-home", "--applications", "--out", "--application-ids", "--force-refresh" },
        "application-ensure" => new[] { "--pixel-home", "--applications", "--alias", "--plugin", "--name", "--url", "--browser", "--screens", "--out", "--workspace-alias", "--native-application-id" },
        "resolve-controls" => new[] { "--request", "--context", "--out", "--top-k", "--project" },
        "prepare-chat-turn" => new[] { "--request", "--context", "--aliases", "--out", "--top-k", "--project" },
        "compile-plan" => new[] { "--plan", "--pixel-home", "--out" },
        "set-authoring-alias" => new[] { "--kind", "--name", "--target", "--context", "--aliases" },
        "remove-authoring-alias" => new[] { "--kind", "--name", "--aliases" },
        "validate" or "export" => new[] { "--spec", "--context", "--out" },
        "scaffold" => new[] { "--spec", "--context", "--out" },
        "project-plan" => new[] { "--project", "--version", "--spec", "--context", "--fixture", "--out" },
        "project-apply" => new[] { "--project", "--version", "--spec", "--context", "--fixture", "--plan", "--out" },
        "project-update-plan" => new[] { "--project", "--version", "--spec", "--context", "--fixture", "--test", "--out" },
        "project-update-apply" => new[] { "--project", "--version", "--spec", "--context", "--fixture", "--test", "--plan", "--out" },
        "project-recover" => new[] { "--project" },
        "project-inspect" => new[] { "--project", "--version", "--context", "--pixel-home", "--out" },
        "spec-read" => new[] { "--project", "--version", "--fixture-id", "--case-id", "--out" },
        "fixture-spec-plan" => new[] { "--project", "--version", "--markdown", "--spec", "--context", "--out" },
        "fixture-spec-apply" => new[] { "--project", "--version", "--markdown", "--spec", "--context", "--plan", "--out" },
        "fixture-lifecycle-plan" => new[] { "--project", "--version", "--fixture-id", "--scope", "--markdown", "--spec", "--context", "--out" },
        "fixture-lifecycle-apply" => new[] { "--project", "--version", "--fixture-id", "--scope", "--markdown", "--spec", "--context", "--plan", "--out" },
        "case-spec-plan" => new[] { "--project", "--version", "--fixture-id", "--markdown", "--spec", "--context", "--out" },
        "case-spec-apply" => new[] { "--project", "--version", "--fixture-id", "--markdown", "--spec", "--context", "--plan", "--out" },
        "case-attach-plan" => new[] { "--project", "--version", "--fixture-id", "--case-id", "--markdown", "--spec", "--context", "--out" },
        "case-attach-apply" => new[] { "--project", "--version", "--fixture-id", "--case-id", "--markdown", "--spec", "--context", "--plan", "--out" },
        "case-edit-plan" or "case-regenerate-plan" => new[] { "--project", "--version", "--fixture-id", "--case-id", "--markdown", "--spec", "--context", "--out" },
        "case-edit-apply" or "case-regenerate-apply" => new[] { "--project", "--version", "--fixture-id", "--case-id", "--markdown", "--spec", "--context", "--plan", "--out" },
        "verify" => new[] { "--project", "--context", "--pixel-home", "--out" },
        "run-local" => new[] { "--project", "--version", "--fixture", "--case", "--runner", "--applications", "--workspace", "--out" },
        _ => throw new ArgumentException("Unknown command: " + command)
    };
    if (options.Keys.Except(allowed).Any()) throw new ArgumentException("Unrecognized option.");
    if (command is not ("set-authoring-alias" or "remove-authoring-alias" or "project-recover") && !options.ContainsKey("--out"))
        throw new ArgumentException("Missing --out");
    AuthoringContext? verifyRuntimeContext = null;
    string? verifyContextFile = null;
    var verifyContextWasExplicit = false;
    if (command == "verify")
    {
        verifyContextWasExplicit = options.TryGetValue("--context", out var verifyContextDirectory);
        if (verifyContextWasExplicit && options.ContainsKey("--pixel-home"))
            throw new AuthoringException("VERIFY_CONTEXT_INVALID", "Choose either --context or --pixel-home for verification; --context supplies its own PixelHome.");
        if (verifyContextWasExplicit)
        {
            verifyContextFile = new[] { Path.Combine(verifyContextDirectory!, "context.json"),
                Path.Combine(verifyContextDirectory!, "authoring-context.json") }.FirstOrDefault(File.Exists);
            if (verifyContextFile == null || !Directory.Exists(verifyContextDirectory))
                throw new AuthoringException("VERIFY_CONTEXT_INVALID", $"Explicit verification context '{verifyContextDirectory}' must be an existing directory containing context.json or authoring-context.json.");
        }
        else if (options.TryGetValue("--pixel-home", out var explicitVerifyHome))
        {
            var fullPixelHome = Path.GetFullPath(explicitVerifyHome);
            if (!Directory.Exists(fullPixelHome))
                throw new AuthoringException("VERIFY_CONTEXT_INVALID", $"Selected PixelHome '{fullPixelHome}' does not exist.", property: "pixelHome");
            verifyRuntimeContext = new AuthoringContext { PixelHome = fullPixelHome };
        }
        else
        {
            verifyContextFile = FindSavedContext(Path.GetFullPath(Required("project")));
        }

        if (verifyContextFile != null)
        {
            try
            {
                verifyRuntimeContext = SpecJson.Read<AuthoringContext>(verifyContextFile);
                if (string.IsNullOrWhiteSpace(verifyRuntimeContext.PixelHome) || !Directory.Exists(verifyRuntimeContext.PixelHome))
                    throw new InvalidDataException($"PixelHome '{verifyRuntimeContext.PixelHome}' does not exist.");
                verifyRuntimeContext.ValidateWorkspaceBoundary();
            }
            catch (Exception ex) when (ex is not AuthoringException)
            {
                throw new AuthoringException("VERIFY_CONTEXT_INVALID", $"Could not load a valid verification context '{verifyContextFile}': {ex.GetBaseException().Message}", property: verifyContextFile);
            }
        }
    }
    var usesComponentCatalog = command is "catalog" or "compile-plan" or "validate" or "export" or "scaffold" or
        "project-plan" or "project-apply" or "project-update-plan" or "project-update-apply" or "fixture-spec-plan" or
        "fixture-spec-apply" or "fixture-lifecycle-plan" or "fixture-lifecycle-apply" or "case-spec-plan" or
        "case-spec-apply" or "case-attach-plan" or "case-attach-apply" or "case-edit-plan" or "case-edit-apply" or
        "case-regenerate-plan" or "case-regenerate-apply" or "project-inspect" or "verify";
    if (usesComponentCatalog)
    {
        string? selectedPixelHome = command == "verify" ? verifyRuntimeContext?.PixelHome : null;
        if (selectedPixelHome == null && options.TryGetValue("--context", out var contextDirectory))
        {
            var contextPath = new[] { Path.Combine(contextDirectory, "context.json"),
                Path.Combine(contextDirectory, "authoring-context.json") }.FirstOrDefault(File.Exists);
            if (contextPath != null)
                selectedPixelHome = command == "verify" ? verifyRuntimeContext?.PixelHome : SpecJson.Read<AuthoringContext>(contextPath).PixelHome;
        }
        else if (selectedPixelHome == null && options.TryGetValue("--pixel-home", out var selectedHome)) selectedPixelHome = selectedHome;
        if (!string.IsNullOrWhiteSpace(selectedPixelHome))
        {
            var pluginResult = ComponentCatalog.LoadInstallationPlugins(selectedPixelHome);
            foreach (var diagnostic in pluginResult.Diagnostics)
                Console.Error.WriteLine($"Warning [{diagnostic.Code}] {diagnostic.Message}");
        }
    }
    var output = options.TryGetValue("--out", out var outDirectory) ? NormalizeOutputDirectory(outDirectory) : "";
    if (command == "application-ensure")
    {
        if (!ReportPathGuard.HasSafeWindowsSpelling(Required("pixel-home")) ||
            !ReportPathGuard.HasSafeWindowsSpelling(Required("applications")) ||
            !ReportPathGuard.HasSafeWindowsSpelling(outDirectory ?? output))
            throw new AuthoringException("REPORT_DESTINATION_INVALID", "Application authoring paths must use standard drive or relative paths without device prefixes or alternate data streams.");
        var applications = Path.GetFullPath(Required("applications"));
        var pixelHome = Path.GetFullPath(Required("pixel-home"));
        ApplicationAuthoringService.ValidateNoLinks(pixelHome);
        var expectedApplications = AuthoringContext.ResolveApplicationInventory(pixelHome);
        if (!string.Equals(applications.TrimEnd(Path.DirectorySeparatorChar), expectedApplications.TrimEnd(Path.DirectorySeparatorChar), StringComparison.OrdinalIgnoreCase))
            throw new AuthoringException("RUNTIME_INVENTORY_PATH", $"Selected runtime loads applications from '{expectedApplications}'.");
        var relativeInventory = Path.GetRelativePath(pixelHome, applications);
        if (relativeInventory == ".." || relativeInventory.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal) || Path.IsPathRooted(relativeInventory))
            throw new AuthoringException("INVENTORY_OUTSIDE_WORKSPACE", "Application inventory must be inside the selected Pixel workspace.");
        ApplicationAuthoringService.ValidateNoLinks(applications);
        ApplicationAuthoringService.ValidateNoLinks(output);
        var outputFullPath = Path.GetFullPath(output);
        var inventoryRelativeOutput = Path.GetRelativePath(applications, outputFullPath);
        var settingsPath = Path.GetFullPath(Path.Combine(pixelHome, "appsettings.json"));
        if (Directory.Exists(outputFullPath) || ReportPathGuard.HasFileInParentChain(outputFullPath) || ReportPathGuard.HasMultipleHardLinks(outputFullPath) ||
            (inventoryRelativeOutput != ".." && !inventoryRelativeOutput.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal) && !Path.IsPathRooted(inventoryRelativeOutput)) ||
            string.Equals(outputFullPath, settingsPath, StringComparison.OrdinalIgnoreCase))
            throw new AuthoringException("REPORT_DESTINATION_INVALID", $"Report output '{outputFullPath}' must be a non-directory, non-hard-linked file outside the application inventory and runtime settings file, with no file in its parent chain.");
        options.TryGetValue("--workspace-alias", out var workspaceAlias);
        options.TryGetValue("--native-application-id", out var nativeId);
        var request = new ApplicationEnsureRequest(Required("alias"), Required("plugin"), Required("name"),
            Required("url"), Required("browser"), Required("screens").Split(',', StringSplitOptions.TrimEntries));
        var aliasStore = Path.Combine(Path.GetTempPath(), "PixelAutomation", "Authoring", Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(pixelHome)))[..16], ".authoring-aliases.json");
        if (string.Equals(outputFullPath, aliasStore, StringComparison.OrdinalIgnoreCase))
            throw new AuthoringException("REPORT_DESTINATION_INVALID", "Choose a report destination outside the application alias cache.");
        var service = new ApplicationAuthoringService(applications, aliasStore);
        var result = service.Ensure(request, workspaceAlias, nativeId);
        SpecJson.Write(output, result);
        Console.WriteLine($"Application {result.Alias}: {result.ApplicationId}; created={result.Created}; {result.Screens.Count} screen(s).");
        return 0;
    }
    if (command == "catalog")
    {
        var pixelHome = Required("pixel-home");
        var applications = Required("applications");
        var ids = options.TryGetValue("--application-ids", out var selectedIds)
            ? selectedIds.Split(',', StringSplitOptions.TrimEntries) : null;
        ids = NormalizeCatalogApplicationIds(ids);
        var forceRefresh = options.TryGetValue("--force-refresh", out var forceValue)
            ? bool.TryParse(forceValue, out var parsedForce) ? parsedForce : throw new ArgumentException("--force-refresh must be true or false.")
            : false;
        var manifestPath = Path.Combine(output, "catalog-cache.json");
        var appCacheDirectory = Path.Combine(output, "catalog-cache-apps");
        var contextPath = Path.Combine(output, "context.json");
        var componentCatalogPath = Path.Combine(output, "catalog.json");
        EnsureNoCatalogOutputLinks(output, manifestPath, appCacheDirectory, contextPath, componentCatalogPath);
        if (ids != null)
            foreach (var id in ids)
                EnsureNoCatalogOutputLinks(Path.Combine(appCacheDirectory, id + ".json"));
        var result = CatalogDiscoveryService.Discover(pixelHome, applications,
            manifestPath, ids, forceRefresh);
        if (result.MissingApplicationIds.Count > 0)
            throw new AuthoringException("CATALOG_APPLICATION_NOT_FOUND", "No native application file was found for requested ID(s): " + string.Join(", ", result.MissingApplicationIds));
        var contextWritten = WriteCatalogOutputIfChanged(contextPath, result.Context);
        var componentCatalogWritten = WriteCatalogOutputIfChanged(componentCatalogPath, new ComponentCatalog().Describe());
        Console.WriteLine($"Catalog: {result.Context.Applications.Count} applications, {result.Context.Controls.Count} control versions; " +
            $"captureFilesEnumerated={result.CaptureFilesEnumerated}, filesParsed={result.ApplicationsParsed + result.CaptureFilesParsed} " +
            $"(applications={result.ApplicationsParsed}, captures={result.CaptureFilesParsed}), " +
            $"cacheEntriesWritten={result.CacheEntriesWritten}, cacheFileWritten={result.CacheFileWritten}, " +
            $"contextWritten={contextWritten}, componentCatalogWritten={componentCatalogWritten}, elapsedMs={result.ElapsedMilliseconds}.");
        return 0;
    }
    if (command == "resolve-controls")
    {
        var request = SpecJson.Read<StepRequest>(Required("request"));
        LoadProjectPins(request, options);
        var context = SpecJson.Read<AuthoringContext>(Path.Combine(Required("context"), "context.json"));
        var topK = 3;
        if (options.TryGetValue("--top-k", out var topKValue) &&
            (!int.TryParse(topKValue, out topK) || topK is < 1 or > 10))
            throw new ArgumentException("--top-k must be an integer from 1 to 10.");
        var resolution = new ControlCandidateResolver(context, topK).Resolve(request);
        SpecJson.Write(Path.Combine(output, "resolution.json"), resolution);
        Console.WriteLine($"Control resolution: {resolution.Status}; {resolution.ModelContextControls.Count} candidate controls; clarification required: {resolution.ClarificationRequired}.");
        return resolution.Steps.Any(s => s.DiagnosticCode is not null) ? 2 : 0;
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
        LoadProjectPins(request, options);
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
    if (command is "project-plan" or "project-apply" or "project-update-plan" or "project-update-apply" or "project-recover")
    {
        var requestedProject = Required("project");
        if (!ReportPathGuard.HasSafeWindowsSpelling(requestedProject))
            throw new AuthoringException("PROJECT_INVALID", "Specify the native project directory using a standard Windows path.");
        var project = NormalizeOutputDirectory(requestedProject);
        var service = new ProjectAppendService();
        if (command == "project-recover")
        {
            var restored = service.Recover(project);
            Console.WriteLine(JsonSerializer.Serialize(new { project, restoredFiles = restored }, SpecJson.Options));
            return 0;
        }
        var relativeOutput = Path.GetRelativePath(project, output);
        if (!ReportPathGuard.HasSafeWindowsSpelling(outDirectory!) || File.Exists(output) || Directory.Exists(output) ||
            ReportPathGuard.HasFileInParentChain(output) || ReportPathGuard.HasLinkInPath(output) ||
            (!Path.IsPathRooted(relativeOutput) && relativeOutput != ".." &&
             !relativeOutput.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal)))
            throw new AuthoringException("REPORT_DESTINATION_INVALID", "Choose a new, unlinked report file outside the native project.");
        var spec = SpecJson.Read<AutomationSpec>(Required("spec"));
        var context = SpecJson.Read<AuthoringContext>(Path.Combine(Required("context"), "context.json"));
        var approved = command is "project-apply" or "project-update-apply"
            ? SpecJson.Read<ProjectAppendPlan>(Required("plan")) : null;
        var version = Required("version");
        options.TryGetValue("--fixture", out var fixture);
        options.TryGetValue("--test", out var test);
        Directory.CreateDirectory(Path.GetDirectoryName(output)!);
        // Reserve the report path before applying. CreateNew cannot overwrite an input or existing report.
        var reportStream = File.Open(output, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        try
        {
            using (reportStream)
            {
                var result = command switch
                {
                    "project-plan" => service.Plan(project, version, fixture, spec, context),
                    "project-apply" => service.Apply(project, version, fixture, spec, context, approved!),
                    "project-update-plan" => service.PlanUpdate(project, version, fixture, test, spec, context),
                    _ => service.ApplyUpdate(project, version, fixture, test, spec, context, approved!)
                };
                JsonSerializer.Serialize(reportStream, result, SpecJson.Options);
                Console.WriteLine($"{(approved == null ? "Planned" : "Applied")} {result.Changes.Count} native file change(s) for project {result.ProjectId} version {result.Version}.");
            }
        }
        catch
        {
            File.Delete(output);
            throw;
        }
        return 0;
    }
    if (command == "project-inspect")
    {
        if (!ReportPathGuard.HasSafeWindowsSpelling(Required("project")))
            throw new AuthoringException("PROJECT_INVALID", "Specify the native project directory using a standard Windows path.");
        if (!ReportPathGuard.HasSafeWindowsSpelling(output) || ReportPathGuard.HasFileInParentChain(output) ||
            ReportPathGuard.HasLinkInPath(output) || ReportPathGuard.HasMultipleHardLinks(output) || File.Exists(output) || Directory.Exists(output))
            throw new AuthoringException("REPORT_DESTINATION_INVALID", "project-inspect output must be a new, unlinked file outside the selected project.");
        var projectRoot = Path.GetFullPath(Required("project"));
        var reportPath = Path.GetFullPath(output);
        if (PathsOverlap(projectRoot, reportPath))
            throw new AuthoringException("REPORT_DESTINATION_INVALID", "project-inspect output must be outside the selected native project.");
        var inspection = new ProjectInspectionService().Inspect(projectRoot, Required("version"));
        SpecJson.Write(output, inspection);
        Console.WriteLine(JsonSerializer.Serialize(inspection, SpecJson.Options));
        return 0;
    }
    if (command == "spec-read")
    {
        var requestedProject = Required("project");
        if (!ReportPathGuard.HasSafeWindowsSpelling(requestedProject))
            throw new AuthoringException("PROJECT_INVALID", "Specify the native project directory using a standard Windows path.");
        if (!ReportPathGuard.HasSafeWindowsSpelling(outDirectory!) || ReportPathGuard.HasFileInParentChain(output) ||
            ReportPathGuard.HasLinkInPath(output) || ReportPathGuard.HasMultipleHardLinks(output) || File.Exists(output) || Directory.Exists(output))
            throw new AuthoringException("REPORT_DESTINATION_INVALID", "spec-read output must be a new, unlinked file outside the selected project.");
        var projectRoot = Path.GetFullPath(requestedProject);
        if (PathsOverlap(projectRoot, output))
            throw new AuthoringException("REPORT_DESTINATION_INVALID", "spec-read output must be outside the selected native project.");
        var store = new SpecificationStore();
        SpecificationReadback result;
        try
        {
            result = options.TryGetValue("--case-id", out var caseId)
                ? store.ReadCase(projectRoot, Required("version"), Required("fixture-id"), caseId)
                : store.ReadFixture(projectRoot, Required("version"), Required("fixture-id"));
        }
        catch (MarkdownDraftException ex)
        {
            var diagnostic = new AuthoringDiagnostic("SPECIFICATION_INVALID", "spec-read", ex.Message,
                File: ex.File, Line: ex.Line);
            Console.Error.WriteLine(JsonSerializer.Serialize(diagnostic, SpecJson.Options));
            return 2;
        }
        SpecJson.Write(output, result);
        Console.WriteLine(JsonSerializer.Serialize(result, SpecJson.Options));
        return 0;
    }
    if (command is "fixture-spec-plan" or "fixture-spec-apply")
    {
        var requestedProject = Required("project");
        if (!ReportPathGuard.HasSafeWindowsSpelling(requestedProject))
            throw new AuthoringException("PROJECT_INVALID", "Specify the native project directory using a standard Windows path.");
        if (!ReportPathGuard.HasSafeWindowsSpelling(outDirectory!) || ReportPathGuard.HasFileInParentChain(output) ||
            ReportPathGuard.HasLinkInPath(output) || ReportPathGuard.HasMultipleHardLinks(output) || File.Exists(output) || Directory.Exists(output))
            throw new AuthoringException("REPORT_DESTINATION_INVALID", "Fixture specification output must be a new, unlinked file outside the selected project.");
        var projectRoot = NormalizeOutputDirectory(requestedProject);
        if (PathsOverlap(projectRoot, output))
            throw new AuthoringException("REPORT_DESTINATION_INVALID", "Fixture specification output must be outside the selected project.");
        ApplicationAuthoringService.ValidateNoLinks(projectRoot);
        var markdown = File.ReadAllText(Required("markdown"));
        var nativeInput = SpecJson.Read<AutomationSpec>(Required("spec"));
        var context = SpecJson.Read<AuthoringContext>(Path.Combine(Required("context"), "context.json"));
        var planner = new FixtureSpecificationPlanner();
        var approvedPlan = command == "fixture-spec-apply"
            ? SpecJson.Read<FixtureSpecificationPlan>(Required("plan")) : null;
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(output))!);
        using var fixtureReport = new FileStream(output, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        try
        {
            var result = command == "fixture-spec-plan"
                ? planner.Plan(projectRoot, Required("version"), markdown, nativeInput, context, Required("markdown"))
                : planner.Apply(projectRoot, Required("version"), markdown, nativeInput, context, approvedPlan!, Required("markdown"));
            JsonSerializer.Serialize(fixtureReport, result, SpecJson.Options);
            Console.WriteLine($"{(command == "fixture-spec-plan" ? "Planned" : "Applied")} fixture {result.FixtureId} in project {result.ProjectId} version {result.Version}.");
            PrintControlCaptureReview(result.SelectedControlCaptures);
            return 0;
        }
        catch (MarkdownDraftException ex)
        {
            fixtureReport.Dispose();
            if (File.Exists(output)) File.Delete(output);
            var diagnostic = new AuthoringDiagnostic("SPECIFICATION_INVALID", command, ex.Message,
                File: ex.File, Line: ex.Line);
            Console.Error.WriteLine(JsonSerializer.Serialize(diagnostic, SpecJson.Options));
            return 2;
        }
        catch
        {
            fixtureReport.Dispose();
            if (File.Exists(output)) File.Delete(output);
            throw;
        }
    }
    if (command is "fixture-lifecycle-plan" or "fixture-lifecycle-apply")
    {
        var requestedProject = Required("project");
        if (!ReportPathGuard.HasSafeWindowsSpelling(requestedProject))
            throw new AuthoringException("PROJECT_INVALID", "Specify the native project directory using a standard Windows path.");
        if (!ReportPathGuard.HasSafeWindowsSpelling(outDirectory!) || ReportPathGuard.HasFileInParentChain(output) ||
            ReportPathGuard.HasLinkInPath(output) || ReportPathGuard.HasMultipleHardLinks(output) || File.Exists(output) || Directory.Exists(output))
            throw new AuthoringException("REPORT_DESTINATION_INVALID", "Fixture lifecycle output must be a new, unlinked file outside the selected project.");
        var projectRoot = NormalizeOutputDirectory(requestedProject);
        if (PathsOverlap(projectRoot, output))
            throw new AuthoringException("REPORT_DESTINATION_INVALID", "Fixture lifecycle output must be outside the selected project.");
        ApplicationAuthoringService.ValidateNoLinks(projectRoot);
        var fixtureId = Required("fixture-id");
        var scope = Required("scope");
        var version = Required("version");
        var markdown = File.ReadAllText(Required("markdown"));
        var workflow = SpecJson.Read<AutomationSpec>(Required("spec"));
        var context = SpecJson.Read<AuthoringContext>(Path.Combine(Required("context"), "context.json"));
        var applying = command == "fixture-lifecycle-apply";
        var approved = applying ? SpecJson.Read<FixtureLifecycleEditPlan>(Required("plan")) : null;
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(output))!);
        using var lifecycleReport = new FileStream(output, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        FixtureLifecycleEditPlan? committed = null;
        FixtureLifecycleEditPlan result;
        try
        {
            var planner = new FixtureLifecyclePlanner();
            result = applying
                ? planner.Apply(projectRoot, version, fixtureId, scope, markdown, workflow, context, approved!, Required("markdown"))
                : planner.Plan(projectRoot, version, fixtureId, scope, markdown, workflow, context, Required("markdown"));
            if (applying) committed = result;
            if (committed is not null && Environment.GetEnvironmentVariable("PIXEL_AUTHORING_TEST_FAIL_FIXTURE_LIFECYCLE_REPORT_WRITE") == "1")
                throw new IOException("Injected fixture lifecycle report write failure.");
            JsonSerializer.Serialize(lifecycleReport, result, SpecJson.Options);
            lifecycleReport.Flush(flushToDisk: true);
            lifecycleReport.Dispose();
        }
        catch (Exception ex) when (committed is not null)
        {
            try { lifecycleReport.Dispose(); } catch { }
            try { if (File.Exists(output)) File.Delete(output); } catch { }
            Console.Error.WriteLine(JsonSerializer.Serialize(new
            {
                code = "FIXTURE_LIFECYCLE_APPLIED_REPORT_FAILED", outcome = "committed",
                message = $"Lifecycle scope '{scope}' was committed for fixture {fixtureId}, but report '{output}' could not be published: {ex.Message}",
                fixtureId, scope,
                readback = $"spec-read --project \"{projectRoot}\" --version \"{version}\" --fixture-id \"{fixtureId}\" --out <new-report-file>"
            }, SpecJson.Options));
            return 1;
        }
        catch (MarkdownDraftException ex)
        {
            lifecycleReport.Dispose();
            if (File.Exists(output)) File.Delete(output);
            Console.Error.WriteLine(JsonSerializer.Serialize(new AuthoringDiagnostic("SPECIFICATION_INVALID", command, ex.Message,
                File: ex.File, Line: ex.Line), SpecJson.Options));
            return 2;
        }
        catch
        {
            lifecycleReport.Dispose();
            if (File.Exists(output)) File.Delete(output);
            throw;
        }
        try
        {
            PrintControlCaptureReview(result.SelectedControlCaptures);
            if (committed is not null && Environment.GetEnvironmentVariable("PIXEL_AUTHORING_TEST_FAIL_FIXTURE_LIFECYCLE_STDOUT") == "1")
                throw new IOException("Injected fixture lifecycle summary output failure.");
            Console.WriteLine($"{(applying ? "Applied" : "Planned")} fixture lifecycle scope '{scope}' for fixture {fixtureId}, project {result.ProjectId} version {version}.");
        }
        catch (Exception ex) when (committed is not null)
        {
            Console.Error.WriteLine(JsonSerializer.Serialize(new
            {
                code = "FIXTURE_LIFECYCLE_APPLIED_SUMMARY_FAILED", outcome = "committed",
                message = $"Lifecycle scope '{scope}' was committed for fixture {fixtureId}; its report was published at '{output}', but the console summary failed: {ex.Message}",
                fixtureId, scope, reportPath = output,
                readback = $"spec-read --project \"{projectRoot}\" --version \"{version}\" --fixture-id \"{fixtureId}\" --out <new-report-file>"
            }, SpecJson.Options));
            return 1;
        }
        return 0;
    }
    if (command is "case-spec-plan" or "case-spec-apply")
    {
        var requestedProject = Required("project");
        if (!ReportPathGuard.HasSafeWindowsSpelling(requestedProject))
            throw new AuthoringException("PROJECT_INVALID", "Specify the native project directory using a standard Windows path.");
        if (!ReportPathGuard.HasSafeWindowsSpelling(outDirectory!) || ReportPathGuard.HasFileInParentChain(output) ||
            ReportPathGuard.HasLinkInPath(output) || ReportPathGuard.HasMultipleHardLinks(output) || File.Exists(output) || Directory.Exists(output))
            throw new AuthoringException("REPORT_DESTINATION_INVALID", "Case specification output must be a new, unlinked file outside the selected project.");
        var projectRoot = NormalizeOutputDirectory(requestedProject);
        if (PathsOverlap(projectRoot, output))
            throw new AuthoringException("REPORT_DESTINATION_INVALID", "Case specification output must be outside the selected project.");
        ApplicationAuthoringService.ValidateNoLinks(projectRoot);
        var fixtureId = Required("fixture-id");
        var markdown = File.ReadAllText(Required("markdown"));
        var nativeInput = SpecJson.Read<AutomationSpec>(Required("spec"));
        var context = SpecJson.Read<AuthoringContext>(Path.Combine(Required("context"), "context.json"));
        var planner = new FixtureSpecificationPlanner();
        var approvedPlan = command == "case-spec-apply"
            ? SpecJson.Read<CaseSpecificationPlan>(Required("plan")) : null;
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(output))!);
        var caseReport = new FileStream(output, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        CaseSpecificationPlan? committedCase = null;
        CaseSpecificationPlan result;
        try
        {
            result = command == "case-spec-plan"
                ? planner.PlanCase(projectRoot, Required("version"), fixtureId, markdown, nativeInput, context, Required("markdown"))
                : planner.ApplyCase(projectRoot, Required("version"), fixtureId, markdown, nativeInput, context, approvedPlan!, Required("markdown"));
            if (command == "case-spec-apply") committedCase = result;
            if (command == "case-spec-apply" && Environment.GetEnvironmentVariable("PIXEL_AUTHORING_TEST_FAIL_CASE_REPORT_WRITE") == "1")
                throw new IOException("Injected case report write failure.");
            JsonSerializer.Serialize(caseReport, result, SpecJson.Options);
            caseReport.Flush(flushToDisk: true);
            caseReport.Dispose();
        }
        catch (Exception ex) when (committedCase is not null)
        {
            try { caseReport.Dispose(); } catch { }
            try { if (File.Exists(output)) File.Delete(output); } catch { }
            Console.Error.WriteLine(JsonSerializer.Serialize(new
            {
                code = "CASE_APPLIED_REPORT_FAILED",
                outcome = "committed",
                message = $"Case {committedCase.CaseId} was committed in fixture {committedCase.FixtureId}, but report '{output}' could not be published: {ex.Message}",
                fixtureId = committedCase.FixtureId,
                caseId = committedCase.CaseId,
                readback = $"spec-read --project \"{projectRoot}\" --version \"{committedCase.Version}\" --fixture-id \"{committedCase.FixtureId}\" --case-id \"{committedCase.CaseId}\" --out <new-report-file>"
            }, SpecJson.Options));
            return 1;
        }
        catch (MarkdownDraftException ex)
        {
            caseReport.Dispose();
            if (File.Exists(output)) File.Delete(output);
            var diagnostic = new AuthoringDiagnostic("SPECIFICATION_INVALID", command, ex.Message,
                File: ex.File, Line: ex.Line);
            Console.Error.WriteLine(JsonSerializer.Serialize(diagnostic, SpecJson.Options));
            return 2;
        }
        catch
        {
            caseReport.Dispose();
            if (File.Exists(output)) File.Delete(output);
            throw;
        }
        try
        {
            PrintControlCaptureReview(result.SelectedControlCaptures);
            if (committedCase is not null && Environment.GetEnvironmentVariable("PIXEL_AUTHORING_TEST_FAIL_CASE_STDOUT") == "1")
                throw new IOException("Injected case summary output failure.");
            Console.WriteLine($"{(command == "case-spec-plan" ? "Planned" : "Applied")} case {result.CaseId} in fixture {result.FixtureId}, project {result.ProjectId} version {result.Version}.");
        }
        catch (Exception ex) when (committedCase is not null)
        {
            Console.Error.WriteLine(JsonSerializer.Serialize(new
            {
                code = "CASE_APPLIED_SUMMARY_FAILED",
                outcome = "committed",
                message = $"Case {committedCase.CaseId} was committed in fixture {committedCase.FixtureId}; its report was published at '{output}', but the console summary failed: {ex.Message}",
                fixtureId = committedCase.FixtureId,
                caseId = committedCase.CaseId,
                reportPath = output,
                readback = $"spec-read --project \"{projectRoot}\" --version \"{committedCase.Version}\" --fixture-id \"{committedCase.FixtureId}\" --case-id \"{committedCase.CaseId}\" --out <new-report-file>"
            }, SpecJson.Options));
            return 1;
        }
        return 0;
    }
    if (command is "case-attach-plan" or "case-attach-apply")
    {
        var requestedProject = Required("project");
        if (!ReportPathGuard.HasSafeWindowsSpelling(requestedProject))
            throw new AuthoringException("PROJECT_INVALID", "Specify the native project directory using a standard Windows path.");
        if (!ReportPathGuard.HasSafeWindowsSpelling(outDirectory!) || ReportPathGuard.HasFileInParentChain(output) ||
            ReportPathGuard.HasLinkInPath(output) || ReportPathGuard.HasMultipleHardLinks(output) || File.Exists(output) || Directory.Exists(output))
            throw new AuthoringException("REPORT_DESTINATION_INVALID", "Case attachment output must be a new, unlinked file outside the selected project.");
        var projectRoot = NormalizeOutputDirectory(requestedProject);
        if (PathsOverlap(projectRoot, output))
            throw new AuthoringException("REPORT_DESTINATION_INVALID", "Case attachment output must be outside the selected project.");
        ApplicationAuthoringService.ValidateNoLinks(projectRoot);
        var fixtureId = Required("fixture-id");
        var caseId = Required("case-id");
        var markdown = File.ReadAllText(Required("markdown"));
        var nativeInput = SpecJson.Read<AutomationSpec>(Required("spec"));
        var context = SpecJson.Read<AuthoringContext>(Path.Combine(Required("context"), "context.json"));
        var planner = new FixtureSpecificationPlanner();
        var approvedPlan = command == "case-attach-apply"
            ? SpecJson.Read<CaseSpecificationAttachmentPlan>(Required("plan")) : null;
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(output))!);
        var attachmentReportStream = new FileStream(output, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        CaseSpecificationAttachmentPlan? committed = null;
        CaseSpecificationAttachmentPlan result;
        try
        {
            result = command == "case-attach-plan"
                ? planner.PlanAttachCase(projectRoot, Required("version"), fixtureId, caseId, markdown, nativeInput, context, Required("markdown"))
                : planner.ApplyAttachCase(projectRoot, Required("version"), fixtureId, caseId, markdown, nativeInput, context, approvedPlan!, Required("markdown"));
            if (command == "case-attach-apply") committed = result;
            if (committed is not null && Environment.GetEnvironmentVariable("PIXEL_AUTHORING_TEST_FAIL_ATTACHMENT_REPORT_WRITE") == "1")
                throw new IOException("Injected attachment report write failure.");
            JsonSerializer.Serialize(attachmentReportStream, result, SpecJson.Options);
            attachmentReportStream.Flush(flushToDisk: true);
            attachmentReportStream.Dispose();
        }
        catch (Exception ex) when (committed is not null)
        {
            try { attachmentReportStream.Dispose(); } catch { }
            try { if (File.Exists(output)) File.Delete(output); } catch { }
            Console.Error.WriteLine(JsonSerializer.Serialize(new
            {
                code = "CASE_ATTACHMENT_APPLIED_REPORT_FAILED",
                outcome = "committed",
                message = $"Case {committed.CaseId} was committed in fixture {committed.FixtureId}, but report '{output}' could not be published: {ex.Message}",
                fixtureId = committed.FixtureId,
                caseId = committed.CaseId,
                readback = $"spec-read --project \"{projectRoot}\" --version \"{committed.Version}\" --fixture-id \"{committed.FixtureId}\" --case-id \"{committed.CaseId}\" --out <new-report-file>"
            }, SpecJson.Options));
            return 1;
        }
        catch (MarkdownDraftException ex)
        {
            attachmentReportStream.Dispose();
            if (File.Exists(output)) File.Delete(output);
            var diagnostic = new AuthoringDiagnostic("SPECIFICATION_INVALID", command, ex.Message, File: ex.File, Line: ex.Line);
            Console.Error.WriteLine(JsonSerializer.Serialize(diagnostic, SpecJson.Options));
            return 2;
        }
        catch
        {
            attachmentReportStream.Dispose();
            if (File.Exists(output)) File.Delete(output);
            throw;
        }
        try
        {
            PrintControlCaptureReview(result.SelectedControlCaptures);
            if (committed is not null && Environment.GetEnvironmentVariable("PIXEL_AUTHORING_TEST_FAIL_ATTACHMENT_STDOUT") == "1")
                throw new IOException("Injected attachment summary output failure.");
            Console.WriteLine($"{(command == "case-attach-plan" ? "Planned" : "Applied")} attachment to case {result.CaseId} in fixture {result.FixtureId}, project {result.ProjectId} version {result.Version}.");
        }
        catch (Exception ex) when (committed is not null)
        {
            Console.Error.WriteLine(JsonSerializer.Serialize(new
            {
                code = "CASE_ATTACHMENT_APPLIED_SUMMARY_FAILED",
                outcome = "committed",
                message = $"Case {committed.CaseId} was committed in fixture {committed.FixtureId}; its report was published at '{output}', but the console summary failed: {ex.Message}",
                fixtureId = committed.FixtureId,
                caseId = committed.CaseId,
                reportPath = output,
                readback = $"spec-read --project \"{projectRoot}\" --version \"{committed.Version}\" --fixture-id \"{committed.FixtureId}\" --case-id \"{committed.CaseId}\" --out <new-report-file>"
            }, SpecJson.Options));
            return 1;
        }
        return 0;
    }
    if (command is "case-edit-plan" or "case-edit-apply" or "case-regenerate-plan" or "case-regenerate-apply")
    {
        var requestedProject = Required("project");
        if (!ReportPathGuard.HasSafeWindowsSpelling(requestedProject))
            throw new AuthoringException("PROJECT_INVALID", "Specify the native project directory using a standard Windows path.");
        if (!ReportPathGuard.HasSafeWindowsSpelling(outDirectory!) || ReportPathGuard.HasFileInParentChain(output) ||
            ReportPathGuard.HasLinkInPath(output) || ReportPathGuard.HasMultipleHardLinks(output) || File.Exists(output) || Directory.Exists(output))
            throw new AuthoringException("REPORT_DESTINATION_INVALID", "Case operation output must be a new, unlinked file outside the selected project.");
        var projectRoot = NormalizeOutputDirectory(requestedProject);
        if (PathsOverlap(projectRoot, output))
            throw new AuthoringException("REPORT_DESTINATION_INVALID", "Case operation output must be outside the selected project.");
        ApplicationAuthoringService.ValidateNoLinks(projectRoot);
        var fixtureId = Required("fixture-id");
        var caseId = Required("case-id");
        var version = Required("version");
        var markdown = File.ReadAllText(Required("markdown"));
        var workflow = SpecJson.Read<AutomationSpec>(Required("spec"));
        var context = SpecJson.Read<AuthoringContext>(Path.Combine(Required("context"), "context.json"));
        var isRegeneration = command.StartsWith("case-regenerate-", StringComparison.Ordinal);
        var applying = command.EndsWith("-apply", StringComparison.Ordinal);
        CaseEditPlan? approvedEdit = null;
        CaseRegenerationPlan? approvedRegeneration = null;
        if (applying)
        {
            using var approvalDocument = JsonDocument.Parse(File.ReadAllText(Required("plan")));
            var operation = approvalDocument.RootElement.TryGetProperty("operation", out var operationValue) &&
                operationValue.ValueKind == JsonValueKind.String ? operationValue.GetString() : null;
            var expectedOperation = isRegeneration ? "case-regeneration" : "scoped-edit";
            if (!string.Equals(operation, expectedOperation, StringComparison.Ordinal))
                throw new AuthoringException(isRegeneration ? "CASE_REGENERATION_APPROVAL_REQUIRED" : "CASE_EDIT_PLAN_REQUIRED",
                    $"'{command}' requires a saved '{expectedOperation}' approval.");
            if (isRegeneration) approvedRegeneration = SpecJson.Read<CaseRegenerationPlan>(Required("plan"));
            else approvedEdit = SpecJson.Read<CaseEditPlan>(Required("plan"));
        }
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(output))!);
        using var reportStream = new FileStream(output, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        object result;
        string? committedCaseId = null;
        string? committedVersion = null;
        try
        {
            if (isRegeneration)
            {
                var planner = new CaseRegenerationPlanner();
                var regeneration = applying
                    ? planner.ApplyRegeneration(projectRoot, version, fixtureId, caseId, markdown, workflow, context, approvedRegeneration!)
                    : planner.PlanRegeneration(projectRoot, version, fixtureId, caseId, markdown, workflow, context, Required("markdown"));
                result = regeneration;
                if (applying) { committedCaseId = regeneration.CaseId; committedVersion = regeneration.Version; }
            }
            else
            {
                var planner = new CaseEditPlanner();
                var edit = applying
                    ? planner.Apply(projectRoot, version, fixtureId, caseId, markdown, workflow, context, approvedEdit!)
                    : planner.Plan(projectRoot, version, fixtureId, caseId, markdown, workflow, context, Required("markdown"));
                result = edit;
                if (applying) { committedCaseId = edit.CaseId; committedVersion = edit.Version; }
            }
            var reportFailureSwitch = isRegeneration
                ? "PIXEL_AUTHORING_TEST_FAIL_CASE_REGENERATION_REPORT_WRITE"
                : "PIXEL_AUTHORING_TEST_FAIL_CASE_EDIT_REPORT_WRITE";
            if (committedCaseId is not null && Environment.GetEnvironmentVariable(reportFailureSwitch) == "1")
                throw new IOException("Injected case operation report write failure.");
            JsonSerializer.Serialize(reportStream, result, SpecJson.Options);
            reportStream.Flush(flushToDisk: true);
        }
        catch (Exception ex) when (committedCaseId is not null)
        {
            try { reportStream.Dispose(); } catch { }
            try { if (File.Exists(output)) File.Delete(output); } catch { }
            Console.Error.WriteLine(JsonSerializer.Serialize(new
            {
                code = isRegeneration ? "CASE_REGENERATION_APPLIED_REPORT_FAILED" : "CASE_EDIT_APPLIED_REPORT_FAILED",
                outcome = "committed",
                message = $"Case {committedCaseId} was committed in fixture {fixtureId}, but report '{output}' could not be published: {ex.Message}",
                fixtureId,
                caseId = committedCaseId,
                readback = $"spec-read --project \"{projectRoot}\" --version \"{committedVersion}\" --fixture-id \"{fixtureId}\" --case-id \"{committedCaseId}\" --out <new-report-file>"
            }, SpecJson.Options));
            return 1;
        }
        catch (MarkdownDraftException ex)
        {
            reportStream.Dispose();
            if (File.Exists(output)) File.Delete(output);
            var diagnostic = new AuthoringDiagnostic("SPECIFICATION_INVALID", command, ex.Message, File: ex.File, Line: ex.Line);
            Console.Error.WriteLine(JsonSerializer.Serialize(diagnostic, SpecJson.Options));
            return 2;
        }
        catch
        {
            reportStream.Dispose();
            if (File.Exists(output)) File.Delete(output);
            throw;
        }
        try
        {
            PrintControlCaptureReview(result switch
            {
                CaseEditPlan edit => edit.SelectedControlCaptures,
                CaseRegenerationPlan regeneration => regeneration.SelectedControlCaptures,
                _ => null
            });
            var summaryFailureSwitch = isRegeneration
                ? "PIXEL_AUTHORING_TEST_FAIL_CASE_REGENERATION_STDOUT"
                : "PIXEL_AUTHORING_TEST_FAIL_CASE_EDIT_STDOUT";
            if (committedCaseId is not null && Environment.GetEnvironmentVariable(summaryFailureSwitch) == "1")
                throw new IOException("Injected case operation summary output failure.");
            Console.WriteLine($"{(applying ? "Applied" : "Planned")} {(isRegeneration ? "full-case regeneration" : "scoped case edit")} for case {caseId} in fixture {fixtureId}, project {projectRoot} version {version}.");
        }
        catch (Exception ex) when (committedCaseId is not null)
        {
            Console.Error.WriteLine(JsonSerializer.Serialize(new
            {
                code = isRegeneration ? "CASE_REGENERATION_APPLIED_SUMMARY_FAILED" : "CASE_EDIT_APPLIED_SUMMARY_FAILED",
                outcome = "committed",
                message = $"Case {committedCaseId} was committed in fixture {fixtureId}; its report was published at '{output}', but the console summary failed: {ex.Message}",
                fixtureId,
                caseId = committedCaseId,
                reportPath = output,
                readback = $"spec-read --project \"{projectRoot}\" --version \"{committedVersion}\" --fixture-id \"{fixtureId}\" --case-id \"{committedCaseId}\" --out <new-report-file>"
            }, SpecJson.Options));
            return 1;
        }
        return 0;
    }
    AuthoringReport report;
    if (command == "scaffold")
    {
        var requestedSpecPath = Required("spec");
        if (!ReportPathGuard.HasSafeWindowsSpelling(requestedSpecPath))
            throw new AuthoringException("REPORT_DESTINATION_INVALID", "Scaffold input spec must use a standard drive or relative path without device prefixes or alternate data streams.");
        var specPath = Path.GetFullPath(requestedSpecPath);
        var reportPath = output + ".report.json";
        ValidateScaffoldReportDestination(reportPath, specPath);
        var spec = SpecJson.Read<AutomationSpec>(specPath);
        var context = SpecJson.Read<AuthoringContext>(Path.Combine(Required("context"), "context.json"));
        report = new ProjectExporter().Scaffold(spec, context, output);
        if (report.Success)
        {
            var project = new Pixel.Automation.RunTime.Serialization.JsonSerializer()
                .Deserialize<Pixel.Automation.Core.Models.AutomationProject>(report.ProjectFile!);
            Console.WriteLine($"Project scaffold {project.ProjectId} version {project.AvailableVersions.Single().Version}; state={report.ProjectState}; file={report.ProjectFile}");
        }
        SpecJson.Write(reportPath, report);
        Console.WriteLine(JsonSerializer.Serialize(report, SpecJson.Options));
        return report.Success ? 0 : 2;
    }
    if (command == "verify")
    {
        var projectDirectory = Path.GetFullPath(Required("project"));
        ProjectExporter.VerifyNative(projectDirectory, verifyRuntimeContext);
        var serializer = new Pixel.Automation.RunTime.Serialization.JsonSerializer();
        var projectPath = Directory.GetFiles(projectDirectory, "*.atm").Single();
        var project = serializer.Deserialize<Pixel.Automation.Core.Models.AutomationProject>(projectPath);
        var version = project.AvailableVersions.MaxBy(v => v.Version)!;
        var references = serializer.Deserialize<Pixel.Automation.Core.Models.ProjectReferences>(
            Path.Combine(projectDirectory, version.ToString(), "References.ref"));
        report = new() { ProjectFile = projectPath, ProjectState = NativeProjectVerifier.ClassifyProject(projectDirectory) };
        Console.WriteLine(report.ProjectState switch
        {
            "scaffold" => "Native project is valid; no fixtures are registered (scaffold, not a runnable suite).",
            "not-runnable" => $"Native project is valid and registers {references.Fixtures.Count} fixture(s), but has no eligible tests.",
            _ => $"Native project is runnable and registers {references.Fixtures.Count} fixture(s)."
        });
    }
    else if (command == "run-local")
    {
        if (!ReportPathGuard.HasSafeWindowsSpelling(Required("project")) ||
            !ReportPathGuard.HasSafeWindowsSpelling(Required("runner")) ||
            options.TryGetValue("--applications", out var applicationsInventory) && !ReportPathGuard.HasSafeWindowsSpelling(applicationsInventory) ||
            !ReportPathGuard.HasSafeWindowsSpelling(Required("workspace")) ||
            !ReportPathGuard.HasSafeWindowsSpelling(outDirectory!))
            throw new AuthoringException("RUN_WORKSPACE_INVALID", "Project, runner, workspace, and report paths must use standard drive or relative paths without device prefixes or alternate data streams.");
        var workspace = Path.GetFullPath(Required("workspace"));
        var projectPath = Path.GetFullPath(Required("project"));
        var runnerPath = Path.GetFullPath(Required("runner"));
        var applicationInventoryPath = options.TryGetValue("--applications", out applicationsInventory)
            ? Path.GetFullPath(applicationsInventory) : null;
        if (applicationInventoryPath != null)
        {
            ApplicationAuthoringService.ValidateNoLinks(applicationInventoryPath);
            if (!Directory.Exists(applicationInventoryPath))
                throw new AuthoringException("RUN_APPLICATION_MISSING", $"Selected application inventory '{applicationInventoryPath}' does not exist.");
        }
        if (PathsOverlap(workspace, projectPath) || PathsOverlap(workspace, runnerPath) ||
            applicationInventoryPath != null && PathsOverlap(workspace, applicationInventoryPath))
            throw new AuthoringException("RUN_WORKSPACE_INVALID", "The disposable run workspace must be separate from the source project, selected runner runtime, and application inventory.");
        var resultPath = Path.GetFullPath(outDirectory!);
        var relativeResult = Path.GetRelativePath(workspace, resultPath);
        var protectedRunnerPaths = new[] { "runtime", "package", "evidence", "selected-project.zip" }
            .Select(name => Path.Combine(workspace, name)).ToArray();
        var reportOverlapsRunnerArtifacts = protectedRunnerPaths.Any(path => PathsOverlap(resultPath, path));
        var existingWorkspaceEntries = Directory.Exists(workspace) ? Directory.EnumerateFileSystemEntries(workspace).ToArray() : [];
        if (!ReportPathGuard.HasSafeWindowsSpelling(Required("workspace")) || !ReportPathGuard.HasSafeWindowsSpelling(outDirectory!) ||
            relativeResult == "." || Path.IsPathRooted(relativeResult) || existingWorkspaceEntries.Length > 0 || reportOverlapsRunnerArtifacts ||
            Directory.Exists(resultPath) || File.Exists(resultPath) ||
            ReportPathGuard.HasFileInParentChain(resultPath) || ReportPathGuard.HasLinkInPath(resultPath) ||
            ReportPathGuard.HasMultipleHardLinks(resultPath) ||
            relativeResult == ".." || relativeResult.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal))
            throw new AuthoringException("REPORT_DESTINATION_INVALID", "run-local --out must be a new, unlinked file inside a new or empty --workspace and must not overlap runner-owned artifacts.");

        Directory.CreateDirectory(workspace);
        Directory.CreateDirectory(Path.GetDirectoryName(resultPath)!);
        using var reservedReport = new FileStream(resultPath, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.Read);
        LocalRunReport result;
        try
        {
            result = new LocalRunService().Run(new LocalRunRequest(
                projectPath, Required("version"), options.GetValueOrDefault("--fixture"), options.GetValueOrDefault("--case"),
                runnerPath, workspace, resultPath, applicationInventoryPath));
            var reportJson = JsonSerializer.Serialize(result, SpecJson.Options);
            reservedReport.SetLength(0);
            using (var writer = new StreamWriter(reservedReport, leaveOpen: true))
            {
                writer.Write(reportJson);
                writer.Flush();
            }
            reservedReport.Flush(true);
        }
        catch
        {
            reservedReport.Dispose();
            if (File.Exists(resultPath)) File.Delete(resultPath);
            throw;
        }
        Console.WriteLine(JsonSerializer.Serialize(result, SpecJson.Options));
        return result.Outcome switch
        {
            "passed" => 0,
            "zeroExecuted" => 2,
            _ => 1
        };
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

static void LoadProjectPins(StepRequest request, Dictionary<string, string> options)
{
    if (!options.TryGetValue("--project", out var projectRoot)) return;
    var referencesPath = Path.Combine(Path.GetFullPath(projectRoot), "References.ref");
    var references = new Pixel.Automation.RunTime.Serialization.JsonSerializer()
        .Deserialize<Pixel.Automation.Core.Models.ProjectReferences>(referencesPath);
    foreach (var reference in references.ControlReferences)
        if (reference.Version is not null)
            request.NativeControlVersionPins[$"{reference.ApplicationId}/{reference.ControlId}"] = reference.Version.ToString();
}

static string[]? NormalizeCatalogApplicationIds(string[]? ids)
{
    if (ids == null) return null;
    var normalized = new List<string>(ids.Length);
    foreach (var raw in ids)
    {
        if (string.IsNullOrWhiteSpace(raw) || !Guid.TryParse(raw, out var parsed))
            throw new AuthoringException("CATALOG_SCOPE_INVALID", $"Application ID '{raw}' is not a native GUID.");
        normalized.Add(parsed.ToString("D"));
    }
    if (normalized.Count == 0 || normalized.Distinct(StringComparer.OrdinalIgnoreCase).Count() != normalized.Count)
        throw new AuthoringException("CATALOG_SCOPE_INVALID", "Specify one or more distinct native GUIDs in --application-ids.");
    return normalized.ToArray();
}

static void PrintControlCaptureReview(IReadOnlyList<ControlCaptureEvidence>? captures)
{
    foreach (var capture in captures ?? [])
        Console.WriteLine($"Control {capture.ApplicationId}/{capture.ControlId}@{capture.Version}; pin={capture.Disposition}; screen={capture.ScreenId ?? "<none>"}; sha256={capture.CaptureSha256}.");
}

static void EnsureNoCatalogOutputLinks(params string[] paths)
{
    foreach (var path in paths)
        if (ReportPathGuard.HasLinkInPath(path))
            throw new AuthoringException("CATALOG_OUTPUT_LINK_NOT_ALLOWED", $"Catalog output path '{Path.GetFullPath(path)}' contains a symbolic link or junction.");
}

static bool WriteCatalogOutputIfChanged<T>(string path, T value)
{
    EnsureNoCatalogOutputLinks(path);
    var json = SpecJson.Serialize(value);
    if (File.Exists(path) && string.Equals(File.ReadAllText(path), json, StringComparison.Ordinal)) return false;
    SpecJson.Write(path, value);
    return true;
}

static string? FindSavedContext(string projectDirectory)
{
    for (var current = new DirectoryInfo(Path.GetFullPath(projectDirectory)); current != null; current = current.Parent)
    {
        var candidate = Path.Combine(current.FullName, "authoring-context.json");
        if (File.Exists(candidate)) return candidate;
    }
    return null;
}

static string NormalizeOutputDirectory(string path) => Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));

static bool PathsOverlap(string firstPath, string secondPath)
{
    var first = Path.TrimEndingDirectorySeparator(Path.GetFullPath(firstPath));
    var second = Path.TrimEndingDirectorySeparator(Path.GetFullPath(secondPath));
    return string.Equals(first, second, StringComparison.OrdinalIgnoreCase) ||
        IsPathBelow(first, second) || IsPathBelow(second, first);
}

static bool IsPathBelow(string path, string root)
{
    var prefix = Path.TrimEndingDirectorySeparator(root) + Path.DirectorySeparatorChar;
    return path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase);
}

static void ValidateScaffoldReportDestination(string reportPath, string specPath)
{
    var full = Path.GetFullPath(reportPath);
    if (ReportPathGuard.SameExistingFile(specPath, reportPath) ||
        string.Equals(full, Path.GetFullPath(specPath), StringComparison.OrdinalIgnoreCase) ||
        !ReportPathGuard.HasSafeWindowsSpelling(reportPath) || Directory.Exists(full) ||
        ReportPathGuard.HasFileInParentChain(full) || ReportPathGuard.HasMultipleHardLinks(full) || ReportPathGuard.HasLinkInPath(full))
        throw new AuthoringException("REPORT_DESTINATION_INVALID", $"Scaffold report destination '{full}' overlaps its input spec or is a directory, linked path, hard link, or has a file in its parent chain.");
}

static class ReportPathGuard
{
    public static bool HasSafeWindowsSpelling(string path)
    {
        if (path.StartsWith(@"\\?\", StringComparison.Ordinal) || path.StartsWith(@"\\.\", StringComparison.Ordinal)) return false;
        for (var i = 0; i < path.Length; i++)
            if (path[i] == ':' && !(i == 1 && char.IsLetter(path[0]))) return false;
        return true;
    }

    public static bool HasFileInParentChain(string path)
    {
        for (var parent = Path.GetDirectoryName(Path.GetFullPath(path)); parent is not null; parent = Path.GetDirectoryName(parent))
            if (File.Exists(parent)) return true;
        return false;
    }

    public static bool HasLinkInPath(string path)
    {
        var full = Path.GetFullPath(path);
        var current = Path.GetPathRoot(full)!;
        foreach (var part in full[current.Length..].Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries))
        {
            current = Path.Combine(current, part);
            if (!File.Exists(current) && !Directory.Exists(current)) continue;
            if ((File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0) return true;
        }
        return false;
    }

    public static bool HasMultipleHardLinks(string path)
    {
        if (!File.Exists(path)) return false;
        using var handle = File.OpenHandle(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        // Fail closed if Windows cannot provide file identity metadata. An existing report
        // destination must never be allowed to alias protected data through a hard link.
        return !GetFileInformationByHandle(handle, out var info) || info.NumberOfLinks > 1;
    }

    public static bool SameExistingFile(string firstPath, string secondPath)
    {
        if (!File.Exists(firstPath) || !File.Exists(secondPath)) return false;
        using var first = File.OpenHandle(firstPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var second = File.OpenHandle(secondPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        // Fail closed when an existing path cannot be identified safely.
        if (!GetFileInformationByHandle(first, out var firstInfo) || !GetFileInformationByHandle(second, out var secondInfo))
            return true;
        return firstInfo.VolumeSerialNumber == secondInfo.VolumeSerialNumber &&
            firstInfo.FileIndexHigh == secondInfo.FileIndexHigh && firstInfo.FileIndexLow == secondInfo.FileIndexLow;
    }

    [System.Runtime.InteropServices.DllImport("kernel32.dll", SetLastError = true)]
    [return: System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.Bool)]
    private static extern bool GetFileInformationByHandle(Microsoft.Win32.SafeHandles.SafeFileHandle handle, out ByHandleFileInformation info);

    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
    private struct ByHandleFileInformation
    {
        public uint FileAttributes;
        public uint CreationTimeLow, CreationTimeHigh;
        public uint LastAccessTimeLow, LastAccessTimeHigh;
        public uint LastWriteTimeLow, LastWriteTimeHigh;
        public uint VolumeSerialNumber;
        public uint FileSizeHigh, FileSizeLow;
        public uint NumberOfLinks;
        public uint FileIndexHigh, FileIndexLow;
    }
}

