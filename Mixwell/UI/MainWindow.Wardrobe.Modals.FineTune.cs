using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Textures.TextureWraps;
using ModAtlas.Core.Models;
using ModAtlas.Services;

namespace ModAtlas.UI;

public sealed partial class MainWindow
{
    // ===================== 🎨 精调（4-Tab 浮窗） =====================
    private static readonly (EquipSlot Slot, string Label)[] FineTuneDyeSlots =
    {
        (EquipSlot.Head, "头"), (EquipSlot.Body, "衣"), (EquipSlot.Hands, "手"), (EquipSlot.Legs, "腿"), (EquipSlot.Feet, "脚"),
        (EquipSlot.MainHand, "主手"), (EquipSlot.OffHand, "副手"), (EquipSlot.Ears, "耳"), (EquipSlot.Neck, "颈"), (EquipSlot.Wrists, "腕"),
        (EquipSlot.RFinger, "右戒"), (EquipSlot.LFinger, "左戒"),
    };

    private static readonly (EquipSlot Slot, string Label)[] FineTuneHideSlots =
    {
        (EquipSlot.Head, "头"), (EquipSlot.Body, "衣"), (EquipSlot.Hands, "手"), (EquipSlot.Legs, "腿"), (EquipSlot.Feet, "脚"),
        (EquipSlot.Ears, "耳"), (EquipSlot.Neck, "颈"), (EquipSlot.Wrists, "腕"), (EquipSlot.RFinger, "右戒"), (EquipSlot.LFinger, "左戒"),
    };

    private static string FineTuneSlotLabel(EquipSlot slot)
    {
        foreach (var def in FineTuneDyeSlots) if (def.Slot == slot) return def.Label;
        return slot.ToString();
    }

    private static string FineTuneSlotFullLabel(EquipSlot slot) => slot switch
    {
        EquipSlot.MainHand => "主手",
        EquipSlot.OffHand => "副手",
        EquipSlot.Head => "头部",
        EquipSlot.Body => "身体（上衣）",
        EquipSlot.Hands => "手部",
        EquipSlot.Legs => "腿部",
        EquipSlot.Feet => "脚部",
        EquipSlot.Ears => "耳环",
        EquipSlot.Neck => "颈部（项链）",
        EquipSlot.Wrists => "腕部",
        EquipSlot.RFinger => "右戒",
        EquipSlot.LFinger => "左戒",
        _ => slot.ToString(),
    };

    private static string TargetKindLabel(string? kind)
    {
        var k = (kind ?? string.Empty).Trim();
        if (k.Equals("Player", StringComparison.OrdinalIgnoreCase)) return "玩家";
        if (k.Equals("Pet", StringComparison.OrdinalIgnoreCase)) return "宠物";
        if (k.Equals("Npc", StringComparison.OrdinalIgnoreCase)) return "NPC";
        return k.Length == 0 ? "NPC" : k;
    }

    private static Vector4 FineTuneStainColor(uint rgb)
    {
        float r = ((rgb >> 16) & 0xFF) / 255f;
        float g = ((rgb >> 8) & 0xFF) / 255f;
        float b = (rgb & 0xFF) / 255f;
        return new Vector4(r, g, b, 1f);
    }

    private static string FineTuneStainName(IReadOnlyList<(byte Id, string Name, uint ColorRgba, byte Shade)> stains, byte id)
    {
        if (id == 0) return "无染色";
        foreach (var s in stains) if (s.Id == id) return s.Name;
        return "#" + id;
    }

    // 固定尺寸的衣橱弹窗：每次打开时居中，之后可拖动；尺寸不做持久化。
    private static void SetNextWardrobePopupSizeCentered(float width, float height)
    {
        Vector2 center;
        try
        {
            var vp = ImGui.GetMainViewport();
            center = vp.WorkPos + vp.WorkSize * 0.5f;
        }
        catch
        {
            center = ImGui.GetIO().DisplaySize * 0.5f;
        }
        ImGui.SetNextWindowPos(center, ImGuiCond.Appearing, new Vector2(0.5f, 0.5f));
        ImGui.SetNextWindowSize(new Vector2(width, height), ImGuiCond.Always);
    }

    private void ResetFineTunePopupState()
    {
        _fineTuneMetaLoaded = false;
        _fineTuneMetaHat = true;
        _fineTuneMetaVisor = false;
        _fineTuneMetaWeapon = true;
        _fineTuneDyeLoaded = false;
        _fineTuneLoadedDyeSlot = null;
        _fineTuneDyeSlot = EquipSlot.Body;
        _fineTuneDyeChannel = 0;
        _fineTuneDyeStain1 = 0;
        _fineTuneDyeStain2 = 0;
        _fineTuneStainSearch = string.Empty;
        _fineTuneGlassesSearch = string.Empty;
        _fineTuneGlassesId = null;
        _fineTuneHairLoaded = false;
        _fineTuneHairColor = 0;
        _fineTuneHighlightEnabled = false;
        _fineTuneHighlightColor = 0;
        _heelSliderOffset = _simpleHeels?.IsAvailable == true && _simpleHeels.TryGetCurrentHeelOffset(out var currentHeel)
            ? Math.Clamp(currentHeel, SimpleHeelsAdapter.MinSliderHeight, SimpleHeelsAdapter.MaxSliderHeight)
            : 0f;
    }

