#nullable enable
using Microsoft.Extensions.Logging;
using ModelContextProtocol.Protocol;
using Newtonsoft.Json.Linq;
using Pixel.Automation.AppExplorer.ViewModels.Application;
using Pixel.Automation.AppExplorer.ViewModels.Repository;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Pixel.Automation.Designer.ViewModels.Mcp;

/// <summary>Runs MCP operations with consistent JSON results, errors and logging.</summary>
public sealed class McpToolRunner
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
    private readonly ILogger<McpToolRunner> logger;

    public McpToolRunner(ILogger<McpToolRunner> logger)
    {
        this.logger = logger;
    }

    /// <summary>Executes a tool operation and maps expected failures to client-readable errors.</summary>
    public CallToolResult Run<T>(string toolName, string? targetId, Func<T> action)
    {
        try
        {
            return SuccessResult(action());
        }
        catch (Exception exception)
        {
            return HandleFailure(toolName, targetId, exception);
        }
    }

    /// <summary>Executes an asynchronous MCP operation and maps expected failures consistently.</summary>
    public async Task<CallToolResult> RunAsync<T>(string toolName, string? targetId, Func<Task<T>> action)
    {
        try
        {
            return SuccessResult(await action().ConfigureAwait(false));
        }
        catch (Exception exception)
        {
            return HandleFailure(toolName, targetId, exception);
        }
    }

    private CallToolResult HandleFailure(string toolName, string? targetId, Exception exception)
    {
        if (exception is McpToolException toolException)
            return ErrorResult(toolException.Error);
        if (exception is RepositoryQueryException queryException)
            return ErrorResult(new ToolErrorResult(queryException.Code.ToString(), queryException.Message, queryException.TargetId));
        if (exception is ApplicationCreationException creationException)
        {
            if (creationException.InnerException != null)
                logger.LogError(creationException.InnerException,
                    "Application creation failed for target {TargetId} with code {ErrorCode}.",
                    creationException.TargetId, creationException.Code);
            return ErrorResult(new ToolErrorResult(creationException.Code, creationException.Message, creationException.TargetId));
        }
        if (exception is ApplicationSchemaException schemaException)
        {
            logger.LogError(schemaException, "Schema generation failed in MCP tool {ToolName} for target {TargetId}.", toolName, targetId);
            return ErrorResult(new ToolErrorResult("SchemaGenerationFailed", schemaException.Message, targetId));
        }

        logger.LogError(exception, "Unexpected failure in MCP tool {ToolName} for target {TargetId}.", toolName, targetId);
        return ErrorResult(new ToolErrorResult("InternalError", "An unexpected error occurred while reading Designer data.", targetId));
    }

    private static CallToolResult SuccessResult<T>(T value) => new()
    {
        Content = new ContentBlock[]
        {
            new TextContentBlock { Text = JsonSerializer.Serialize(value, JsonOptions) }
        },
        StructuredContent = JsonSerializer.SerializeToElement(value, JsonOptions),
        IsError = false
    };

    private static CallToolResult ErrorResult(ToolErrorResult error) => new()
    {
        Content = new ContentBlock[]
        {
            new TextContentBlock { Text = JsonSerializer.Serialize(error, JsonOptions) }
        },
        IsError = true
    };

    /// <summary>Creates a validation failure that a tool can raise before calling a repository operation.</summary>
    public static McpToolException CreateToolError(string code, string message, string? targetId) =>
        new(new ToolErrorResult(code, message, targetId));

    /// <summary>Converts Newtonsoft JSON into the SDK's JSON representation without exposing JToken internals.</summary>
    public static JsonElement ToJsonElement(JToken token) =>
        JsonSerializer.Deserialize<JsonElement>(token.ToString(Newtonsoft.Json.Formatting.None));

    /// <summary>Serializes a result with the shared camel-case property convention.</summary>
    public static JsonElement ToJsonElement(object? value) => value == null
        ? JsonSerializer.SerializeToElement<object?>(null, JsonOptions)
        : JsonSerializer.SerializeToElement(value, JsonOptions);

}

public sealed record ToolErrorResult(
    [property: JsonPropertyName("code")] string Code,
    [property: JsonPropertyName("message")] string Message,
    [property: JsonPropertyName("targetId")] string? TargetId);

public sealed record PageResult<T>(
    [property: JsonPropertyName("items")] IReadOnlyList<T> Items,
    [property: JsonPropertyName("page")] int Page,
    [property: JsonPropertyName("pageSize")] int PageSize,
    [property: JsonPropertyName("totalCount")] int TotalCount,
    [property: JsonPropertyName("hasMore")] bool HasMore);

public sealed class McpToolException(ToolErrorResult error) : Exception(error.Message)
{
    public ToolErrorResult Error { get; } = error;
}
