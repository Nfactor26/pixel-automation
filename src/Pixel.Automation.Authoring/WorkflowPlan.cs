using System.Text.RegularExpressions;
using Pixel.Automation.Core;
using Pixel.Automation.Core.Arguments;

namespace Pixel.Automation.Authoring;

/// <summary>
/// A planning-oriented input contract. Lifecycle stage and application scope are
/// explicit, while component configuration remains validated by the native spec exporter.
/// </summary>
public sealed class WorkflowPlan
{
    public int SchemaVersion { get; set; } = 1;
    public string Name { get; set; } = "";
    public string Namespace { get; set; } = "";
    public string Version { get; set; } = "1.0.0.0";
    public List<string> Applications { get; set; } = [];
    public Dictionary<string, string> DataModels { get; set; } = [];
    public List<DataSourceSpec> DataSources { get; set; } = [];
    public string Initialization { get; set; } = "";
    public List<SequencePlan> EnvironmentSetup { get; set; } = [];
    public List<SequencePlan> EnvironmentTeardown { get; set; } = [];
    public List<WorkflowFixturePlan> Fixtures { get; set; } = [];
    public List<ScenarioCheck>? ScenarioChecks { get; set; }
}

public sealed class SequencePlan
{
    public string Key { get; set; } = "";
    public string Name { get; set; } = "";
    public string Application { get; set; } = "";
    public List<WorkflowActionPlan> Actions { get; set; } = [];
}

public sealed class WorkflowFixturePlan
{
    public string Key { get; set; } = "";
    public string Name { get; set; } = "";
    public string Initialization { get; set; } = "";
    public List<SequencePlan> OneTimeSetup { get; set; } = [];
    public List<SequencePlan> OneTimeTeardown { get; set; } = [];
    public List<SequencePlan> Setup { get; set; } = [];
    public List<SequencePlan> Teardown { get; set; } = [];
    public List<WorkflowTestPlan> Tests { get; set; } = [];
}

public sealed class WorkflowTestPlan
{
    public string Key { get; set; } = "";
    public string Name { get; set; } = "";
    public string DataSource { get; set; } = "";
    public string Initialization { get; set; } = "";
    public List<ScriptVariablePlan> ScriptVariables { get; set; } = [];
    public List<SequencePlan> Sequences { get; set; } = [];
}

/// <summary>A typed per-test variable; the compiler emits a default-initialized C# declaration.</summary>
public sealed class ScriptVariablePlan
{
    public string Name { get; set; } = "";
    public string Type { get; set; } = "";
}

/// <summary>An action is one catalogue component; Control is always a captured-control alias.</summary>
public sealed class WorkflowActionPlan
{
    public string Key { get; set; } = "";
    public string? ScenarioStepKey { get; set; }
    public List<string> ScenarioCheckKeys { get; set; } = [];
    public List<string> InstructionIds { get; set; } = [];
    public string Component { get; set; } = "";
    public string? Name { get; set; }
    public string? Control { get; set; }
    public string? ControlVersion { get; set; }
    public List<ControlSpec> ControlPath { get; set; } = [];
    public Dictionary<string, System.Text.Json.JsonElement> Properties { get; set; } = [];
    public Dictionary<string, ArgumentSpec> Arguments { get; set; } = [];
    /// <summary>Native output argument name -> declared test script-variable name.</summary>
    public Dictionary<string, string> Outputs { get; set; } = [];
    public Dictionary<string, string> Scripts { get; set; } = [];
    /// <summary>Method body for ExecuteAsyncScriptActorComponent; the compiler supplies Pixel's delegate scaffold.</summary>
    public string? ScriptBody { get; set; }
    public Dictionary<string, List<WorkflowActionPlan>> Slots { get; set; } = [];
}

