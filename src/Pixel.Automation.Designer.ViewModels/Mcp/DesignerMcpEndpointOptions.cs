#nullable enable

namespace Pixel.Automation.Designer.ViewModels.Mcp;

/// <summary>Designer-specific settings for the optional MCP listener.</summary>
public sealed record DesignerMcpEndpointOptions(bool Enabled, int Port, string? BearerToken)
{
    public const int DefaultPort = 8765;
    public const string BearerTokenEnvironmentVariable = "PIXEL_DESIGNER_MCP_BEARER_TOKEN";
}