    private void DrawFineTunePopup()
    {
        PushWardrobePopupStyle(16f, 14f);
        try
        {
            SetNextWardrobePopupSizeCentered(420f, 520f);
            bool open = true;
            var flags = ImGuiWindowFlags.NoTitleBar | ImGuiWindowFlags.NoSavedSettings | ImGuiWindowFlags.NoResize;
            if (ImGui.BeginPopupModal(FineTunePopupTitle, ref open, flags))
            {
                try
                {
                    bool available = _appearance.IsAvailable;
                    if (available && !_fineTuneMetaLoaded)
                    {
                        _fineTuneMetaLoaded = true;
                        _fineTuneMetaHat = _appearance.TryGetMetaState("hat", out var hatState) ? hatState : true;
                        _fineTuneMetaVisor = _appearance.TryGetMetaState("visor", out var visorState) && visorState;
                        _fineTuneMetaWeapon = _appearance.TryGetMetaState("weapon", out var weaponState) ? weaponState : true;
                    }

                    // 标题行：标题 + 右侧关闭按钮
                    if (ImGui.BeginTable("##ftHeader", 2, ImGuiTableFlags.SizingStretchProp | ImGuiTableFlags.NoSavedSettings))
                    {
                        try
                        {
                            ImGui.TableSetupColumn("##ftHeaderTitle", ImGuiTableColumnFlags.WidthStretch, 1f);
                            ImGui.TableSetupColumn("##ftHeaderClose", ImGuiTableColumnFlags.WidthFixed, 30f);
                            ImGui.TableNextColumn();
                            ImGui.AlignTextToFramePadding();
                            ImGui.TextColored(UiTheme.Primary, "🎨 精调");
                            ImGui.SameLine();
                            ImGui.TextDisabled("· 实时作用于本地玩家");
                            ImGui.TableNextColumn();
                            if (ImGui.Button("✕##FineTuneClose", new Vector2(28f, 24f))) ImGui.CloseCurrentPopup();
                            if (ImGui.IsItemHovered()) ImGui.SetTooltip("关闭精调浮窗");
                        }
                        finally { ImGui.EndTable(); }
                    }
                    if (!available)
                    {
                        ImGui.Dummy(new Vector2(1f, 2f));
                        ImGui.PushTextWrapPos(0f);
                        ImGui.TextColored(UiTheme.WithAlpha(UiTheme.Amber, 0.95f), "🌸 Glamourer 暂未就绪：开关、染色、眼镜与发色先置灰，等 Glamourer 连接后重新打开本窗口即可使用；「目标绑定」页仍可管理已有绑定。");
                        ImGui.PopTextWrapPos();
                    }
                    ImGui.Dummy(new Vector2(1f, 4f));

                    if (ImGui.BeginTabBar("##ftTabBar", ImGuiTabBarFlags.None))
                    {
                        try
                        {
                            if (ImGui.BeginTabItem("开关与隐藏##ftTabStates"))
                            {
                                try
                                {
                                    ImGui.BeginDisabled(!available);
                                    try { DrawFineTuneStatesTab(); }
                                    finally { ImGui.EndDisabled(); }
                                }
                                finally { ImGui.EndTabItem(); }
                            }
                            if (ImGui.BeginTabItem("双通道染色##ftTabDye"))
                            {
                                try
                                {
                                    ImGui.BeginDisabled(!available);
                                    try { DrawFineTuneDyeTab(available); }
                                    finally { ImGui.EndDisabled(); }
                                }
                                finally { ImGui.EndTabItem(); }
                            }
                            if (ImGui.BeginTabItem("眼镜与发色##ftTabHair"))
                            {
                                try
                                {
                                    ImGui.BeginDisabled(!available);
                                    try { DrawFineTuneGlassesAndHairTab(available); }
                                    finally { ImGui.EndDisabled(); }
                                }
                                finally { ImGui.EndTabItem(); }
                            }
                            if (ImGui.BeginTabItem("高跟##ftTabHeel"))
                            {
                                try { DrawFineTuneHeelTab(); }
                                finally { ImGui.EndTabItem(); }
                            }
                            if (ImGui.BeginTabItem("目标绑定##ftTabBindings"))
                            {
                                try { DrawFineTuneBindingsTab(); }
                                finally { ImGui.EndTabItem(); }
                            }
                        }
                        finally { ImGui.EndTabBar(); }
                    }
                }
                finally
                {
                    ImGui.EndPopup();
                }
            }
        }
        finally
        {
            PopWardrobePopupStyle();
        }
    }

    // ---- Tab：高跟（原主界面独立弹窗迁入精调统一管理） ----
    private void DrawFineTuneHeelTab()
    {
        ImGui.TextColored(UiTheme.Primary, "👠 高跟高度");
        ImGui.SameLine();
        ImGui.TextDisabled("· 实时作用于本地玩家（米）");
        ImGui.Dummy(new Vector2(1f, 2f));

        bool available = _simpleHeels?.IsAvailable == true;
        if (!available) ImGui.TextDisabled("SimpleHeels 未启用");
        else ImGui.TextDisabled(_simpleHeels!.StatusText);

        bool auto = _config.AutoApplyHeelHeight;
        if (ImGui.Checkbox("试穿脚部 / 套装时自动调高跟##FtHeelAutoApply", ref auto))
        {
            _config.AutoApplyHeelHeight = auto;
            _saveConfig();
        }
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("优先用你手动记住的高度，其次解析 Mod 名称/描述/已选子选项，未命中则恢复 SimpleHeels 自身规则。");

        ImGui.Dummy(new Vector2(1f, 4f));
        if (!available) ImGui.BeginDisabled();
        ImGui.SetNextItemWidth(-1f);
        bool changed = ImGui.SliderFloat("##FtHeelSlider", ref _heelSliderOffset, SimpleHeelsAdapter.MinSliderHeight, SimpleHeelsAdapter.MaxSliderHeight, "%.3f m");
        if (changed && _simpleHeels != null)
        {
            if (!_simpleHeels.TrySetLocalHeelOffset(_heelSliderOffset))
                SetToast("SimpleHeels 当前不可用，高跟未应用", true);
        }
        if (ImGui.IsItemDeactivatedAfterEdit()) PersistCurrentHeelToShoe();
        if (ImGui.IsItemHovered()) ImGui.SetTooltip("拖动实时调整；松开时若正在试穿脚部/整套 Mod，会记住这只鞋的高度。");

        ImGui.Dummy(new Vector2(1f, 4f));
        using (UiTheme.PushButton(ButtonKind.Secondary))
        {
            if (ImGui.Button("归零 (0.00)##FtHeelZero", new Vector2(124f, 28f)))
            {
                _heelSliderOffset = 0f;
                if (_simpleHeels?.TrySetLocalHeelOffset(0f) == true)
                {
                    PersistCurrentHeelToShoe();
                    SetToast("高跟已归零 (0.000 m)");
                }
            }
        }
        ImGui.SameLine(0f, 6f);
        using (UiTheme.PushButton(ButtonKind.Secondary))
        {
            if (ImGui.Button("恢复 SimpleHeels 规则##FtHeelNative", new Vector2(0f, 28f)))
            {
                if (_simpleHeels?.TryClearLocalHeelOverride() == true)
                {
                    if (_simpleHeels.TryGetCurrentHeelOffset(out var nativeOffset))
                        _heelSliderOffset = Math.Clamp(nativeOffset, SimpleHeelsAdapter.MinSliderHeight, SimpleHeelsAdapter.MaxSliderHeight);
                    SetToast("已清除 Mixwell 临时高跟，恢复 SimpleHeels 自身规则");
                }
                else SetToast("SimpleHeels 当前不可用，未改动规则", true);
            }
        }
        if (!available) ImGui.EndDisabled();

        ImGui.Dummy(new Vector2(1f, 4f));
        ImGui.PushTextWrapPos(0f);
        ImGui.TextDisabled("拖到 -0.15 ~ +0.30 m；自动解析仅在 -0.10 ~ +0.35 m 内识别，避免误判版本号。");
        ImGui.PopTextWrapPos();
    }

