using System;
using System.Linq;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using ModAtlas.Core.Interfaces;
using ModAtlas.UI;

namespace ModAtlas.Modules.DynamicPriority;

/// <summary>
/// 原 PenumbraDynamicPriority 的完整设置面板：在 ModAtlas 主窗口内作为一个工作模式呈现，
/// 状态、按钮与列表沿用 ModAtlas 的暗色圆角主题。
/// </summary>
public sealed class DynamicPriorityModule : IFeatureModule
{
    private readonly DynamicPriorityConfig _config;
    private readonly DynamicPriorityService _service;

    private string _newKeyword = string.Empty;
    private string _newExcludedMod = string.Empty;
    private string _compactFeedback = string.Empty;

    public DynamicPriorityModule(DynamicPriorityConfig config, DynamicPriorityService service)
    {
        _config = config;
        _service = service;
    }

    public string Id => "dynamic-priority";
    public string DisplayName => "自动提权";
    public int Order => 30;

    /// <summary>主窗口模式栏的小绿点状态：自动提权总开关是否开启。</summary>
    public bool IsEnabled => _config.Enabled;

    private void Save() => _service.SaveConfig();

    public void DrawTab()
    {
        using var theme = UiTheme.Push();
        DrawHeader();
        ImGui.Separator();

        if (ImGui.BeginTabBar("DynamicPriorityTabs"))
        {
            if (ImGui.BeginTabItem("基础设置##DynamicPriorityGeneral"))
            {
                DrawGeneralTab();
                ImGui.EndTabItem();
            }

            if (ImGui.BeginTabItem("体型/基础层排除##DynamicPriorityExclusion"))
            {
                DrawExclusionTab();
                ImGui.EndTabItem();
            }

            if (ImGui.BeginTabItem("调整日志##DynamicPriorityHistory"))
            {
                DrawHistoryTab();
                ImGui.EndTabItem();
            }

            ImGui.EndTabBar();
        }
    }

    private void DrawHeader()
    {
        var statusColor = _service.IsPenumbraAvailable ? UiTheme.Emerald : UiTheme.Coral;
        ImGui.TextColored(statusColor, $"● {_service.LastStatusMessage}");
        ImGui.SameLine();
        using (UiTheme.PushButton(ButtonKind.Secondary))
        {
            if (ImGui.SmallButton("刷新连接##DynamicPriorityRefresh"))
                _service.RefreshPenumbraStatus();
        }

        var enabled = _config.Enabled;
        if (ImGui.Checkbox("启用自动动态优先级排序##DynamicPriorityEnabled", ref enabled))
        {
            _config.Enabled = enabled;
            Save();
        }

        if (_service.IsSuppressed)
        {
            ImGui.TextColored(UiTheme.Amber, "● Mixwell 正在试穿 / 拍图 / 换整套，自动提权暂时让路；结束后自动恢复。");
        }
    }

