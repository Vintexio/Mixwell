using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Windowing;
using ModAtlas.Services;

namespace ModAtlas.UI;

/// <summary>
/// 下载目录收件箱窗口：防呆勾选多体型压缩包并自动绑定包内预览图。
/// </summary>
public sealed class InboxWindow : Window
{
    private readonly InboxWatcherService _inbox;
    private string _statusMessage = string.Empty;

    public InboxWindow(InboxWatcherService inbox)
        : base("Mixwell · 下载目录收件箱###MixwellInboxWindow")
    {
        _inbox = inbox;
        Size = new Vector2(560, 420);
        SizeCondition = ImGuiCond.FirstUseEver;
    }

    public override void Draw()
    {
        if (!string.IsNullOrEmpty(_statusMessage))
        {
            ImGui.TextColored(new Vector4(0.4f, 0.9f, 0.6f, 1f), _statusMessage);
            ImGui.Separator();
        }

        var items = _inbox.PendingItems;
        if (items.Count == 0)
        {
            ImGui.TextDisabled("收件箱当前为空。向监控的下载目录放入 .pmp / .ttmp2 / .zip / .7z / .rar 后会自动出现在这里。");
            return;
        }

        foreach (var item in items)
        {
            bool open = ImGui.BeginChild($"inbox_{item.Id}", new Vector2(-1, 150), true);
            try
            {
                if (open)
                {
                    ImGui.TextWrapped($"文件：{item.FileName}");
                    if (item.EmbeddedImageEntries.Count > 0)
                        ImGui.TextColored(new Vector4(0.4f, 0.85f, 1f, 1f), $"已发现 {item.EmbeddedImageEntries.Count} 张内置预览图（导入时自动绑定）");

                    ImGui.Separator();
                    foreach (var v in item.Variants)
                    {
                        bool sel = v.Selected;
                        if (ImGui.Checkbox($"{v.DisplayName}##v_{item.Id}_{v.EntryPath}", ref sel))
                            v.Selected = sel;
                    }

                    ImGui.Spacing();
                    if (ImGui.Button($"导入选中项##imp_{item.Id}"))
                        _statusMessage = _inbox.ImportSelected(item);

                    ImGui.SameLine();
                    if (ImGui.Button($"忽略##ign_{item.Id}"))
                        _inbox.IgnoreItem(item.Id);
                }
            }
            finally
            {
                ImGui.EndChild();
            }
        }
    }
}