    // ---- Tab 1：开关与隐藏 ----
    private void DrawFineTuneStatesTab()
    {
        ImGui.TextColored(UiTheme.Primary, "显示开关");
        ImGui.SameLine();
        ImGui.TextDisabled("· 只切外观，不改装备");
        ImGui.Dummy(new Vector2(1f, 2f));
        if (ImGui.BeginTable("##ftMetaRow", 3, ImGuiTableFlags.SizingStretchSame | ImGuiTableFlags.NoSavedSettings))
        {
            ImGui.TableNextColumn();
            var hat = DrawFineTuneMetaButton("ftMetaHat", "hat", "头盔显示", "Glamourer HatState：显示 / 隐藏头部装备（只改外观显示，不改动实际装备）。", _fineTuneMetaHat);
            if (hat.HasValue) _fineTuneMetaHat = hat.Value;
            ImGui.TableNextColumn();
            var visor = DrawFineTuneMetaButton("ftMetaVisor", "visor", "面罩", "Glamourer VisorState：打开 / 合上面罩。", _fineTuneMetaVisor);
            if (visor.HasValue) _fineTuneMetaVisor = visor.Value;
            ImGui.TableNextColumn();
            var weapon = DrawFineTuneMetaButton("ftMetaWeapon", "weapon", "武器显示", "Glamourer WeaponState：显示 / 收起当前武器（只改外观显示，不改动实际装备）。", _fineTuneMetaWeapon);
            if (weapon.HasValue) _fineTuneMetaWeapon = weapon.Value;
            ImGui.EndTable();
        }
        ImGui.Dummy(new Vector2(1f, 6f));
        ImGui.Separator();
        ImGui.Dummy(new Vector2(1f, 6f));
        ImGui.TextColored(UiTheme.Primary, "皇帝的新衣 · 一键隐藏");
        ImGui.SameLine();
        ImGui.TextDisabled("· 只替换部位外观");
        ImGui.Dummy(new Vector2(1f, 2f));
        if (ImGui.BeginTable("##ftHideGrid", 5, ImGuiTableFlags.SizingStretchSame | ImGuiTableFlags.NoSavedSettings))
        {
            foreach (var def in FineTuneHideSlots)
            {
                ImGui.TableNextColumn();
                float bw = MathF.Max(36f, ImGui.GetContentRegionAvail().X);
                using (UiTheme.PushPillButton(ButtonKind.Chip))
                {
                    if (ImGui.Button(def.Label + "##ftHide_" + (int)def.Slot, new Vector2(bw, 30f)))
                    {
                        bool ok = _appearance.TryHideEquipmentSlot(def.Slot);
                        SetToast(ok ? "已用「皇帝的新衣」隐藏「" + def.Label + "」部位的外观" : "隐藏「" + def.Label + "」部位失败：请确认 Glamourer 已连接", !ok);
                    }
                }
                if (ImGui.IsItemHovered()) ImGui.SetTooltip("一键隐藏「" + FineTuneSlotFullLabel(def.Slot) + "」：把该部位替换为皇帝的新衣原版道具（只改外观，不动背包与实际装备）。");
            }
            ImGui.EndTable();
        }
        ImGui.Dummy(new Vector2(1f, 10f));
        float restoreW = MathF.Max(120f, ImGui.GetContentRegionAvail().X);
        using (UiTheme.PushButton(ButtonKind.Amber))
        {
            if (ImGui.Button("全部还原外观##ftRestoreAll", new Vector2(restoreW, 34f)))
            {
                bool ok = _appearance.RevertPlayer();
                if (ok)
                {
                    _fineTuneMetaLoaded = false;
                    _fineTuneHairLoaded = false;
                    _fineTuneDyeLoaded = false;
                    _fineTuneLoadedDyeSlot = null;
                    _fineTuneGlassesId = null;
                    SetToast("已全部还原外观：Glamourer 已将本地玩家恢复为游戏原生外观（不会卸载已启用的 Mod）");
                }
                else
                {
                    SetToast("全部还原外观失败：请确认 Glamourer 已连接", true);
                }
            }
        }
        if (ImGui.IsItemHovered()) ImGui.SetTooltip("撤销 Glamourer 对本地玩家施加的全部外观改动（装备外观、染色、眼镜、发色等），恢复游戏原生外观；不会卸载 Penumbra 里已启用的 Mod。");
    }

    private bool? DrawFineTuneMetaButton(string id, string metaKind, string label, string tip, bool current)
    {
        bool? result = null;
        float bw = MathF.Max(60f, ImGui.GetContentRegionAvail().X);
        using (UiTheme.PushPillButton(current ? ButtonKind.ChipActive : ButtonKind.Chip))
        {
            if (ImGui.Button(label + "：" + (current ? "开" : "关") + "##" + id, new Vector2(bw, 30f)))
            {
                bool target = !current;
                bool ok = _appearance.TrySetMetaState(metaKind, target);
                if (ok)
                {
                    result = target;
                    SetToast("已" + (target ? "开启" : "关闭") + "「" + label + "」");
                }
                else
                {
                    SetToast("切换「" + label + "」失败：请确认 Glamourer 已连接", true);
                }
            }
        }
        if (ImGui.IsItemHovered()) ImGui.SetTooltip(tip + "\n当前：" + (current ? "开" : "关") + " · 点击" + (current ? "关闭" : "开启"));
        return result;
    }

    // ---- Tab 2：7.0 双通道染色 ----
    private void EnsureFineTuneDyeLoaded(bool available)
    {
        if (!available || (_fineTuneDyeLoaded && _fineTuneLoadedDyeSlot == _fineTuneDyeSlot)) return;
        _fineTuneDyeLoaded = true;
        _fineTuneLoadedDyeSlot = _fineTuneDyeSlot;
        if (_appearance.TryGetCurrentSlotDyes(_fineTuneDyeSlot, out var s1, out var s2))
        {
            _fineTuneDyeStain1 = s1;
            _fineTuneDyeStain2 = s2;
        }
        else
        {
            _fineTuneDyeStain1 = 0;
            _fineTuneDyeStain2 = 0;
        }
    }

    private void ApplyFineTuneStain(byte stainId, string stainName)
    {
        if (!_appearance.IsAvailable) { SetToast("Glamourer 未连接，无法染色。", true); return; }
        byte s1 = _fineTuneDyeStain1, s2 = _fineTuneDyeStain2;
        if (_fineTuneDyeChannel == 0) s1 = stainId; else s2 = stainId;
        bool ok = _appearance.TrySetSlotDyes(_fineTuneDyeSlot, s1, s2);
        string slotLabel = FineTuneSlotLabel(_fineTuneDyeSlot);
        if (ok)
        {
            _fineTuneDyeStain1 = s1;
            _fineTuneDyeStain2 = s2;
            SetToast("已把「" + slotLabel + "」槽 " + (_fineTuneDyeChannel + 1) + " 染成「" + stainName + "」（#" + stainId + "）");
        }
        else
        {
            SetToast("染色失败：请确认「" + slotLabel + "」当前穿着装备且 Glamourer 已连接", true);
        }
    }

    private void ClearFineTuneCurrentDyeSlot()
    {
        byte s1 = _fineTuneDyeStain1, s2 = _fineTuneDyeStain2;
        if (_fineTuneDyeChannel == 0) s1 = 0; else s2 = 0;
        bool ok = _appearance.TrySetSlotDyes(_fineTuneDyeSlot, s1, s2);
        string slotLabel = FineTuneSlotLabel(_fineTuneDyeSlot);
        if (ok)
        {
            _fineTuneDyeStain1 = s1;
            _fineTuneDyeStain2 = s2;
            SetToast("已清除「" + slotLabel + "」槽 " + (_fineTuneDyeChannel + 1) + " 的染色");
        }
        else
        {
            SetToast("清除染色失败：请确认「" + slotLabel + "」当前穿着装备且 Glamourer 已连接", true);
        }
    }

