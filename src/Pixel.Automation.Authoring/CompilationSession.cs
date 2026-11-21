using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Scripting;
using Microsoft.CodeAnalysis.Scripting;
using Pixel.Automation.Core.TestData;
using System.Reflection;
using System.Runtime.Loader;

namespace Pixel.Automation.Authoring;

/// <summary>Compiles but never executes generated model/script code.</summary>
public sealed class CompilationSession : IDisposable
{
    private readonly string directory = Path.Combine(Path.GetTempPath(), "pixel-authoring-" + Guid.NewGuid().ToString("N"));
    private readonly AssemblyLoadContext loadContext = new("PixelAuthoringModels-" + Guid.NewGuid(), isCollectible: true);
    private readonly List<MetadataReference> references;
    private readonly ResolveEventHandler assemblyResolver;
    private static long assemblyIteration = DateTime.UtcNow.Ticks;
    public Assembly ModelAssembly { get; }
    public ScriptOptions Options { get; }

    public CompilationSession(AutomationSpec spec)
    {
        Directory.CreateDirectory(directory);
        loadContext.Resolving += (_, requested) => ComponentCatalog.Assemblies.FirstOrDefault(assembly =>
            string.Equals(assembly.GetName().Name, requested.Name, StringComparison.OrdinalIgnoreCase));
        var paths = ((string?)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES"))!.Split(Path.PathSeparator)
            .Where(p => Path.GetDirectoryName(p) == Path.GetDirectoryName(typeof(object).Assembly.Location))
            .Concat(ComponentCatalog.Assemblies.Select(a => a.Location))
            .Append(typeof(EmptyModel).Assembly.Location).Distinct(StringComparer.OrdinalIgnoreCase);
        references = paths.Select(p => MetadataReference.CreateFromFile(p)).Cast<MetadataReference>().ToList();
        var trees = spec.DataModels.Select(p => CSharpSyntaxTree.ParseText(p.Value, path: p.Key)).ToArray();
        var compilation = CSharpCompilation.Create(spec.Namespace + "_" + Interlocked.Increment(ref assemblyIteration),
            trees, references, new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        var path = Path.Combine(directory, compilation.AssemblyName + ".dll");
        using (var stream = File.Create(path))
        {
            var result = compilation.Emit(stream);
            if (!result.Success)
            {
                var errors = result.Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error);
                throw new AuthoringException("MODEL_COMPILATION", string.Join(Environment.NewLine, errors));
            }
        }
        ModelAssembly = loadContext.LoadFromAssemblyPath(path);
        assemblyResolver = (_, args) => new AssemblyName(args.Name).Name == ModelAssembly.GetName().Name ? ModelAssembly : null;
        AppDomain.CurrentDomain.AssemblyResolve += assemblyResolver;
        references.Add(MetadataReference.CreateFromFile(path));
        Options = ScriptOptions.Default.WithReferences(references)
            .WithMetadataResolver(ScriptMetadataResolver.Default.WithBaseDirectory(directory)
                .WithSearchPaths(ComponentCatalog.Assemblies.Select(a => Path.GetDirectoryName(a.Location)!).Append(directory)))
            .WithImports("System", "System.Collections.Generic", "System.Linq", "System.Text.RegularExpressions",
                "System.Threading.Tasks", "Microsoft.Playwright", spec.Namespace);
    }

    public Type ResolveType(string name)
    {
        var aliases = new Dictionary<string, Type> { ["string"] = typeof(string), ["bool"] = typeof(bool),
            ["int"] = typeof(int), ["double"] = typeof(double), ["float"] = typeof(float),
            ["object"] = typeof(object), ["long"] = typeof(long), ["decimal"] = typeof(decimal) };
        if (aliases.TryGetValue(name, out var alias)) return alias;
        if (name.EndsWith("[]")) return ResolveType(name[..^2]).MakeArrayType();
        var bracket = name.IndexOf('<');
        if (bracket > 0 && name.EndsWith('>'))
        {
            var args = SplitTypes(name[(bracket + 1)..^1]).Select(ResolveType).ToArray();
            return ResolveType(name[..bracket] + "`" + args.Length).MakeGenericType(args);
        }
        var types = ComponentCatalog.Assemblies.Append(ModelAssembly)
            .Concat(new[] { typeof(string).Assembly, typeof(System.Text.RegularExpressions.Regex).Assembly })
            .Distinct().SelectMany(a => a.GetExportedTypes())
            .Where(t => t.FullName == name || t.Name == name).Distinct().ToArray();
        return types.Length == 1 ? types[0] : throw new AuthoringException("UNKNOWN_TYPE",
            $"Type '{name}' is unavailable or ambiguous; use its qualified name.");
    }

    private static IEnumerable<string> SplitTypes(string text)
    {
        var depth = 0; var start = 0;
        for (var i = 0; i < text.Length; i++)
        {
            if (text[i] == '<') depth++;
            if (text[i] == '>') depth--;
            if (text[i] == ',' && depth == 0) { yield return text[start..i].Trim(); start = i + 1; }
        }
        yield return text[start..].Trim();
    }

    public Script<object> Start(Type globals, string initialization) =>
        Check(CSharpScript.Create(initialization, Options, globalsType: globals));

    public Script<object> Continue(Script previous, string code) => Check(previous.ContinueWith(code, Options));

    public void CheckReturn(Script previous, string code, Type result)
    {
        var syntax = CSharpSyntaxTree.ParseText(code, new CSharpParseOptions(kind: SourceCodeKind.Script)).GetCompilationUnitRoot();
        if (syntax.Members.LastOrDefault() is not Microsoft.CodeAnalysis.CSharp.Syntax.GlobalStatementSyntax
            { Statement: Microsoft.CodeAnalysis.CSharp.Syntax.ReturnStatementSyntax { Expression: not null } })
            throw new AuthoringException("SCRIPT_RESULT_REQUIRED", "A typed script must end with an explicit return expression.");
        var method = typeof(CompilationSession).GetMethod(nameof(CheckTyped), BindingFlags.Instance | BindingFlags.NonPublic)!;
        try { method.MakeGenericMethod(result).Invoke(this, [previous, code]); }
        catch (TargetInvocationException ex) when (ex.InnerException != null) { throw ex.InnerException; }
    }

    private void CheckTyped<T>(Script previous, string code) => Check(previous.ContinueWith<T>(code, Options));

    private static Script<T> Check<T>(Script<T> script)
    {
        using var image = new MemoryStream();
        var errors = script.GetCompilation().Emit(image).Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error).ToArray();
        if (errors.Length > 0)
            throw new AuthoringException("SCRIPT_COMPILATION", string.Join(Environment.NewLine, errors.Select(e => e.ToString())));
        return script;
    }