    private void DrawGeneralTab()
    {
        ImGui.Spacing();
        ImGui.TextColored(UiTheme.Text, "动态提权模式：");
        ImGui.Indent();

        var isConflict = _config.Mode == DynamicPriorityMode.ConflictAware;
        if (ImGui.RadioButton("精准冲突模式（推荐）##DynamicPriorityModeConflict", isConflict))
        {
            _config.Mode = DynamicPriorityMode.ConflictAware;
            Save();
        }
        ImGui.SameLine();
        ImGui.TextDisabled("仅当新启用的服装与其他已启用 Mod 修改了同一物品时才提权");

        var isMru = _config.Mode == DynamicPriorityMode.AlwaysTopMru;
        if (ImGui.RadioButton("全局最近使用置顶 (MRU)##DynamicPriorityModeMru", isMru))
        {
            _config.Mode = DynamicPriorityMode.AlwaysTopMru;
            Save();
        }
        ImGui.SameLine();
        ImGui.TextDisabled("只要启用非排除 Mod，就直接提到动态区间最顶部");
        ImGui.Unindent();

        ImGui.Spacing();
        ImGui.Separator();
        ImGui.Spacing();

        ImGui.TextColored(UiTheme.Text, "触发条件：");
        ImGui.Indent();
        var onEnable = _config.TriggerOnEnable;
        if (ImGui.Checkbox("启用 Mod 时自动提权##DynamicPriorityOnEnable", ref onEnable))
        {
            _config.TriggerOnEnable = onEnable;
            Save();
        }

        var onOpt = _config.TriggerOnOptionChange;
        if (ImGui.Checkbox("修改已启用 Mod 的子选项/变体时自动提权##DynamicPriorityOnOption", ref onOpt))
        {
            _config.TriggerOnOptionChange = onOpt;
            Save();
        }

        if (_config.Mode == DynamicPriorityMode.ConflictAware)
        {
            var autoDisable = _config.AutoDisableConflictingMods;
            if (ImGui.Checkbox("自动关闭与当前服装冲突的旧 Mod（慎用：多部位套装也会被关）##DynamicPriorityAutoDisable", ref autoDisable))
            {
                _config.AutoDisableConflictingMods = autoDisable;
                Save();
            }
        }

        var chatNotice = _config.PrintChatNotice;
        if (ImGui.Checkbox("在聊天栏提示每次动态提权##DynamicPriorityChatNotice", ref chatNotice))
        {
            _config.PrintChatNotice = chatNotice;
            Save();
        }
        ImGui.Unindent();

        ImGui.Spacing();
        ImGui.Separator();
        ImGui.Spacing();

        ImGui.TextColored(UiTheme.Text, "优先级区间设置（兼容 Glamourer 关联 Mod）：");
        ImGui.Indent();
        ImGui.SetNextItemWidth(120);
        var minP = _config.MinDynamicPriority;
        if (ImGui.InputInt("动态区间起始优先级##DynamicPriorityMin", ref minP))
        {
            _config.MinDynamicPriority = Math.Clamp(minP, 1, 5000);
            Save();
        }

        ImGui.SetNextItemWidth(120);
        var maxP = _config.MaxDynamicPriorityBeforeCompact;
        if (ImGui.InputInt("超过此值自动压缩重排##DynamicPriorityMax", ref maxP))
        {
            _config.MaxDynamicPriorityBeforeCompact = Math.Clamp(maxP, _config.MinDynamicPriority + 20, 9000);
            Save();
        }

        ImGui.PushTextWrapPos(0f);
        ImGui.TextWrapped("提示：Glamourer 的临时关联 Mod (TemporarySetting) 不会被本插件修改；建议将 Glamourer 关联 Mod 优先级设为 500+，本插件默认只在 10~490 区间内动态排衣服。");
        ImGui.PopTextWrapPos();

        ImGui.Spacing();
        using (UiTheme.PushButton(ButtonKind.Primary))
        {
            if (ImGui.Button("立即压缩重排当前集合的动态优先级##DynamicPriorityCompact"))
            {
                var count = _service.CompactCurrentCollectionPriorities();
                _compactFeedback = $"已完成压缩重排，共调整 {count} 个 Mod。";
            }
        }
        if (!string.IsNullOrEmpty(_compactFeedback))
        {
            ImGui.SameLine();
            ImGui.TextColored(UiTheme.Cyan, _compactFeedback);
        }
        ImGui.Unindent();
    }

    private void DrawExclusionTab()
    {
        ImGui.Spacing();
        var skipLow = _config.SkipLowPriorityBaseLayer;
        if (ImGui.Checkbox("跳过低优先级基础层 Mod##DynamicPrioritySkipLow", ref skipLow))
        {
            _config.SkipLowPriorityBaseLayer = skipLow;
            Save();
        }

        if (_config.SkipLowPriorityBaseLayer)
        {
            ImGui.SameLine();
            ImGui.SetNextItemWidth(100);
            var threshold = _config.BaseLayerMaxPriority;
            if (ImGui.InputInt("<= 此值跳过##DynamicPriorityBaseThreshold", ref threshold))
            {
                _config.BaseLayerMaxPriority = threshold;
                Save();
            }
            ImGui.PushTextWrapPos(0f);
            ImGui.TextDisabled("默认 <= -1（负数优先级锁定为体型/基础层；新装服装默认优先级 0 会正常参与动态提权）");
            ImGui.PopTextWrapPos();
        }

        ImGui.Spacing();
        ImGui.Separator();
        ImGui.Spacing();

        ImGui.TextColored(UiTheme.Text, "路径 / 名称关键词排除（命中任意关键词自动跳过，不区分大小写）：");
        ImGui.SetNextItemWidth(220);
        ImGui.InputText("##DynamicPriorityNewKw", ref _newKeyword, 64);
        ImGui.SameLine();
        using (UiTheme.PushButton(ButtonKind.Primary))
        {
            if (ImGui.Button("添加关键词##DynamicPriorityAddKeyword") && !string.IsNullOrWhiteSpace(_newKeyword))
            {
                var kw = _newKeyword.Trim();
                if (!_config.IgnoreKeywords.Any(x => string.Equals(x, kw, StringComparison.OrdinalIgnoreCase)))
                {
                    _config.IgnoreKeywords.Add(kw);
                    Save();
                }
                _newKeyword = string.Empty;
            }
        }

        if (ImGui.BeginChild("DynamicPriorityKeywordList", new Vector2(0, 120), true))
        {
            string? toRemove = null;
            for (var i = 0; i < _config.IgnoreKeywords.Count; i++)
            {
                var kw = _config.IgnoreKeywords[i];
                ImGui.PushID(i);
                using (UiTheme.PushButton(ButtonKind.Secondary))
                {
                    if (ImGui.SmallButton($"× {kw}##DynamicPriorityRemoveKeyword"))
                        toRemove = kw;
                }
                ImGui.PopID();

                if ((i + 1) % 6 != 0 && i + 1 < _config.IgnoreKeywords.Count)
                    ImGui.SameLine();
            }

            if (toRemove != null)
            {
                _config.IgnoreKeywords.Remove(toRemove);
                Save();
            }
        }
        ImGui.EndChild();

        ImGui.Spacing();
        ImGui.TextColored(UiTheme.Text, "手动排除的 Mod 目录（也可在「调整日志」中一键排除）：");
        ImGui.SetNextItemWidth(260);
        ImGui.InputText("##DynamicPriorityNewExcl", ref _newExcludedMod, 128);
        ImGui.SameLine();
        using (UiTheme.PushButton(ButtonKind.Primary))
        {
            if (ImGui.Button("添加排除##DynamicPriorityAddExcluded") && !string.IsNullOrWhiteSpace(_newExcludedMod))
            {
                _config.ExcludedModDirs.Add(_newExcludedMod.Trim());
                Save();
                _newExcludedMod = string.Empty;
            }
        }

        if (ImGui.BeginChild("DynamicPriorityExcludedList", new Vector2(0, 110), true))
        {
            string? toRemove = null;
            foreach (var dir in _config.ExcludedModDirs.OrderBy(x => x))
            {
                using (UiTheme.PushButton(ButtonKind.Secondary))
                {
                    if (ImGui.SmallButton($"移除##DynamicPriorityRemoveExcluded_{dir}"))
                        toRemove = dir;
                }
                ImGui.SameLine();
                ImGui.TextUnformatted(dir);
            }

            if (toRemove != null)
            {
                _config.ExcludedModDirs.Remove(toRemove);
                Save();
            }
        }
        ImGui.EndChild();
    }