    private void DrawFineTuneDyeTab(bool available)
    {
        ImGui.TextDisabled("部位（12 个装备槽，实时作用于本地玩家）");
        ImGui.Dummy(new Vector2(1f, 1f));
        if (ImGui.BeginTable("##ftDyeSlots", 6, ImGuiTableFlags.SizingStretchSame | ImGuiTableFlags.NoSavedSettings))
        {
            foreach (var def in FineTuneDyeSlots)
            {
                ImGui.TableNextColumn();
                bool selected = _fineTuneDyeSlot == def.Slot;
                float bw = MathF.Max(36f, ImGui.GetContentRegionAvail().X);
                using (UiTheme.PushPillButton(selected ? ButtonKind.ChipActive : ButtonKind.Chip))
                {
                    if (ImGui.Button(def.Label + "##ftDyeSlot_" + (int)def.Slot, new Vector2(bw, 28f)))
                    {
                        if (_fineTuneDyeSlot != def.Slot)
                        {
                            _fineTuneDyeSlot = def.Slot;
                            _fineTuneDyeLoaded = false;
                            _fineTuneLoadedDyeSlot = null;
                        }
                    }
                }
                if (ImGui.IsItemHovered()) ImGui.SetTooltip("选择要染色的部位：" + FineTuneSlotFullLabel(def.Slot));
            }
            ImGui.EndTable();
        }
        EnsureFineTuneDyeLoaded(available);

        ImGui.AlignTextToFramePadding();
        ImGui.TextDisabled("染剂槽");
        ImGui.SameLine();
        using (UiTheme.PushPillButton(_fineTuneDyeChannel == 0 ? ButtonKind.ChipActive : ButtonKind.Chip))
        {
            if (ImGui.Button("槽 1##ftDyeCh1", new Vector2(62f, 26f))) _fineTuneDyeChannel = 0;
        }
        if (ImGui.IsItemHovered()) ImGui.SetTooltip("切到槽 1：点击染剂只改当前部位的第一个染剂槽");
        ImGui.SameLine();
        using (UiTheme.PushPillButton(_fineTuneDyeChannel == 1 ? ButtonKind.ChipActive : ButtonKind.Chip))
        {
            if (ImGui.Button("槽 2##ftDyeCh2", new Vector2(62f, 26f))) _fineTuneDyeChannel = 1;
        }
        if (ImGui.IsItemHovered()) ImGui.SetTooltip("切到槽 2：点击染剂只改当前部位的第二个染剂槽（7.0 双通道）");
        ImGui.SameLine();
        using (UiTheme.PushButton(ButtonKind.Secondary))
        {
            if (ImGui.Button("清除当前槽染色##ftDyeClear", new Vector2(0f, 26f))) ClearFineTuneCurrentDyeSlot();
        }
        if (ImGui.IsItemHovered()) ImGui.SetTooltip("只把当前部位、当前槽的染剂清为 0（无染色），另一个槽保留不动");

        ImGui.Dummy(new Vector2(1f, 3f));
        var stains = _indexService.Stains;
        string query = (_fineTuneStainSearch ?? string.Empty).Trim();
        var filtered = new List<(byte Id, string Name, uint ColorRgba, byte Shade)>();
        foreach (var s in stains)
        {
            if (query.Length > 0
                && s.Name.IndexOf(query, StringComparison.OrdinalIgnoreCase) < 0
                && s.Id.ToString().IndexOf(query, StringComparison.OrdinalIgnoreCase) < 0) continue;
            filtered.Add(s);
        }
        ImGui.SetNextItemWidth(-1f);
        string stainSearch = _fineTuneStainSearch ?? string.Empty;
        ImGui.InputTextWithHint("##ftDyeSearch", "搜索染剂名称 / 编号（如 红 / 12）...", ref stainSearch, 64);
        _fineTuneStainSearch = stainSearch ?? string.Empty;
        byte activeStain = _fineTuneDyeChannel == 0 ? _fineTuneDyeStain1 : _fineTuneDyeStain2;
        ImGui.TextDisabled("共 " + filtered.Count + " 种 · 当前「" + FineTuneSlotLabel(_fineTuneDyeSlot) + "」槽 " + (_fineTuneDyeChannel + 1) + "：" + FineTuneStainName(stains, activeStain) + " · 点色块立即染色");

        if (filtered.Count == 0)
        {
            ImGui.Dummy(new Vector2(1f, 8f));
            ImGui.PushTextWrapPos(0f);
            ImGui.TextDisabled(stains.Count == 0 ? "未读取到 Lumina 染剂表（游戏数据尚未就绪）。" : "没有匹配「" + query + "」的染剂，换个关键词或编号试试。");
            ImGui.PopTextWrapPos();
            return;
        }

        float gridH = MathF.Max(110f, ImGui.GetContentRegionAvail().Y - 2f);
        if (ImGui.BeginTable("##ftDyeGrid", 8, ImGuiTableFlags.ScrollY | ImGuiTableFlags.NoSavedSettings | ImGuiTableFlags.SizingStretchSame, new Vector2(0f, gridH)))
        {
            foreach (var stain in filtered)
            {
                ImGui.TableNextColumn();
                ImGui.PushID((int)stain.Id);
                float cw = MathF.Max(24f, ImGui.GetContentRegionAvail().X);
                bool current = stain.Id == activeStain;
                bool clicked = ImGui.InvisibleButton("##ftDyeCell", new Vector2(cw, 46f));
                bool hovered = ImGui.IsItemHovered();
                Vector2 p0 = ImGui.GetItemRectMin();
                Vector2 p1 = new(p0.X + cw, p0.Y + 24f);
                var dl = ImGui.GetWindowDrawList();
                var col = FineTuneStainColor(stain.ColorRgba);
                if (current) dl.AddRectFilled(p0 - new Vector2(2f, 2f), p1 + new Vector2(2f, 2f), UiTheme.U32(UiTheme.Primary), 6f);
                dl.AddRectFilled(p0, p1, UiTheme.U32(hovered ? Vector4.Lerp(col, Vector4.One, 0.10f) : col), 5f);
                dl.AddRect(p0 + new Vector2(0.5f, 0.5f), p1 - new Vector2(0.5f, 0.5f), UiTheme.U32(UiTheme.WithAlpha(current ? UiTheme.White : UiTheme.Border, hovered || current ? 0.9f : 0.55f)), 5f, ImDrawFlags.RoundCornersAll, current ? 1.5f : 1f);
                string label = FitText(dl, stain.Name, cw);
                dl.AddText(new Vector2(p0.X + 1f, p0.Y + 27f), UiTheme.U32(current ? UiTheme.Primary : (hovered ? UiTheme.Text : UiTheme.TextMuted)), label);
                if (hovered)
                {
                    ImGui.SetTooltip(stain.Name + "（#" + stain.Id + "）\n点击立即染到「" + FineTuneSlotLabel(_fineTuneDyeSlot) + "」槽 " + (_fineTuneDyeChannel + 1));
                }
                ImGui.PopID();
                if (clicked) ApplyFineTuneStain(stain.Id, stain.Name);
            }
            ImGui.EndTable();
        }
    }

    // ---- Tab 3：7.0 眼镜（BonusItem）与发色 / 挑染 ----
    private void ApplyFineTuneGlasses(ushort id, string name)
    {
        if (!_appearance.IsAvailable) { SetToast("Glamourer 未连接，无法切换眼镜。", true); return; }
        bool ok = _appearance.TrySetGlasses(id);
        if (ok)
        {
            _fineTuneGlassesId = id;
            SetToast(id == 0 ? "已摘下眼镜" : "已戴上眼镜「" + name + "」（#" + id + "）");
        }
        else
        {
            SetToast("切换眼镜失败：请确认 Glamourer 已连接", true);
        }
    }

