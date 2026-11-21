using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Pixel.Automation.Core.Models;
using System.Reflection;

namespace Pixel.Automation.Authoring;

/// <summary>Finds optional plugin assemblies used as script/model types, independently of actor component names.</summary>
internal static class PluginScriptDependencies
{
    private static readonly string[] SupportedPlugins = ComponentPluginLoader.SupportedPlugins.ToArray();

    public static void AddForNewProject(AutomationSpec spec, AuthoringContext context, ProjectReferences references)
    {
        var requirements = FindRequirements(SpecModelSources(spec), SpecScriptSources(spec));
        foreach (var plugin in requirements.Models)
            Add(references.EditorReferences.CodeEditorReferences, InstalledRelativePath(plugin, context.PixelHome));
        foreach (var plugin in requirements.Scripts)
        {
            var path = InstalledRelativePath(plugin, context.PixelHome);
            Add(references.EditorReferences.ScriptEditorReferences, path);
            Add(references.EditorReferences.ScriptEngineReferences, path);
        }
    }

    public static void ValidateExistingProject(AutomationSpec spec, AuthoringContext context, ProjectReferences references)
    {
        var requirements = FindRequirements(SpecModelSources(spec), SpecScriptSources(spec));
        Validate(references, context.PixelHome, requirements.Models, requirements.Scripts);
    }

    public static void ValidateNativeProject(ProjectReferences references, string pixelHome,
        IEnumerable<string> modelSources, IEnumerable<string> scriptSources)
    {
        var requirements = FindRequirements(modelSources, scriptSources);
        Validate(references, pixelHome, requirements.Models, requirements.Scripts);
    }

    private static void Validate(ProjectReferences references, string pixelHome,
        IReadOnlyCollection<string> modelDependencies, IReadOnlyCollection<string> scriptDependencies)
    {
        foreach (var plugin in modelDependencies)
        {
            var path = InstalledRelativePath(plugin, pixelHome);
            var runnerHas = ContainsInstalledPath(references.EditorReferences.CommonEditorReferences
                .Concat(references.EditorReferences.CodeEditorReferences), path, pixelHome);
            if (!runnerHas)
                throw Missing(plugin, path, "CodeEditorReferences", "compiled data model");
        }
        foreach (var plugin in scriptDependencies)
        {
            var path = InstalledRelativePath(plugin, pixelHome);
            if (!ContainsInstalledPath(references.EditorReferences.ScriptEngineReferences, path, pixelHome))
                throw Missing(plugin, path, "ScriptEngineReferences", "script");
        }
    }

    private static AuthoringException Missing(string plugin, string path, string list, string kind) => new(
        "PLUGIN_SCRIPT_DEPENDENCY_MISSING",
        $"The {kind} uses types from plugin '{plugin}', but the existing project References.ref does not register '{path}' in the Runner's {list}. Add the dependency to the selected project version's References.ref and create a fresh plan; existing project references are preserved by authoring.",
        property: "References.ref");

    private static (IReadOnlyCollection<string> Models, IReadOnlyCollection<string> Scripts) FindRequirements(
        IEnumerable<string> modelSources, IEnumerable<string> scriptSources) =>
        (Detect(modelSources), Detect(scriptSources));

    private static IReadOnlyCollection<string> Detect(IEnumerable<string> sourceTexts)
    {
        var roots = sourceTexts.Where(text => !string.IsNullOrWhiteSpace(text))
            .Select(text => CSharpSyntaxTree.ParseText(text, new CSharpParseOptions(kind: SourceCodeKind.Script)).GetRoot())
            .ToArray();
        var result = new List<string>();
        foreach (var plugin in SupportedPlugins)
        {
            Assembly typesAssembly;
            try { typesAssembly = ComponentCatalog.InstallationPluginAssembly(plugin); }
            catch (AuthoringException) { continue; }
            var pluginTypes = typesAssembly.GetExportedTypes().Where(type => type.FullName != null).ToArray();
            if (roots.Any(root => ReferencesPluginType(root, pluginTypes))) result.Add(plugin);
        }
        return result;
    }