    private void DrawHistoryTab()
    {
        using (UiTheme.PushButton(ButtonKind.Danger))
        {
            if (ImGui.Button("清空日志##DynamicPriorityClearHistory"))
                _service.ClearHistory();
        }
        ImGui.SameLine();
        ImGui.TextDisabled("如果某个体型/基础 Mod 被误调，点右侧「排除并还原」即可永久跳过。");

        var history = _service.GetHistorySnapshot();
        if (history.Count == 0)
        {
            ImGui.Spacing();
            ImGui.TextDisabled("暂无动态调序记录。去 Penumbra 里勾选一件有冲突的衣服试试吧！");
            return;
        }

        var tableSize = new Vector2(0f, MathF.Max(180f, ImGui.GetContentRegionAvail().Y));
        if (ImGui.BeginTable("DynamicPriorityHistoryTable", 5,
                ImGuiTableFlags.Borders | ImGuiTableFlags.RowBg | ImGuiTableFlags.ScrollY | ImGuiTableFlags.Resizable,
                tableSize))
        {
            ImGui.TableSetupColumn("时间", ImGuiTableColumnFlags.WidthFixed, 68);
            ImGui.TableSetupColumn("Mod 名称", ImGuiTableColumnFlags.WidthStretch);
            ImGui.TableSetupColumn("优先级变化", ImGuiTableColumnFlags.WidthFixed, 85);
            ImGui.TableSetupColumn("原因", ImGuiTableColumnFlags.WidthStretch);
            ImGui.TableSetupColumn("操作", ImGuiTableColumnFlags.WidthFixed, 92);
            ImGui.TableHeadersRow();

            for (var i = 0; i < history.Count; i++)
            {
                var rec = history[i];
                ImGui.TableNextRow();
                ImGui.PushID(i);

                ImGui.TableSetColumnIndex(0);
                ImGui.TextUnformatted(rec.Timestamp.ToString("HH:mm:ss"));

                ImGui.TableSetColumnIndex(1);
                ImGui.TextUnformatted(rec.ModDisplayName);
                if (ImGui.IsItemHovered())
                    ImGui.SetTooltip($"目录: {rec.ModDirectory}\n路径: {rec.ModPath}\n集合: {rec.CollectionName}");

                ImGui.TableSetColumnIndex(2);
                ImGui.TextUnformatted($"{rec.OldPriority} → {rec.NewPriority}");

                ImGui.TableSetColumnIndex(3);
                ImGui.TextUnformatted(rec.Reason);
                if (rec.ConflictingModNames.Count > 0 && ImGui.IsItemHovered())
                    ImGui.SetTooltip("冲突项:\n- " + string.Join("\n- ", rec.ConflictingModNames));

                ImGui.TableSetColumnIndex(4);
                var alreadyExcluded = _config.ExcludedModDirs.Contains(rec.ModDirectory);
                if (alreadyExcluded)
                {
                    ImGui.TextDisabled("已排除");
                }
                else
                {
                    using (UiTheme.PushButton(ButtonKind.Secondary))
                    {
                        if (ImGui.SmallButton("排除并还原##DynamicPriorityExcludeAndRestore"))
                        {
                            _config.ExcludedModDirs.Add(rec.ModDirectory);
                            Save();
                            _service.RestorePriority(rec.CollectionId, rec.ModDirectory, rec.OldPriority);
                        }
                    }
                }

                ImGui.PopID();
            }

            ImGui.EndTable();
        }
    }

    public void Dispose()
    {
        _compactFeedback = string.Empty;
    }
}