    private void ApplyFineTuneHairColors()
    {
        if (!_appearance.IsAvailable) { SetToast("Glamourer 未连接，无法应用发色。", true); return; }
        byte hair = (byte)Math.Clamp(_fineTuneHairColor, 0, 191);
        byte highlight = (byte)Math.Clamp(_fineTuneHighlightColor, 0, 191);
        bool ok = _appearance.TrySetHairColors(hair, _fineTuneHighlightEnabled, highlight);
        if (ok)
        {
            SetToast("已应用发色：发色 #" + hair + " · 挑染" + (_fineTuneHighlightEnabled ? "开启（#" + highlight + "）" : "关闭"));
        }
        else
        {
            SetToast("应用发色失败：请确认 Glamourer 已连接", true);
        }
    }

    private void DrawFineTuneGlassesAndHairTab(bool available)
    {
        if (available && !_fineTuneHairLoaded)
        {
            _fineTuneHairLoaded = true;
            if (_appearance.TryGetGlasses(out var curGlasses)) _fineTuneGlassesId = curGlasses;
            if (_appearance.TryGetHairColors(out var curHair, out var curHighlights, out var curHighlightColor))
            {
                _fineTuneHairColor = Math.Clamp((int)curHair, 0, 191);
                _fineTuneHighlightEnabled = curHighlights;
                _fineTuneHighlightColor = Math.Clamp((int)curHighlightColor, 0, 191);
            }
        }

        ImGui.TextColored(UiTheme.Primary, "👓 7.0 眼镜（BonusItem）");
        ImGui.SameLine();
        ImGui.TextDisabled("· 点击立即生效");
        ImGui.SetNextItemWidth(-1f);
        string glassesSearch = _fineTuneGlassesSearch ?? string.Empty;
        ImGui.InputTextWithHint("##ftGlassesSearch", "搜索眼镜名称 / 编号...", ref glassesSearch, 64);
        _fineTuneGlassesSearch = glassesSearch ?? string.Empty;
        var glasses = _indexService.Glasses;
        string query = (_fineTuneGlassesSearch ?? string.Empty).Trim();
        ImGui.BeginChild("##ftGlassesList", new Vector2(0f, 132f), false, ImGuiWindowFlags.None);
        try
        {
            bool removeSelected = !_fineTuneGlassesId.HasValue || _fineTuneGlassesId.Value == 0;
            if (ImGui.Selectable("摘下眼镜 (0)##ftGlasses_0", removeSelected, ImGuiSelectableFlags.None, new Vector2(ImGui.GetContentRegionAvail().X, 24f)))
                ApplyFineTuneGlasses(0, "摘下眼镜");
            if (ImGui.IsItemHovered()) ImGui.SetTooltip("摘下脸部配饰（Glamourer BonusItem Glasses = 0）");
            int shown = 0;
            foreach (var g in glasses)
            {
                if (query.Length > 0
                    && g.Name.IndexOf(query, StringComparison.OrdinalIgnoreCase) < 0
                    && g.Id.ToString().IndexOf(query, StringComparison.OrdinalIgnoreCase) < 0) continue;
                shown++;
                bool selected = _fineTuneGlassesId.HasValue && _fineTuneGlassesId.Value == g.Id;
                if (ImGui.Selectable(g.Name + " (" + g.Id + ")##ftGlasses_" + g.Id, selected, ImGuiSelectableFlags.None, new Vector2(ImGui.GetContentRegionAvail().X, 24f)))
                    ApplyFineTuneGlasses(g.Id, g.Name);
                if (ImGui.IsItemHovered()) ImGui.SetTooltip("点击立即戴上「" + g.Name + "」（Glasses #" + g.Id + "）");
            }
            if (glasses.Count == 0) ImGui.TextDisabled("未读取到眼镜目录（游戏数据尚未就绪）。");
            else if (shown == 0 && query.Length > 0) ImGui.TextDisabled("没有匹配「" + query + "」的眼镜。");
        }
        finally
        {
            ImGui.EndChild();
        }

        ImGui.Dummy(new Vector2(1f, 2f));
        ImGui.Separator();
        ImGui.Dummy(new Vector2(1f, 2f));
        ImGui.TextColored(UiTheme.Primary, "💇 发色 / 挑染");
        ImGui.SameLine();
        ImGui.TextDisabled("· 索引 0~191");
        bool hl = _fineTuneHighlightEnabled;
        if (ImGui.Checkbox("启用挑染##ftHighlightEnabled", ref hl))
        {
            _fineTuneHighlightEnabled = hl;
            ApplyFineTuneHairColors();
        }
        if (ImGui.IsItemHovered()) ImGui.SetTooltip("开启 / 关闭挑染：勾选变化时立即应用（同时带上当前发色与挑染色索引）");
        int hair = Math.Clamp(_fineTuneHairColor, 0, 191);
        ImGui.SetNextItemWidth(MathF.Max(120f, ImGui.GetContentRegionAvail().X - 96f));
        if (ImGui.SliderInt("发色##ftHairColor", ref hair, 0, 191, "%d"))
            _fineTuneHairColor = Math.Clamp(hair, 0, 191);
        bool hairReleased = ImGui.IsItemDeactivatedAfterEdit();
        int highlightColor = Math.Clamp(_fineTuneHighlightColor, 0, 191);
        ImGui.SetNextItemWidth(MathF.Max(120f, ImGui.GetContentRegionAvail().X - 96f));
        if (ImGui.SliderInt("挑染色##ftHighlightColor", ref highlightColor, 0, 191, "%d"))
            _fineTuneHighlightColor = Math.Clamp(highlightColor, 0, 191);
        bool highlightReleased = ImGui.IsItemDeactivatedAfterEdit();
        if (hairReleased || highlightReleased) ApplyFineTuneHairColors();
        ImGui.TextDisabled("拖动释放后即时生效，也可以点下面的按钮手动应用。");
        using (UiTheme.PushButton(ButtonKind.Primary))
        {
            if (ImGui.Button("应用发色##ftApplyHair", new Vector2(0f, 30f))) ApplyFineTuneHairColors();
        }
        if (ImGui.IsItemHovered()) ImGui.SetTooltip("立即调用 Glamourer 应用发色索引、挑染开关与挑染色索引（只改 Customize 里的发色相关字段）");
    }

    // ---- Tab 4：目标持久绑定 ----
    private string ResolveBoundTargetsLabel(TargetAppearanceBinding b)
    {
        var parts = new List<string>();
        if (!string.IsNullOrWhiteSpace(b.BoundCardId))
        {
            var card = _config.CharacterCards.FirstOrDefault(c => c != null && string.Equals(c.Id, b.BoundCardId, StringComparison.OrdinalIgnoreCase));
            parts.Add(card != null ? "角色卡「" + card.Name + "」" : "角色卡（已缺失）");
        }
        if (!string.IsNullOrWhiteSpace(b.BoundPresetId))
        {
            var preset = _config.Presets.FirstOrDefault(p => p != null && string.Equals(p.Id, b.BoundPresetId, StringComparison.OrdinalIgnoreCase));
            parts.Add(preset != null ? "套装「" + preset.Name + "」" : "套装（已缺失）");
        }
        return parts.Count == 0 ? "未绑定套装或角色卡" : string.Join(" + ", parts);
    }