public static class WorkflowPlanCompiler
{
    public static AutomationSpec Compile(WorkflowPlan plan)
    {
        if (plan.SchemaVersion != 1)
            throw new AuthoringException("PLAN_SCHEMA_VERSION", "Only workflow plan schemaVersion 1 is supported.");
        var dataModels = new Dictionary<string, string>(plan.DataModels);
        if (!dataModels.Values.Any(source => Regex.IsMatch(source,
                @"\b(class|struct|record)\s+ProcessDataModel\b", RegexOptions.CultureInvariant)))
        {
            const string file = "ProcessDataModel.cs";
            if (dataModels.ContainsKey(file))
                throw new AuthoringException("MODEL_FILE_CONFLICT", "ProcessDataModel.cs is present but does not define ProcessDataModel.");
            dataModels[file] = $"namespace {plan.Namespace}; public class ProcessDataModel {{ }}";
        }
        var dataSources = AutomationSpecDefaults.EnsureDefaultEmptyDataSource(plan.DataSources);
        foreach (var source in dataSources.Where(source => source.Rows is { Count: > 0 } || source.Fields is { Count: > 0 }))
            GenerateTypedRows(plan, source, dataModels);
        var stepKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var source in dataSources)
        {
            if (string.IsNullOrWhiteSpace(source.Key) || !stepKeys.Add(source.Key))
                throw new AuthoringException("PLAN_DATA_SOURCE_KEY", $"Data source keys must be nonempty and unique: '{source.Key}'.");
        }
        return new AutomationSpec
        {
            SchemaVersion = plan.SchemaVersion,
            Name = plan.Name,
            Namespace = plan.Namespace,
            Version = plan.Version,
            Applications = [.. plan.Applications],
            DataModels = dataModels,
            DataSources = dataSources,
            ScenarioChecks = plan.ScenarioChecks,
            Initialization = plan.Initialization,
            Setup = CompileSequences(plan.EnvironmentSetup, stepKeys),
            Teardown = CompileSequences(plan.EnvironmentTeardown, stepKeys),
            Fixtures = plan.Fixtures.Select(fixture => new FixtureSpec
            {
                Key = UniqueKey(fixture.Key, stepKeys),
                Name = fixture.Name,
                Initialization = fixture.Initialization,
                OneTimeSetup = CompileSequences(fixture.OneTimeSetup, stepKeys),
                OneTimeTeardown = CompileSequences(fixture.OneTimeTeardown, stepKeys),
                Setup = CompileSequences(fixture.Setup, stepKeys),
                Teardown = CompileSequences(fixture.Teardown, stepKeys),
                Tests = fixture.Tests.Select(test => new TestSpec
                {
                    Key = UniqueKey(test.Key, stepKeys),
                    Name = test.Name,
                    DataSource = test.DataSource,
                    Initialization = CompileInitialization(test),
                    Steps = CompileSequences(test.Sequences, stepKeys, BuildVariableMap(test))
                }).ToList()
            }).ToList()
        };
    }

    private static void GenerateTypedRows(WorkflowPlan plan, DataSourceSpec source, Dictionary<string, string> models)
    {
        if (source.Fields is not { Count: > 0 } || source.Rows is not { Count: > 0 })
            throw new AuthoringException("PLAN_TYPED_ROWS", $"Typed data source '{source.Key}' requires fields and at least one row.");
        var fields = source.Fields;
        var rowsData = source.Rows;
        var allowed = new Dictionary<string, string>(StringComparer.Ordinal) { ["string"] = "string", ["int"] = "int", ["bool"] = "bool", ["double"] = "double" };
        if (fields.Any(field => !Regex.IsMatch(field.Name, @"^[A-Za-z_][A-Za-z0-9_]*$") || !allowed.ContainsKey(field.Type)))
            throw new AuthoringException("PLAN_TYPED_FIELDS", $"Typed data source '{source.Key}' has an invalid field name or unsupported type.");
        if (fields.Select(field => field.Name).Distinct(StringComparer.Ordinal).Count() != fields.Count)
            throw new AuthoringException("PLAN_TYPED_FIELDS", $"Typed data source '{source.Key}' has duplicate field names.");
        foreach (var row in rowsData)
            if (row.Count != fields.Count || fields.Any(field => !row.ContainsKey(field.Name)))
                throw new AuthoringException("PLAN_TYPED_ROW_SHAPE", $"A row in '{source.Key}' must provide exactly the declared fields.");
        var typeName = source.RowType.Split('.').Last();
        if (!Regex.IsMatch(typeName, @"^[A-Za-z_][A-Za-z0-9_]*$"))
            throw new AuthoringException("PLAN_TYPED_ROW_TYPE", $"Invalid typed row type '{source.RowType}'.");
        // Typed row classes belong to this generated project. Ignore an
        // invented namespace from the model and qualify the chosen type name
        // under the authoritative project namespace.
        source.RowType = $"{plan.Namespace}.{typeName}";
        var properties = string.Join(" ", fields.Select(field => $"public {allowed[field.Type]} {field.Name} {{ get; set; }}"));
        models[$"{typeName}.Generated.cs"] = $"namespace {plan.Namespace}; public class {typeName} {{ {properties} }}";
        var rows = string.Join(",", rowsData.Select(row => "new " + source.RowType + " { " + string.Join(",", fields.Select(field => $"{field.Name} = {FormatTypedValue(row[field.Name], field.Type)}")) + " }"));
        source.Kind = "code";
        source.Code = $"System.Collections.Generic.IEnumerable<{source.RowType}> GetDataRows() {{ return new {source.RowType}[] {{ {rows} }}; }}";
        // These fields are WorkflowPlan input syntax, not part of the native Pixel data-source contract.
        source.Fields = null;
        source.Rows = null;
    }

    private static string FormatTypedValue(System.Text.Json.JsonElement value, string type) => type switch
    {
        "string" when value.ValueKind == System.Text.Json.JsonValueKind.String => System.Text.Json.JsonSerializer.Serialize(value.GetString()),
        "int" when int.TryParse(value.ValueKind == System.Text.Json.JsonValueKind.String ? value.GetString() : value.GetRawText(), System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out var number) => number.ToString(System.Globalization.CultureInfo.InvariantCulture),
        "bool" when bool.TryParse(value.ValueKind == System.Text.Json.JsonValueKind.String ? value.GetString() : value.GetRawText(), out var boolean) => boolean ? "true" : "false",
        "double" when double.TryParse(value.ValueKind == System.Text.Json.JsonValueKind.String ? value.GetString() : value.GetRawText(), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var number) => number.ToString("R", System.Globalization.CultureInfo.InvariantCulture),
        _ => throw new AuthoringException("PLAN_TYPED_VALUE", $"Value '{value}' does not match declared type '{type}'.")
    };

    private static List<StepSpec> CompileSequences(IEnumerable<SequencePlan> sequences, HashSet<string> keys,
        IReadOnlyDictionary<string, ScriptVariablePlan>? variables = null) => sequences.Select(sequence =>
    {
        if (string.IsNullOrWhiteSpace(sequence.Application))
            throw new AuthoringException("PLAN_SEQUENCE_APPLICATION", "Every planned sequence must name its application.", sequence.Key);
        return new StepSpec
        {
            Key = UniqueKey(sequence.Key, keys),
            Name = sequence.Name,
            Component = "Pixel.Automation.Core.Components.Sequences.SequenceEntity",
            Application = sequence.Application,
            Slots = new(StringComparer.Ordinal) { ["Children"] = sequence.Actions.Select(action => CompileAction(action, keys, variables)).ToList() }
        };
    }).ToList();

    private static StepSpec CompileAction(WorkflowActionPlan action, HashSet<string> keys,
        IReadOnlyDictionary<string, ScriptVariablePlan>? variables = null)
    {
        var scripts = new Dictionary<string, string>(action.Scripts, StringComparer.Ordinal);
        if (action.ScriptBody is not null)
        {
            if (!action.Component.EndsWith(".ExecuteAsyncScriptActorComponent", StringComparison.Ordinal))
                throw new AuthoringException("SCRIPT_BODY_COMPONENT", "scriptBody is supported only for ExecuteAsyncScriptActorComponent.", action.Key, "scriptBody");
            if (scripts.ContainsKey("ScriptFile"))
                throw new AuthoringException("SCRIPT_BODY_DUPLICATE", "Configure either scriptBody or scripts.ScriptFile, not both.", action.Key, "scriptBody");
            scripts["ScriptFile"] = AsyncScriptTemplate.Create(action.ScriptBody);
        }
        var arguments = new Dictionary<string, ArgumentSpec>(action.Arguments, StringComparer.Ordinal);
        foreach (var output in action.Outputs)
        {
            if (!TryGetOutputType(action.Component, output.Key, out var expectedType))
                throw new AuthoringException("PLAN_UNKNOWN_OUTPUT", $"'{output.Key}' is not a known output argument for {action.Component}.", action.Key, output.Key);
            if (arguments.ContainsKey(output.Key))
                throw new AuthoringException("PLAN_DUPLICATE_OUTPUT", $"Output '{output.Key}' must be configured through outputs, not arguments.", action.Key, output.Key);
            if (variables is null || !variables.TryGetValue(output.Value, out var variable))
                throw new AuthoringException("PLAN_OUTPUT_VARIABLE", $"Output '{output.Key}' refers to undeclared script variable '{output.Value}'.", action.Key, output.Key);
            if (!TypesMatch(variable.Type, expectedType))
                throw new AuthoringException("PLAN_OUTPUT_TYPE", $"Output '{output.Key}' requires '{expectedType}', but '{output.Value}' is declared as '{variable.Type}'.", action.Key, output.Key);
            arguments[output.Key] = new ArgumentSpec { Mode = "binding", Binding = output.Value, Scope = "script", Type = expectedType };
        }
        if (variables is { Count: > 0 } || action.Outputs.Count > 0)
        {
            ValidateScriptBindings(action, arguments, variables);
            ValidateLoop(action, arguments, variables);
        }
        return new StepSpec
        {
            Key = UniqueKey(action.Key, keys),
            ScenarioStepKey = action.ScenarioStepKey,
            ScenarioCheckKeys = action.ScenarioCheckKeys.Count == 0 ? null : [.. action.ScenarioCheckKeys],
            InstructionIds = [.. action.InstructionIds],
            Component = action.Component,
            Name = action.Name,
            Control = action.Control,
            ControlVersion = action.ControlVersion,
            ControlPath = [.. action.ControlPath],
            Properties = new(action.Properties),
            Arguments = arguments,
            Scripts = scripts,
            Slots = action.Slots.ToDictionary(pair => pair.Key,
                pair => pair.Value.Select(child => CompileAction(child, keys, variables)).ToList(), StringComparer.Ordinal)
        };
    }

    private static string CompileInitialization(WorkflowTestPlan test)
    {
        var variables = BuildVariableMap(test);
        var declarations = variables.Values.Select(variable => $"{variable.Type} {variable.Name} = default!;");
        return string.Join(Environment.NewLine, new[] { test.Initialization, string.Join(Environment.NewLine, declarations) }
            .Where(value => !string.IsNullOrWhiteSpace(value)));
    }

    private static Dictionary<string, ScriptVariablePlan> BuildVariableMap(WorkflowTestPlan test)
    {
        var variables = new Dictionary<string, ScriptVariablePlan>(StringComparer.Ordinal);
        foreach (var variable in test.ScriptVariables)
        {
            if (!Regex.IsMatch(variable.Name, @"^[A-Za-z_][A-Za-z0-9_]*$", RegexOptions.CultureInvariant))
                throw new AuthoringException("PLAN_VARIABLE_NAME", $"Invalid script variable name '{variable.Name}'.", test.Key);
            if (!IsSafeTypeName(variable.Type))
                throw new AuthoringException("PLAN_VARIABLE_TYPE", $"Invalid or unsupported script variable type '{variable.Type}'.", test.Key);
            if (!variables.TryAdd(variable.Name, variable))
                throw new AuthoringException("PLAN_DUPLICATE_VARIABLE", $"Script variable '{variable.Name}' is declared more than once.", test.Key);
        }
        return variables;
    }

    private static bool IsSafeTypeName(string type) =>
        Regex.IsMatch(type, @"^[A-Za-z_][A-Za-z0-9_.]*(?:<\s*[A-Za-z_][A-Za-z0-9_.]*(?:<\s*[A-Za-z_][A-Za-z0-9_.]*\s*>)?\s*>)?$", RegexOptions.CultureInvariant);

    private static bool TypesMatch(string actual, string expected) =>
        string.Equals(NormalizeType(actual), NormalizeType(expected), StringComparison.Ordinal);

    private static string NormalizeType(string type) => type.Replace("global::", "", StringComparison.Ordinal).Replace(" ", "", StringComparison.Ordinal);

    private static bool TryGetOutputType(string componentId, string argumentName, out string typeName)
    {
        typeName = "";
        var componentType = new ComponentCatalog().Resolve(componentId);
        var component = Activator.CreateInstance(componentType) as Component;
        var property = ComponentCatalog.Properties(componentType).SingleOrDefault(item => item.Name == argumentName);
        if (component is null || property?.GetValue(component) is not Argument argument ||
            (argument.AllowedModes & ArgumentMode.DataBound) == 0)
            return false;
        var argumentType = argument.GetType();
        while (argumentType is not null)
        {
            if (argumentType.IsGenericType && argumentType.GetGenericTypeDefinition() == typeof(OutArgument<>))
            {
                typeName = FormatType(argument.GetArgumentType());
                return true;
            }
            argumentType = argumentType.BaseType;
        }
        return false;
    }

    private static string FormatType(Type type)
    {
        if (!type.IsGenericType) return type.FullName ?? type.Name;
        var genericName = type.GetGenericTypeDefinition().FullName ?? type.Name;
        genericName = genericName[..genericName.IndexOf('`')];
        return $"{genericName}<{string.Join(",", type.GetGenericArguments().Select(FormatType))}>";
    }

    private static void ValidateScriptBindings(WorkflowActionPlan action, Dictionary<string, ArgumentSpec> arguments,
        IReadOnlyDictionary<string, ScriptVariablePlan>? variables)
    {
        foreach (var binding in arguments.Where(pair => pair.Value.Mode == "binding" && pair.Value.Scope == "script"))
        {
            if (variables is null || !variables.TryGetValue(binding.Value.Binding ?? "", out var variable))
                throw new AuthoringException("PLAN_UNDECLARED_SCRIPT_BINDING", $"Argument '{binding.Key}' refers to undeclared script variable '{binding.Value.Binding}'.", action.Key, binding.Key);
            if (!string.IsNullOrWhiteSpace(binding.Value.Type) && !TypesMatch(binding.Value.Type!, variable.Type))
                throw new AuthoringException("PLAN_SCRIPT_BINDING_TYPE", $"Argument '{binding.Key}' declares type '{binding.Value.Type}', but variable '{variable.Name}' has type '{variable.Type}'.", action.Key, binding.Key);
        }
    }

    private static void ValidateLoop(WorkflowActionPlan action, Dictionary<string, ArgumentSpec> arguments,
        IReadOnlyDictionary<string, ScriptVariablePlan>? variables)
    {
        if (!action.Component.EndsWith(".ForEachLoopEntity", StringComparison.Ordinal)) return;
        if (!arguments.TryGetValue("TargetCollection", out var collection) || !arguments.TryGetValue("Current", out var current) ||
            collection.Mode != "binding" || collection.Scope != "script" || current.Mode != "binding" || current.Scope != "script")
            throw new AuthoringException("PLAN_LOOP_BINDINGS", "ForEachLoopEntity requires script bindings for TargetCollection and Current.", action.Key);
        if (variables is null || !variables.TryGetValue(collection.Binding ?? "", out var collectionVariable) ||
            !variables.TryGetValue(current.Binding ?? "", out var currentVariable))
            throw new AuthoringException("PLAN_LOOP_VARIABLES", "ForEachLoopEntity collection and current item must be declared script variables.", action.Key);
        var genericStart = collectionVariable.Type.IndexOf('<');
        if (genericStart < 0 || !collectionVariable.Type.EndsWith('>'))
            throw new AuthoringException("PLAN_LOOP_COLLECTION_TYPE", $"Loop collection '{collectionVariable.Name}' must be a generic collection type.", action.Key, "TargetCollection");
        var elementType = collectionVariable.Type[(genericStart + 1)..^1];
        if (!TypesMatch(elementType, currentVariable.Type))
            throw new AuthoringException("PLAN_LOOP_ITEM_TYPE", $"Loop item '{currentVariable.Name}' has type '{currentVariable.Type}', but collection items have type '{elementType}'.", action.Key, "Current");
        if (!string.IsNullOrWhiteSpace(collection.Type) && !TypesMatch(collection.Type!, collectionVariable.Type))
            throw new AuthoringException("PLAN_LOOP_ARGUMENT_TYPE", "TargetCollection argument type must match its declared script variable type.", action.Key, "TargetCollection");
        if (!string.IsNullOrWhiteSpace(current.Type) && !TypesMatch(current.Type!, currentVariable.Type))
            throw new AuthoringException("PLAN_LOOP_ARGUMENT_TYPE", "Current argument type must match its declared script variable type.", action.Key, "Current");
        if (!action.Slots.TryGetValue("Statements", out var statements) || statements.Count == 0)
            throw new AuthoringException("PLAN_LOOP_BODY_REQUIRED", "ForEachLoopEntity requires at least one action in its Statements slot.", action.Key, "Statements");
    }

    private static string UniqueKey(string key, HashSet<string> keys)
    {
        if (string.IsNullOrWhiteSpace(key))
            throw new AuthoringException("PLAN_STEP_KEY", "Every planned sequence and action needs a nonempty key.");
        var candidate = key;
        var suffix = 2;
        while (!keys.Add(candidate)) candidate = $"{key}-{suffix++}";
        return candidate;
    }
}
