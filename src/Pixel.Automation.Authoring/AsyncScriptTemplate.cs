using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using System.Text;
using System.Text.RegularExpressions;

namespace Pixel.Automation.Authoring;

/// <summary>Builds the complete async script delegate around model-authored C# statements.</summary>
public static class AsyncScriptTemplate
{
    public static string Create(string body)
    {
        if (string.IsNullOrWhiteSpace(body))
            throw new AuthoringException("ASYNC_SCRIPT_BODY", "An async script body must contain C# statements.", property: "scriptBody");

        var parsed = CSharpSyntaxTree.ParseText(body,
            new CSharpParseOptions(kind: Microsoft.CodeAnalysis.SourceCodeKind.Script)).GetCompilationUnitRoot();
        var authoredDelegate = parsed.DescendantNodes().OfType<MethodDeclarationSyntax>()
            .FirstOrDefault(method => method.Identifier.ValueText == "ExecuteAsync");
        var hasWebBinding = false;
        if (authoredDelegate is not null)
        {
            if (!authoredDelegate.Modifiers.Any(modifier => modifier.IsKind(SyntaxKind.AsyncKeyword)) ||
                authoredDelegate.Body is null || !authoredDelegate.ReturnType.ToString().EndsWith("Task", StringComparison.Ordinal))
                throw new AuthoringException("ASYNC_SCRIPT_TEMPLATE", "The authored ExecuteAsync method must be async and return Task.", property: "scriptBody");
            body = string.Join(Environment.NewLine, authoredDelegate.Body.Statements.Select(statement => statement.ToFullString().Trim()));
            hasWebBinding = authoredDelegate.Body.DescendantNodes().Any(node =>
                node is SingleVariableDesignationSyntax designation && designation.Identifier.ValueText == "web" ||
                node is VariableDeclaratorSyntax variable && variable.Identifier.ValueText == "web");
        }
        else if (Regex.IsMatch(body, @"\bExecuteAsync\s*\(", RegexOptions.CultureInvariant))
        {
            throw new AuthoringException("ASYNC_SCRIPT_TEMPLATE", "Could not extract the ExecuteAsync method body from the supplied async script.", property: "scriptBody");
        }
        else if (Regex.IsMatch(body, @"(?m)^\s*#r\b", RegexOptions.CultureInvariant))
            throw new AuthoringException("ASYNC_SCRIPT_REFERENCE_DIRECTIVE", "Do not add #r directives; use project script references.", property: "scriptBody");

        var indentedBody = new StringBuilder();
        using var reader = new StringReader(body.Trim('\r', '\n'));
        while (reader.ReadLine() is { } line)
            indentedBody.Append("    ").AppendLine(line);

        var guard = hasWebBinding ? "" :
            "    if (application is not WebApplication web) throw new InvalidOperationException(\"Expected a Playwright WebApplication.\");" + Environment.NewLine;
        return "using System;" + Environment.NewLine +
               "using System.Threading.Tasks;" + Environment.NewLine +
               "using Pixel.Automation.Core.Interfaces;" + Environment.NewLine +
               "using Pixel.Automation.Web.Playwright.Components;" + Environment.NewLine +
               "using Microsoft.Playwright;" + Environment.NewLine + Environment.NewLine +
               "async Task ExecuteAsync(IApplication application, IComponent current)" + Environment.NewLine +
               "{" + Environment.NewLine +
               guard +
               indentedBody +
               "}" + Environment.NewLine +
               "return ((Func<IApplication, IComponent, Task>)ExecuteAsync);";
    }
}
