using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Pixel.Automation.Core;
using Pixel.Automation.Core.Arguments;
using Pixel.Automation.Core.Attributes;
using System.Reflection;

namespace Pixel.Automation.Authoring;

public static class ArgumentScripts
{
    /// <summary>Retype before templating, preserving component restrictions rather than generic defaults.</summary>
    public static Argument SelectType(Argument original, PropertyInfo property, Type selected)
    {
        if (selected != original.GetArgumentType() && !original.CanChangeType)
            throw new AuthoringException("FIXED_ARGUMENT_TYPE", $"{property.Name} has fixed type {original.GetArgumentType()}.");
        var allowed = property.GetCustomAttribute<AllowedTypesAttribute>();
        if (allowed != null && !allowed.Types.Contains(selected))
            throw new AuthoringException("ARGUMENT_TYPE_NOT_ALLOWED", $"{selected} is not allowed for {property.Name}.");
        if (selected == original.GetArgumentType()) return original;
        var definition = original.GetType().GetGenericTypeDefinition();
        if (definition != typeof(InArgument<>) && definition != typeof(OutArgument<>))
            throw new AuthoringException("FIXED_ARGUMENT_TYPE", "Only input/output arguments can be retyped.");
        var result = (Argument)Activator.CreateInstance(definition.MakeGenericType(selected))!;
        result.AllowedModes = original.AllowedModes;
        result.CanChangeType = original.CanChangeType;
        result.Mode = original.Mode;
        return result;
    }

    public static string Generate(Argument argument, string body, IEnumerable<string>? imports = null)
    {
        var template = argument.GenerateInitialScript();
        var options = new CSharpParseOptions(kind: SourceCodeKind.Script);
        var root = CSharpSyntaxTree.ParseText(template, options).GetCompilationUnitRoot();
        var method = root.DescendantNodes().OfType<MethodDeclarationSyntax>().SingleOrDefault()
            ?? throw new AuthoringException("TEMPLATE_UNSUPPORTED", "Expected one method in Pixel's argument template.");
        var block = SyntaxFactory.ParseStatement("{\n" + body + "\n}") as BlockSyntax
            ?? throw new AuthoringException("INVALID_SCRIPT_BODY", "Argument templateBody must contain C# statements.");
        if (block.ContainsDiagnostics)
            throw new AuthoringException("INVALID_SCRIPT_BODY", string.Join("; ", block.GetDiagnostics()));
        root = root.ReplaceNode(method, method.WithBody(block));
        foreach (var import in imports ?? [])
        {
            var directive = SyntaxFactory.ParseCompilationUnit("using " + import + ";");
            if (directive.ContainsDiagnostics || directive.Usings.Count != 1 || directive.Members.Count != 0)
                throw new AuthoringException("INVALID_IMPORT", $"Invalid import: {import}");
            root = root.AddUsings(directive.Usings[0]);
        }
        return root.NormalizeWhitespace().ToFullString();
    }

    public static Type ReturnType(Argument argument)
    {
        var family = argument.GetType().GetGenericTypeDefinition();
        return family == typeof(InArgument<>) ? typeof(Func<>).MakeGenericType(argument.GetArgumentType())
            : family == typeof(OutArgument<>) ? typeof(Action<>).MakeGenericType(argument.GetArgumentType())
            : argument.GetArgumentType();
    }
}


