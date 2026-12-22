namespace TurtleAIQuartetHub.Panel.Models;

/// <summary>設定画面に出す、1 スロットぶんの「どの VS Code 設定が効くか」。</summary>
public sealed record VscodeSlotSettingsRow(
    string SlotName,
    string FolderName,
    string Summary,
    string Detail,
    string? WorkspaceSettingsPath,
    bool DiffersFromStandard)
{
    public bool HasWorkspaceSettings => WorkspaceSettingsPath is not null;
}

internal sealed record VscodeSlotSettingsRequest(string SlotName, string RuntimeSlotName, string WorkspacePath);