    private void DrawFineTuneBindingsTab()
    {
        var bindings = _config.TargetBindings != null ? _config.TargetBindings.Where(b => b != null).ToList() : new List<TargetAppearanceBinding>();
        if (bindings.Count == 0)
        {
            ImGui.Dummy(new Vector2(1f, 24f));
            ImGui.PushTextWrapPos(0f);
            ImGui.TextColored(UiTheme.TextMuted, "还没有设置目标持久绑定。");
            ImGui.Dummy(new Vector2(1f, 4f));
            ImGui.TextWrapped("在「我的搭配」或「角色卡」卡片上右键即可绑定当前选中的他人或宠物。");
            ImGui.PopTextWrapPos();
            return;
        }

        ImGui.TextDisabled("共 " + bindings.Count + " 条持久绑定 · 目标进入视野会自动应用一次");
        ImGui.Dummy(new Vector2(1f, 2f));
        float listH = MathF.Max(120f, ImGui.GetContentRegionAvail().Y - 2f);
        ImGui.BeginChild("##ftBindingList", new Vector2(0f, listH), false, ImGuiWindowFlags.None);
        try
        {
            for (int i = 0; i < bindings.Count; i++)
            {
                var b = bindings[i];
                ImGui.PushID(i);
                try
                {
                    string name = string.IsNullOrWhiteSpace(b.TargetName) ? "（未命名目标）" : b.TargetName.Trim();
                    var dl = ImGui.GetWindowDrawList();
                    ImGui.TextColored(b.Enabled ? UiTheme.Text : UiTheme.TextMuted, FitText(dl, "🎯 " + name, 210f));
                    ImGui.SameLine();
                    ImGui.TextDisabled("· " + TargetKindLabel(b.TargetKind));
                    if (!b.Enabled)
                    {
                        ImGui.SameLine();
                        ImGui.TextColored(UiTheme.WithAlpha(UiTheme.Amber, 0.95f), "· 已停用");
                    }
                    ImGui.TextDisabled("绑定：" + FitText(dl, ResolveBoundTargetsLabel(b), 318f));
                    bool enabled = b.Enabled;
                    if (ImGui.Checkbox("启用##ftBindEnable", ref enabled))
                    {
                        bool ok = _wardrobe.ToggleTargetBinding(b.Id, enabled);
                        if (ok) SetToast((enabled ? "已启用" : "已停用") + "目标「" + name + "」的持久绑定" + (enabled ? "：目标在视野内会自动应用" : "：不再自动应用"));
                        else SetToast("切换持久绑定状态失败：找不到这条绑定", true);
                    }
                    if (ImGui.IsItemHovered()) ImGui.SetTooltip(b.Enabled ? "当前已启用：取消勾选后停用（目标进入视野不再自动应用）" : "当前已停用：勾选后重新启用（目标在视野内会再次自动生效）");
                    ImGui.SameLine();
                    using (UiTheme.PushPillButton(ButtonKind.Secondary))
                    {
                        if (ImGui.Button("立即生效##ftBindApply", new Vector2(88f, 26f)))
                        {
                            bool ok = _wardrobe.ReapplyTargetBindingNow(b, out var fb);
                            SetToast(string.IsNullOrWhiteSpace(fb) ? (ok ? "已对「" + name + "」立即应用持久绑定" : "立即应用失败") : fb, !ok);
                        }
                    }
                    if (ImGui.IsItemHovered()) ImGui.SetTooltip("立即对当前视野内名字匹配的目标应用一次绑定（先角色卡 Customize，再套装外观）");
                    ImGui.SameLine();
                    using (UiTheme.PushButton(ButtonKind.Danger))
                    {
                        if (ImGui.Button("删除##ftBindDelete", new Vector2(60f, 26f)))
                        {
                            if (_wardrobe.RemoveTargetBinding(b.Id)) SetToast("已删除目标「" + name + "」的持久绑定（已应用的外观不会回滚）");
                            else SetToast("删除持久绑定失败：找不到这条绑定", true);
                        }
                    }
                    if (ImGui.IsItemHovered()) ImGui.SetTooltip("只删除这条持久绑定；已经应用到目标身上的外观不会回滚");
                    ImGui.Dummy(new Vector2(1f, 4f));
                    ImGui.Separator();
                    ImGui.Dummy(new Vector2(1f, 4f));
                }
                finally
                {
                    ImGui.PopID();
                }
            }
        }
        finally
        {
            ImGui.EndChild();
        }
    }

    // ===================== 导入 Glamourer 设计 =====================
    private static string ImportDesignDisplayName(Guid id, string? name)
    {
        var trimmed = (name ?? string.Empty).Trim();
        return trimmed.Length > 0 ? trimmed : "未命名设计 " + id.ToString("N")[..8];
    }

    private void LoadImportGlamourerDesigns()
    {
        try
        {
            var designs = _appearance.GetGlamourerDesigns();
            _importDesigns = designs != null ? designs.ToList() : new List<(Guid Id, string Name)>();
        }
        catch
        {
            _importDesigns = new List<(Guid Id, string Name)>();
        }
    }

    private bool PresetNameExists(string? name)
    {
        var key = (name ?? string.Empty).Trim();
        if (key.Length == 0) return false;
        return _config.Presets != null && _config.Presets.Any(p => p != null && string.Equals((p.Name ?? string.Empty).Trim(), key, StringComparison.OrdinalIgnoreCase));
    }

    // 读取设计快照并新建同名套装；已存在同名套装或读取失败返回 false。
    private bool TryImportGlamourerDesign(Guid designId, string displayName)
    {
        if (PresetNameExists(displayName) || !_appearance.IsAvailable) return false;
        var b64 = _appearance.GetGlamourerDesignBase64(designId);
        if (string.IsNullOrWhiteSpace(b64)) return false;
        var preset = new ModPreset
        {
            Id = Guid.NewGuid().ToString("N"),
            Name = displayName,
            GlamourerStateBase64 = b64,
            IsGlamourerImport = true,
            CreatedAtUtc = DateTime.UtcNow,
        };
        _config.Presets.Add(preset);
        _saveConfig();
        return true;
    }

    private void ImportAllFilteredGlamourerDesigns(List<(Guid Id, string Name)> filtered)
    {
        if (!_appearance.IsAvailable) { SetToast("批量导入失败：Glamourer 未连接", true); return; }
        int imported = 0, skipped = 0, failed = 0;
        var failedNames = new List<string>();
        foreach (var d in filtered)
        {
            if (PresetNameExists(d.Name)) { skipped++; continue; }
            if (TryImportGlamourerDesign(d.Id, d.Name)) imported++;
            else if (PresetNameExists(d.Name)) skipped++;
            else { failed++; failedNames.Add(d.Name); }
        }
        if (imported == 0 && failed == 0)
        {
            SetToast(skipped > 0 ? "当前筛选的 " + skipped + " 个设计都已存在同名套装，没有新增" : "当前筛选下没有可导入的设计");
        }
        else if (failed == 0)
        {
            SetToast("已批量导入 " + imported + " 个 Glamourer 设计" + (skipped > 0 ? "（跳过 " + skipped + " 个同名）" : string.Empty));
        }
        else
        {
            string detail = failedNames.Count > 0 ? "（失败：" + string.Join("、", failedNames.Take(3)) + (failedNames.Count > 3 ? " 等" : string.Empty) + "）" : string.Empty;
            SetToast("批量导入完成：新增 " + imported + " 个，跳过同名 " + skipped + " 个，失败 " + failed + " 个" + detail, imported == 0);
        }
    }