    private static bool ReferencesPluginType(SyntaxNode root, Type[] pluginTypes)
    {
        var usingDirectives = root.DescendantNodesAndSelf().OfType<UsingDirectiveSyntax>()
            .Where(item => item.Name != null).ToArray();
        var imports = usingDirectives.Where(item => item.Alias == null)
            .Select(item => NormalizeName(item.Name!.ToString())).ToHashSet(StringComparer.Ordinal);
        var aliases = usingDirectives.Where(item => item.Alias != null)
            .ToDictionary(item => item.Alias!.Name.Identifier.ValueText,
                item => NormalizeName(item.Name!.ToString()), StringComparer.Ordinal);
        var typeNodes = root.DescendantNodesAndSelf().OfType<TypeSyntax>().ToArray();
        foreach (var type in pluginTypes)
        {
            var fullName = (type.FullName ?? "").Replace('+', '.');
            if (imports.Contains(fullName)) return true;
            var namespaceImported = imports.Contains(type.Namespace ?? "");
            var typeAliases = aliases.Where(pair => pair.Value == fullName).Select(pair => pair.Key).ToHashSet(StringComparer.Ordinal);
            var aliasesImportNamespace = aliases.Where(pair => pair.Value == type.Namespace)
                .Select(pair => pair.Key + ".").ToArray();
            if (typeNodes.Any(node =>
            {
                var text = NormalizeName(node.ToString()).TrimEnd('?');
                if (text == fullName || text.EndsWith("." + fullName, StringComparison.Ordinal)) return true;
                var names = node.DescendantNodesAndSelf().OfType<SimpleNameSyntax>().Select(name => name.Identifier.ValueText);
                if (namespaceImported && names.Contains(type.Name, StringComparer.Ordinal)) return true;
                if (typeAliases.Overlaps(names)) return true;
                return aliasesImportNamespace.Any(prefix => text.StartsWith(prefix, StringComparison.Ordinal) &&
                    text[prefix.Length..] == type.Name);
            })) return true;
        }
        return false;
    }

    private static IEnumerable<string> SpecModelSources(AutomationSpec spec) => spec.DataModels.Values;

    private static IEnumerable<string> SpecScriptSources(AutomationSpec spec)
    {
        yield return spec.Initialization;
        foreach (var source in spec.DataSources)
        {
            yield return "typeof(" + source.RowType + ");";
            yield return source.Code;
        }
        foreach (var step in spec.Setup.Concat(spec.Teardown))
            foreach (var source in StepScriptSources(step)) yield return source;
        foreach (var fixture in spec.Fixtures)
        {
            yield return fixture.Initialization;
            foreach (var step in fixture.OneTimeSetup.Concat(fixture.OneTimeTeardown).Concat(fixture.Setup).Concat(fixture.Teardown))
                foreach (var source in StepScriptSources(step)) yield return source;
            foreach (var test in fixture.Tests)
            {
                yield return test.Initialization;
                foreach (var step in test.Steps)
                    foreach (var source in StepScriptSources(step)) yield return source;
            }
        }
    }

    private static IEnumerable<string> StepScriptSources(StepSpec step)
    {
        foreach (var script in step.Scripts.Values) yield return script;
        foreach (var argument in step.Arguments.Values)
            foreach (var source in ArgumentScriptSources(argument)) yield return source;
        foreach (var control in step.ControlPath)
        foreach (var argument in control.Arguments.Values)
            foreach (var source in ArgumentScriptSources(argument)) yield return source;
        foreach (var child in step.Slots.Values.SelectMany(items => items))
            foreach (var source in StepScriptSources(child)) yield return source;
    }

    private static IEnumerable<string> ArgumentScriptSources(ArgumentSpec argument)
    {
        var imports = argument.Imports.Select(import => "using " + import + ";").ToArray();
        if (!string.IsNullOrWhiteSpace(argument.Type))
            yield return string.Join(Environment.NewLine, imports.Append("typeof(" + argument.Type + ");"));
        if (!string.IsNullOrWhiteSpace(argument.TemplateBody))
            yield return string.Join(Environment.NewLine, imports.Append(argument.TemplateBody!));
    }

    private static string NormalizeName(string name) => name.Replace("global::", "", StringComparison.Ordinal).Trim();

    private static string InstalledRelativePath(string plugin, string pixelHome)
    {
        var assembly = ComponentCatalog.InstallationPluginAssembly(plugin);
        var path = Path.GetFullPath(assembly.Location);
        var root = Path.GetFullPath(pixelHome);
        var relative = Path.GetRelativePath(root, path);
        if (Path.IsPathRooted(relative) || relative == ".." || relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal))
            throw new AuthoringException("PLUGIN_SCRIPT_DEPENDENCY_PATH", $"Plugin '{plugin}' assembly is outside selected PixelHome '{root}': '{path}'.");
        return AuthoringContext.Relative(root, path);
    }

    private static bool ContainsInstalledPath(IEnumerable<string>? paths, string expected, string pixelHome)
    {
        if (paths == null) return false;
        var expectedFull = Path.GetFullPath(Path.Combine(pixelHome, expected));
        return paths.Any(value =>
        {
            try { return string.Equals(Path.GetFullPath(Path.Combine(pixelHome, value)), expectedFull, StringComparison.OrdinalIgnoreCase); }
            catch (Exception ex) when (ex is ArgumentException or IOException or NotSupportedException) { return false; }
        });
    }

    private static void Add(ICollection<string> references, string path)
    {
        if (!references.Contains(path, StringComparer.OrdinalIgnoreCase)) references.Add(path);
    }
}
