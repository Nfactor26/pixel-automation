using Pixel.Automation.Editor.Core.Interfaces;

namespace Pixel.Automation.Designer.ViewModels.Mcp;

/// <summary>Provides exact project-version editor sessions without changing the active tab.</summary>
public interface IAutomationProjectSessionLookup
{
    IAutomationEditor Find(string projectId, Version version);
}

/// <summary>Registers the shell's live collection of automation editor sessions.</summary>
public interface IAutomationProjectSessionRegistration
{
    void Attach(Func<IEnumerable<IAutomationEditor>> editorAccessor);
}

public sealed class DesignerAutomationProjectSessionRegistry : IAutomationProjectSessionLookup, IAutomationProjectSessionRegistration
{
    private Func<IEnumerable<IAutomationEditor>> editors = () => Enumerable.Empty<IAutomationEditor>();

    public void Attach(Func<IEnumerable<IAutomationEditor>> editorAccessor)
    {
        this.editors = editorAccessor ?? throw new ArgumentNullException(nameof(editorAccessor));
    }

    public IAutomationEditor Find(string projectId, Version version) => this.editors()
        .FirstOrDefault(editor => string.Equals(editor.CurrentProject?.ProjectId, projectId, StringComparison.Ordinal) &&
            editor.CurrentVersion?.Version.Equals(version) == true);
}