    private void DrawImportGlamourerPopup()
    {
        PushWardrobePopupStyle(16f, 14f);
        try
        {
            SetNextWardrobePopupSizeCentered(470f, 500f);
            bool open = true;
            var flags = ImGuiWindowFlags.NoTitleBar | ImGuiWindowFlags.NoSavedSettings | ImGuiWindowFlags.NoResize;
            if (ImGui.BeginPopupModal(ImportGlamourerPopupTitle, ref open, flags))
            {
                try
                {
                    bool available = _appearance.IsAvailable;
                    if (ImGui.BeginTable("##impHeader", 2, ImGuiTableFlags.SizingStretchProp | ImGuiTableFlags.NoSavedSettings))
                    {
                        try
                        {
                            ImGui.TableSetupColumn("##impHeaderTitle", ImGuiTableColumnFlags.WidthStretch, 1f);
                            ImGui.TableSetupColumn("##impHeaderClose", ImGuiTableColumnFlags.WidthFixed, 30f);
                            ImGui.TableNextColumn();
                            ImGui.AlignTextToFramePadding();
                            ImGui.TextColored(UiTheme.Primary, "导入 Glamourer 设计");
                            ImGui.SameLine();
                            ImGui.TextDisabled("· 转为「我的搭配」");
                            ImGui.TableNextColumn();
                            if (ImGui.Button("✕##ImportGlamourerClose", new Vector2(28f, 24f))) ImGui.CloseCurrentPopup();
                            if (ImGui.IsItemHovered()) ImGui.SetTooltip("关闭导入弹窗");
                        }
                        finally { ImGui.EndTable(); }
                    }
                    ImGui.PushTextWrapPos(0f);
                    ImGui.TextColored(UiTheme.TextMuted, "从本机 Glamourer 读取全部设计，导入后成为普通套装（可穿到自己身上、应用到目标或设为持久绑定）。已导入同名套装的设计会标记并跳过。");
                    ImGui.PopTextWrapPos();
                    ImGui.Dummy(new Vector2(1f, 2f));

                    float availW = ImGui.GetContentRegionAvail().X;
                    ImGui.SetNextItemWidth(MathF.Max(120f, availW - 76f));
                    string importDesignSearch = _importDesignSearch ?? string.Empty;
                    ImGui.InputTextWithHint("##impSearch", "搜索设计名称 / ID...", ref importDesignSearch, 64);
                    _importDesignSearch = importDesignSearch ?? string.Empty;
                    ImGui.SameLine();
                    using (UiTheme.PushPillButton(ButtonKind.Secondary))
                    {
                        if (ImGui.Button("刷新##impRefresh", new Vector2(68f, 26f))) LoadImportGlamourerDesigns();
                    }
                    if (ImGui.IsItemHovered()) ImGui.SetTooltip("重新从 Glamourer 读取本机设计列表（在 Glamourer 里刚保存的设计需要刷新才会出现）");

                    string query = (_importDesignSearch ?? string.Empty).Trim();
                    var filtered = new List<(Guid Id, string Name)>();
                    int importedTotal = 0;
                    foreach (var d in _importDesigns)
                    {
                        string displayName = ImportDesignDisplayName(d.Id, d.Name);
                        if (PresetNameExists(displayName)) importedTotal++;
                        if (query.Length > 0
                            && displayName.IndexOf(query, StringComparison.OrdinalIgnoreCase) < 0
                            && d.Id.ToString("N").IndexOf(query, StringComparison.OrdinalIgnoreCase) < 0
                            && d.Id.ToString("D").IndexOf(query, StringComparison.OrdinalIgnoreCase) < 0) continue;
                        filtered.Add((d.Id, displayName));
                    }
                    if (!available)
                    {
                        ImGui.PushTextWrapPos(0f);
                        ImGui.TextColored(UiTheme.WithAlpha(UiTheme.Amber, 0.95f), _importDesigns.Count > 0
                            ? "Glamourer 当前未连接：列表来自上次读取，暂时无法导入；连接后点「刷新」重试。"
                            : "Glamourer 当前未连接：连上 Glamourer 后点「刷新」读取本机设计。");
                        ImGui.PopTextWrapPos();
                    }
                    else
                    {
                        ImGui.TextDisabled("共 " + _importDesigns.Count + " 个设计 · 已导入同名 " + importedTotal + " 个 · 当前筛选 " + filtered.Count + " 个");
                    }
                    ImGui.Dummy(new Vector2(1f, 2f));

                    int pending = filtered.Count(d => !PresetNameExists(d.Name));
                    float listH = MathF.Max(140f, ImGui.GetContentRegionAvail().Y - 44f);
                    if (ImGui.BeginTable("##impList", 2, ImGuiTableFlags.ScrollY | ImGuiTableFlags.NoSavedSettings | ImGuiTableFlags.SizingStretchProp | ImGuiTableFlags.RowBg, new Vector2(0f, listH)))
                    {
                        try
                        {
                            ImGui.TableSetupColumn("设计", ImGuiTableColumnFlags.WidthStretch, 1f);
                            ImGui.TableSetupColumn("操作", ImGuiTableColumnFlags.WidthFixed, 86f);
                            if (filtered.Count == 0)
                            {
                                ImGui.TableNextRow();
                                ImGui.TableNextColumn();
                                ImGui.AlignTextToFramePadding();
                                ImGui.PushTextWrapPos(0f);
                                ImGui.TextDisabled(_importDesigns.Count == 0
                                    ? (available ? "没有读取到本机 Glamourer 设计，可点「刷新」重试。" : "尚未读取设计，连接 Glamourer 后点「刷新」。")
                                    : "没有匹配搜索条件的设计。");
                                ImGui.PopTextWrapPos();
                            }
                            for (int i = 0; i < filtered.Count; i++)
                            {
                                var d = filtered[i];
                                bool exists = PresetNameExists(d.Name);
                                ImGui.TableNextRow();
                                ImGui.PushID(i);
                                try
                                {
                                    ImGui.TableNextColumn();
                                    ImGui.AlignTextToFramePadding();
                                    ImGui.TextColored(exists ? UiTheme.TextMuted : UiTheme.Text, FitText(ImGui.GetWindowDrawList(), d.Name, MathF.Max(120f, ImGui.GetContentRegionAvail().X - 12f)));
                                    if (ImGui.IsItemHovered()) ImGui.SetTooltip(d.Name + "\n设计 ID：" + d.Id.ToString("D") + (exists ? "\n已有同名套装：已标记，避免重复导入" : "\n尚未导入"));
                                    ImGui.TableNextColumn();
                                    if (exists)
                                    {
                                        ImGui.AlignTextToFramePadding();
                                        ImGui.TextColored(UiTheme.WithAlpha(UiTheme.Emerald, 0.80f), "✓ 已导入");
                                        if (ImGui.IsItemHovered()) ImGui.SetTooltip("已存在同名套装「" + d.Name + "」，不会重复导入。\n如需重新导入，请先在「我的搭配」里重命名或删除旧套装。");
                                    }
                                    else
                                    {
                                        float bw = MathF.Max(56f, ImGui.GetContentRegionAvail().X);
                                        using (UiTheme.PushPillButton(ButtonKind.Primary))
                                        {
                                            ImGui.BeginDisabled(!available);
                                            try
                                            {
                                                if (ImGui.Button("导入##impImportOne", new Vector2(bw, 26f)))
                                                {
                                                    if (TryImportGlamourerDesign(d.Id, d.Name))
                                                        SetToast("已把 Glamourer 设计「" + d.Name + "」导入为套装，可在「我的搭配」中使用");
                                                    else if (PresetNameExists(d.Name))
                                                        SetToast("已存在同名套装「" + d.Name + "」，已跳过以免重复导入");
                                                    else if (!_appearance.IsAvailable)
                                                        SetToast("导入失败：Glamourer 未连接", true);
                                                    else
                                                        SetToast("导入失败：未能读取设计「" + d.Name + "」的数据（设计可能为空或已被删除）", true);
                                                }
                                            }
                                            finally { ImGui.EndDisabled(); }
                                        }
                                        if (ImGui.IsItemHovered()) ImGui.SetTooltip(available ? "读取该设计的 Base64 并新建一个同名套装（不会自动穿到身上）" : "Glamourer 未连接，暂时无法导入");
                                    }
                                }
                                finally { ImGui.PopID(); }
                            }
                        }
                        finally { ImGui.EndTable(); }
                    }

                    using (UiTheme.PushButton(ButtonKind.Primary))
                    {
                        ImGui.BeginDisabled(!available || pending == 0);
                        try
                        {
                            if (ImGui.Button("导入当前筛选全部（" + pending + " 个待导入）##impImportAll", new Vector2(MathF.Max(160f, ImGui.GetContentRegionAvail().X), 32f)))
                                ImportAllFilteredGlamourerDesigns(filtered);
                        }
                        finally { ImGui.EndDisabled(); }
                    }
                    if (ImGui.IsItemHovered()) ImGui.SetTooltip(pending == 0 ? "当前筛选下没有待导入的设计（没有匹配项或全部已导入同名套装）" : "按当前搜索条件批量导入全部未导入的设计；已有同名套装的会自动跳过，不会覆盖。");
                }
                finally
                {
                    ImGui.EndPopup();
                }
            }
        }
        finally
        {
            PopWardrobePopupStyle();
        }
    }