    public void ValidateBinding(Script previous, Type argumentType, bool output, string path, string scope)
    {
        var rootName = path.Split('.')[0];
        var scriptVariables = new HashSet<string>(StringComparer.Ordinal);
        for (Script? submission = previous; submission != null; submission = submission.Previous)
            foreach (var field in submission.GetCompilation().ScriptClass!.GetMembers().OfType<IFieldSymbol>())
                if (!field.IsImplicitlyDeclared) scriptVariables.Add(field.Name);
        var isVariable = scriptVariables.Contains(rootName);
        var isProperty = previous.GlobalsType?.GetProperty(rootName) != null;
        if (isVariable && isProperty)
            throw new AuthoringException("BINDING_SHADOWED", $"'{rootName}' exists in both script and model scope. Rename the variable to avoid Pixel's script-first binding.");
        if (scope == "script" && !isVariable || scope == "model" && !isProperty)
            throw new AuthoringException("BINDING_SCOPE", $"'{rootName}' is not available in the declared {scope} scope.");
        if (scope is not ("auto" or "script" or "model"))
            throw new AuthoringException("BINDING_SCOPE", "Scope must be auto, script, or model.");
        var expression = string.Join(".", path.Split('.').Select(part => "@" + part));
        var probe = Continue(previous, $"var __pixelBindingProbe = {expression};");
        var compilation = probe.GetCompilation();
        var tree = compilation.SyntaxTrees.Last();
        var variable = tree.GetRoot().DescendantNodes()
            .OfType<Microsoft.CodeAnalysis.CSharp.Syntax.VariableDeclaratorSyntax>()
            .Single(v => v.Identifier.ValueText == "__pixelBindingProbe");
        var symbol = compilation.GetSemanticModel(tree).GetTypeInfo(variable.Initializer!.Value).Type!;
        var bindingType = ResolveType(symbol.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat).Replace("global::", ""));
        if (!(output ? bindingType.IsAssignableFrom(argumentType) : argumentType.IsAssignableFrom(bindingType)))
            throw new AuthoringException("BINDING_TYPE", $"Pixel cannot bind {bindingType} to {argumentType} in this direction; use a scripted conversion.");
        var currentType = previous.GlobalsType;
        var parts = path.Split('.');
        // Native data binding walks public properties, never fields or indexers on nested objects.
        if (isVariable)
        {
            var rootProbe = Continue(previous, $"var __pixelRootProbe = @{rootName};");
            var rootCompilation = rootProbe.GetCompilation();
            var rootTree = rootCompilation.SyntaxTrees.Last();
            var rootVariable = rootTree.GetRoot().DescendantNodes()
                .OfType<Microsoft.CodeAnalysis.CSharp.Syntax.VariableDeclaratorSyntax>().Single(v => v.Identifier.ValueText == "__pixelRootProbe");
            currentType = ResolveType(rootCompilation.GetSemanticModel(rootTree).GetTypeInfo(rootVariable.Initializer!.Value).Type!
                .ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat).Replace("global::", ""));
        }
        for (int i = isVariable ? 1 : 0; i < parts.Length; i++)
        {
            var property = currentType?.GetProperty(parts[i], BindingFlags.Public | BindingFlags.Instance)
                ?? throw new AuthoringException("BINDING_PROPERTY", $"'{parts[i]}' is not a public instance property.");
            if (property.GetIndexParameters().Length != 0 || property.GetMethod == null)
                throw new AuthoringException("BINDING_PROPERTY", "Binding requires a readable non-indexed property.");
            if (output && i == parts.Length - 1 && property.SetMethod?.IsPublic != true)
                throw new AuthoringException("BINDING_READONLY", "Output binding requires a public setter.");
            if (output && i < parts.Length - 1 && property.PropertyType.IsValueType)
                throw new AuthoringException("BINDING_VALUE_TYPE", "Nested output binding through a value type would update a boxed copy; use a script.");
            currentType = property.PropertyType;
        }
        if (output)
        {
            // Assignability is checked above; probe writability without relying on namespace imports.
            var typeName = symbol.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
            Continue(previous, $"{expression} = default({typeName});");
        }
    }

    public void Dispose()
    {
        AppDomain.CurrentDomain.AssemblyResolve -= assemblyResolver;
        loadContext.Unload();
        // Only this session's generated scratch directory is removed; no project paths are accepted.
        try { Directory.Delete(directory, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }
}