    private readonly Dictionary<int, ModEntry?> _glamourerPickerSelections = new();

    private void ResetGlamourerPickerSelections()
    {
        _glamourerPickerSelections.Clear();
        var choice = _presetService.PendingGlamourerChoice;
        if (choice == null) return;
        var preset = _config.Presets?.FirstOrDefault(p => p != null && string.Equals(p.Id, choice.PresetId, StringComparison.OrdinalIgnoreCase));
        var storedDirs = preset?.IsUserConfirmedMods == true && preset.EnabledMods != null
            ? new HashSet<string>(preset.EnabledMods.Where(e => e != null && !string.IsNullOrWhiteSpace(e.ModDir)).Select(e => e.ModDir), StringComparer.OrdinalIgnoreCase)
            : null;
        for (int s = 0; s < choice.AmbiguousSlots.Count; s++)
        {
            var slot = choice.AmbiguousSlots[s];
            ModEntry? pre = storedDirs != null
                ? slot.Candidates.FirstOrDefault(c => storedDirs.Contains(c.DirectoryName))
                : null;
            if (pre != null) _glamourerPickerSelections[s] = pre;
        }
    }

    private void DrawGlamourerAmbiguousPickerPopup()
    {
        if (!_glamourerPickerOpen) return;
        if (_manualCapturePending || _autoCapture.HideUiForCapture || _presetService.HideUiForCapture) return;
        var choice = _presetService.PendingGlamourerChoice;
        if (choice == null || choice.AmbiguousSlots.Count == 0) { _glamourerPickerOpen = false; return; }

        PushWardrobePopupStyle(16f, 14f);
        try
        {
            ImGui.SetNextWindowSize(new Vector2(460f, 440f), ImGuiCond.FirstUseEver);
            if (ImGui.Begin(GlamourerPickerPopupTitle, ref _glamourerPickerOpen, ImGuiWindowFlags.NoCollapse))
            {
                try
                {
                    ImGui.TextColored(UiTheme.Primary, $"为「{choice.PresetName}」挑选正确 Mod");
                    ImGui.TextDisabled("可自由拖动本窗口并旋转/缩放游戏镜头观察效果；点击候选立即试穿。");
                    ImGui.Dummy(new Vector2(1f, 6f));

                    float listH = MathF.Max(160f, ImGui.GetContentRegionAvail().Y - 46f);
                    ImGui.BeginChild("##GlamourerPickerList", new Vector2(0f, listH), true);
                    try
                    {
                        for (int s = 0; s < choice.AmbiguousSlots.Count; s++)
                        {
                            var slot = choice.AmbiguousSlots[s];
                            _glamourerPickerSelections.TryGetValue(s, out var picked);

                            ImGui.TextColored(UiTheme.Amber, $"{s + 1}. {slot.SlotLabel}");
                            ImGui.SameLine(0f, 10f);
                            if (picked != null)
                            {
                                ImGui.TextColored(UiTheme.Primary, $"已选：{picked.DisplayName}");
                                ImGui.SameLine(0f, 8f);
                                using (UiTheme.PushPillButton(ButtonKind.Chip))
                                {
                                    if (ImGui.SmallButton($"清除##clrSlot{s}"))
                                        _glamourerPickerSelections[s] = null;
                                }
                            }
                            else
                            {
                                ImGui.TextDisabled("（未选，保持现状）");
                            }

                            foreach (var cand in slot.Candidates)
                            {
                                bool isSel = picked != null && string.Equals(picked.DirectoryName, cand.DirectoryName, StringComparison.OrdinalIgnoreCase);
                                string label = cand.DisplayName;
                                string bodyLabel = !string.IsNullOrWhiteSpace(cand.BodySubType) ? cand.BodySubType : cand.BodyFamily;
                                if (!string.IsNullOrWhiteSpace(bodyLabel) && !string.Equals(bodyLabel, "Unknown", StringComparison.OrdinalIgnoreCase)) label += $"  [{bodyLabel}]";
                                if (_config.ModNotes != null && _config.ModNotes.TryGetValue(cand.DirectoryName, out var modNote) && !string.IsNullOrWhiteSpace(modNote)) label += $"  · {modNote}";
                                if (ImGui.Selectable($"{label}##cand_{s}_{cand.DirectoryName}", isSel))
                                {
                                    _glamourerPickerSelections[s] = cand;
                                    _presetService.PreviewGlamourerCandidate(choice.PresetId, cand, picked, slot.Candidates);
                                }
                            }
                            ImGui.Dummy(new Vector2(1f, 6f));
                        }
                    }
                    finally { ImGui.EndChild(); }

                    ImGui.Dummy(new Vector2(1f, 4f));
                    var chosenList = _glamourerPickerSelections.Values.Where(v => v != null).Cast<ModEntry>().ToList();
                    using (UiTheme.PushButton(ButtonKind.Primary))
                    {
                        if (ImGui.Button($"写入此预设（已选 {chosenList.Count} 项）##ConfirmGlamourerChoice", new Vector2(220f, 32f)))
                        {
                            if (_presetService.ConfirmGlamourerChoice(choice.PresetId, chosenList, out string fb))
                                SetToast(fb);
                            else
                                SetToast(fb, true);
                            _glamourerPickerOpen = false;
                        }
                    }
                    ImGui.SameLine(0f, 10f);
                    using (UiTheme.PushPillButton(ButtonKind.Chip))
                    {
                        if (ImGui.Button("关闭##CancelGlamourerChoice", new Vector2(96f, 32f)))
                            _glamourerPickerOpen = false;
                    }
                }
                finally { ImGui.End(); }
            }
        }
        finally { PopWardrobePopupStyle(); }
    }
}
