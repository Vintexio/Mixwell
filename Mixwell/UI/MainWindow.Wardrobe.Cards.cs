using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Game.ClientState.Objects.Enums;
using Dalamud.Game.ClientState.Objects.Types;
using Dalamud.Interface.Textures.TextureWraps;
using ModAtlas.Core.Models;
using ModAtlas.Services;

namespace ModAtlas.UI;

// 衣橱 · 我的搭配（套装）画报墙与 OC 角色卡画报墙。
public sealed partial class MainWindow
{
    private string _ctxPresetId = string.Empty;
    private string _ctxCardId = string.Empty;
    private string _wardrobeSelectedPresetId = string.Empty;

    // 搭配/角色卡帧缓存（避免每帧重新过滤与排序分配 List）
    private string _presetGalleryCacheKey = string.Empty;
    private List<ModPreset> _presetGalleryCache = new();
    private string _cardGalleryCacheKey = string.Empty;
    private List<CharacterCard> _cardGalleryCache = new();
    private int _cardGalleryTotalCount;

    private static string PresetPreviewKey(string presetId) => "preset_" + presetId;
    private static string CardCoverKey(string cardId) => "occard_" + cardId;

    // ===================== 我的搭配 =====================
    private List<ModPreset> SortPresetsForWardrobe(List<ModPreset> items)
    {
        var pinned = _config.PinnedPresetIds;
        int PinnedRank(ModPreset p)
        {
            int pinnedIndex = GetPinnedIndex(pinned, p.Id);
            return pinnedIndex >= 0 ? pinnedIndex : int.MaxValue;
        }

        // 置顶始终最前；其余按模式排列（默认：收藏优先 + 原序；最新：创建时间降序；名称：A-Z）。
        switch (_config.WardrobeSortMode)
        {
            case 1:
                return items.OrderBy(PinnedRank).ThenByDescending(p => p.CreatedAtUtc).ToList();
            case 2:
                return items.OrderBy(PinnedRank).ThenBy(p => (p.Name ?? string.Empty).Trim(), StringComparer.OrdinalIgnoreCase).ToList();
            default:
                return items.OrderBy(PinnedRank).ThenBy(p => p.IsFavorite ? 0 : 1).ToList();
        }
    }

    private bool IsPresetPinned(ModPreset p)
        => p != null && GetPinnedIndex(_config.PinnedPresetIds, p.Id) >= 0;

    private void PinPresetToFront(ModPreset p)
    {
        if (p == null || string.IsNullOrWhiteSpace(p.Id)) return;
        _config.PinnedPresetIds ??= new List<string>();
        _config.PinnedPresetIds.RemoveAll(id => string.Equals(id, p.Id, StringComparison.OrdinalIgnoreCase));
        _config.PinnedPresetIds.Insert(0, p.Id);
        _saveConfig();
        SetToast("已将搭配「" + p.Name + "」置顶到最前");
    }

    private void UnpinPreset(ModPreset p)
    {
        if (p == null || _config.PinnedPresetIds == null) return;
        if (_config.PinnedPresetIds.RemoveAll(id => string.Equals(id, p.Id, StringComparison.OrdinalIgnoreCase)) > 0)
        {
            _saveConfig();
            SetToast("已取消置顶「" + p.Name + "」");
        }
    }

    private void MovePinnedPreset(ModPreset p, int delta)
    {
        var pinned = _config.PinnedPresetIds;
        if (pinned == null || p == null) return;
        int index = GetPinnedIndex(pinned, p.Id);
        int target = index + delta;
        if (index < 0 || target < 0 || target >= pinned.Count) return;
        (pinned[index], pinned[target]) = (pinned[target], pinned[index]);
        _saveConfig();
    }
    private List<string> GetPresetImages(ModPreset p)
    {
        var list = new List<string>(_previewCache.GetPreviewPaths(PresetPreviewKey(p.Id)));
        if (list.Count == 0 && !string.IsNullOrWhiteSpace(p.CoverImagePath) && File.Exists(p.CoverImagePath)) list.Add(p.CoverImagePath);
        return list;
    }

    private string BuildPresetBindingTooltip(ModPreset p)
    {
        var jobs = _indexService.Jobs;
        var parts = new List<string>();
        foreach (var g in p.BoundRoleGroups ?? new List<string>()) parts.Add("职能组：" + RoleGroupCn(g) + "（" + g + "）");
        foreach (var j in p.BoundJobIds ?? new List<uint>()) parts.Add("职业：" + (jobs != null ? jobs.GetJobName(j) : j.ToString()) + (jobs != null && !string.IsNullOrWhiteSpace(jobs.GetAbbreviation(j)) ? "（" + jobs.GetAbbreviation(j) + "）" : string.Empty));
        if (parts.Count == 0) return "尚未绑定职业 / 职能组（点击右键「绑定职业...」设置）";
        return "已绑定（单独职业优先于职能组）：\n· " + string.Join("\n· ", parts);
    }

    private void AddPresetBindingBadges(PosterSpec spec, ModPreset p, bool compactLimit = true)
    {
        var jobs = _indexService.Jobs;
        int roleCount = 0, jobCount = 0;
        foreach (var g in p.BoundRoleGroups ?? new List<string>())
        {
            if (string.IsNullOrWhiteSpace(g)) continue;
            roleCount++;
            if (spec.Badges.Count < 2)
                spec.Badges.Add((RoleGroupCn(g), UiTheme.WithAlpha(UiTheme.Primary, 0.92f), UiTheme.OnAccent));
        }
        var jobIds = p.BoundJobIds ?? new List<uint>();
        if (jobIds.Count > 0)
        {
            if (jobIds.Count <= 2 && !compactLimit)
            {
                foreach (var j in jobIds)
                    spec.Badges.Add(((jobs != null ? jobs.GetAbbreviation(j) : j.ToString()) + "·直绑", UiTheme.Emerald, UiTheme.OnAccent));
            }
            else if (jobIds.Count <= 2)
            {
                foreach (var j in jobIds)
                {
                    if (spec.Badges.Count >= 3) { jobCount++; continue; }
                    spec.Badges.Add(((jobs != null ? jobs.GetAbbreviation(j) : j.ToString()) + "·直绑", UiTheme.Emerald, UiTheme.OnAccent));
                }
            }
            else
            {
                spec.Badges.Add(("绑" + jobIds.Count + "职", UiTheme.Emerald, UiTheme.OnAccent));
            }
        }
    }

    private List<ModPreset> GetFilteredSortedPresets()
    {
        string key = $"{_indexService.DataRevision}|{_wardrobeSearch}|{_config.WardrobeSortMode}|{_wardrobeRandomPick}|{_config.Presets.Count}|{_config.PinnedPresetIds?.Count ?? 0}";
        if (string.Equals(_presetGalleryCacheKey, key, StringComparison.Ordinal))
            return _presetGalleryCache;

        var items = _config.Presets.Where(p => p != null && !string.IsNullOrWhiteSpace(p.Id) && PresetMatchesSearch(p)).ToList();
        items = SortPresetsForWardrobe(items);
        ApplyRandomFirst(items, p => p.Id, p => IsPresetPinned(p));
        _presetGalleryCache = items;
        _presetGalleryCacheKey = key;
        return items;
    }

    private void DrawPresetGallery()
    {
        var items = GetFilteredSortedPresets();

        // 「导入 Glamourer」紧凑入口：放在分类顶部操作行，空列表时也保留（方便首次导入、或搜索不到时直接导入）。
        using (UiTheme.PushPillButton(ButtonKind.Chip))
        {
            if (ImGui.Button("导入 Glamourer##openImportGlamourerBtn", new Vector2(0f, 26f))) _openImportGlamourerPopup = true;
        }
        if (ImGui.IsItemHovered()) ImGui.SetTooltip("从本机 Glamourer 设计导入为「我的搭配」套装（可搜索、单个或按当前筛选批量导入）");

        var activeGlamourerPreset = string.IsNullOrWhiteSpace(_presetService.ActivePresetId)
            ? null
            : _config.Presets.FirstOrDefault(x => x != null && string.Equals(x.Id, _presetService.ActivePresetId, StringComparison.OrdinalIgnoreCase) && _presetService.IsGlamourerImportedPreset(x));
        if (activeGlamourerPreset != null)
        {
            ImGui.SameLine(0f, 8f);
            using (UiTheme.PushPillButton(ButtonKind.Chip))
            {
                if (ImGui.Button("再次挑选 Mod##repickActiveGlamourerBtn", new Vector2(0f, 26f)))
                {
                    if (_presetService.BeginRepickGlamourerPreset(activeGlamourerPreset, out var fb))
                        _openGlamourerPickerPopup = true;
                    else
                        SetToast(fb);
                }
            }
            if (ImGui.IsItemHovered()) ImGui.SetTooltip($"选错了或想换一个？重新为当前穿戴的「{activeGlamourerPreset.Name}」挑选同编号 Mod");
        }

        if (_presetService.PendingGlamourerChoice is { AmbiguousSlots.Count: > 0 } pendingChoice)
        {
            ImGui.Dummy(new Vector2(1f, 4f));
            ImGui.PushStyleColor(ImGuiCol.ChildBg, UiTheme.WithAlpha(UiTheme.Amber, 0.14f));
            ImGui.BeginChild("##GlamourerAmbiguousBanner", new Vector2(ImGui.GetContentRegionAvail().X, 34f), true, ImGuiWindowFlags.NoScrollbar);
            try
            {
                ImGui.AlignTextToFramePadding();
                ImGui.TextColored(UiTheme.Amber, $"「{pendingChoice.PresetName}」有 {pendingChoice.AmbiguousSlots.Count} 个部位撞车多个 Mod，未盲目开启：");
                ImGui.SameLine(0f, 8f);
                using (UiTheme.PushButton(ButtonKind.Primary))
                {
                    if (ImGui.Button($"挑选并写入 ({pendingChoice.AmbiguousSlots.Count})##OpenGlamourerPicker", new Vector2(0f, 24f)))
                        _openGlamourerPickerPopup = true;
                }
                ImGui.SameLine(0f, 6f);
                using (UiTheme.PushPillButton(ButtonKind.Chip))
                {
                    if (ImGui.Button("忽略##DismissGlamourerPicker", new Vector2(0f, 24f)))
                        _presetService.DismissPendingGlamourerChoice();
                }
            }
            finally
            {
                ImGui.EndChild();
                ImGui.PopStyleColor();
            }
        }
        ImGui.Dummy(new Vector2(1f, 6f));

        if (items.Count == 0)
        {
            ImGui.Dummy(new Vector2(1f, 30f));
            ImGui.TextColored(UiTheme.TextMuted, _config.Presets.Count == 0 ? "还没有保存过穿搭。" : "没有匹配搜索条件的套装。");
            ImGui.TextDisabled("· 穿上喜欢的 Mod 后点右上角「＋ 保存穿搭」，可顺手绑定当前职业；");
            ImGui.TextDisabled("· 右键套装卡片可「绑定职业...」批量绑定职能组 / 单个职业，或应用到当前选中的他人 / 宠物。");
            ImGui.Dummy(new Vector2(1f, 10f));
            using (UiTheme.PushButton(ButtonKind.Primary))
            {
                if (ImGui.Button("＋ 保存当前穿搭", new Vector2(0f, 0f))) OpenSaveOutfitModal();
            }
            return;
        }

        const float gap = 14f;
        float availW = ImGui.GetContentRegionAvail().X;
        float availH = ImGui.GetContentRegionAvail().Y;
        ComputeGalleryLayout(availW, gap, out int cols, out float cardW, out float cardH);

        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, Vector2.Zero);
        ImGui.BeginChild("##PresetGallery", new Vector2(availW, MathF.Max(60f, availH)), false, ImGuiWindowFlags.None);
        try
        {
            Vector2 origin = ImGui.GetCursorScreenPos();
            origin.X += 4f; origin.Y += 4f;
            string? activeId = _presetService.ActivePresetId;
            int total = items.Count;
            int rows = (total + cols - 1) / cols;
            float rowPitch = cardH + gap;
            float scrollY = ImGui.GetScrollY();
            int firstRow = Math.Max(0, (int)MathF.Floor(scrollY / rowPitch) - 1);
            int lastRow = Math.Min(rows - 1, (int)MathF.Ceiling((scrollY + availH) / rowPitch) + 1);
            int startIdx = firstRow * cols;
            int endIdx = Math.Min(total - 1, (lastRow + 1) * cols - 1);

            for (int idx = startIdx; idx <= endIdx; idx++)
            {
                var p = items[idx];
                int r = idx / cols, c = idx % cols;
                Vector2 pos = new(origin.X + c * (cardW + gap), origin.Y + r * rowPitch);
                string key = PresetPreviewKey(p.Id);
                bool wearing = string.Equals(activeId, p.Id, StringComparison.OrdinalIgnoreCase);
                bool isRandomPick = _wardrobeRandomPick.Length > 0 && string.Equals(_wardrobeRandomPick, p.Id, StringComparison.OrdinalIgnoreCase);
                var images = GetPresetImages(p);
                string bindingTip = BuildPresetBindingTooltip(p);

                var spec = new PosterSpec
                {
                    IdKey = "preset_" + p.Id + "_" + idx,
                    PreviewKey = key,
                    Title = p.Name,
                    Subtitle = string.IsNullOrWhiteSpace(p.Note) ? p.CreatedAtUtc.ToLocalTime().ToString("yyyy-MM-dd") + " 保存" + (p.IncludeWeapon ? " · 含武器" : string.Empty) : p.Note,
                    Images = images,
                    ImageIndex = _cardImageIndex.TryGetValue(key, out var ii) ? ii : 0,
                    Selected = wearing || _wardrobeSelectedPresetId == p.Id,
                    Glow = wearing || isRandomPick,
                    Favorite = p.IsFavorite,
                    Focus = CardFocus.Top,
                    IdScope = "preset",
                    PlaceholderGlyph = "套",
                    Tip = "套装「" + p.Name + "」" + (string.IsNullOrWhiteSpace(p.Note) ? string.Empty : "\n" + p.Note) + "\n" + bindingTip + "\n单击一键换装 · 右键更多操作",
                };
                if (IsPresetPinned(p)) spec.Badges.Add(("置顶", UiTheme.WithAlpha(UiTheme.CardBg, 0.9f), UiTheme.Amber));
                if (wearing) spec.Badges.Add(("正在穿", UiTheme.Primary, UiTheme.OnAccent));
                if (isRandomPick) spec.Badges.Add(("🎲 随机", UiTheme.Cyan, new Vector4(0.04f, 0.1f, 0.13f, 1f)));
                if (p.IsFavorite) spec.Badges.Add(("★", UiTheme.WithAlpha(UiTheme.CardBg, 0.9f), UiTheme.Primary));
                AddPresetBindingBadges(spec, p);
                spec.Hover.Add(new HoverIcon("★", p.IsFavorite ? "取消收藏" : "收藏"));
                spec.Hover.Add(new HoverIcon("📷", "重拍封面（换装后自动抓拍全身封面）"));
                spec.Hover.Add(new HoverIcon("🗑", "删除这套搭配（不会删除 Mod 文件）"));

                var hit = DrawPosterCard(spec, pos, cardW, cardH);

                if (hit.HasFlag(PosterHit.Clicked)) ApplyPresetToSelf(p);
                if (hit.HasFlag(PosterHit.RightClicked))
                {
                    _ctxPresetId = p.Id;
                    ImGui.OpenPopup("PresetContextPopup##Wardrobe");
                }
                if (hit.HasFlag(PosterHit.Favorite)) TogglePresetFavoriteWithToast(p);
                if (hit.HasFlag(PosterHit.Photo)) RephotoPresetWithToast(p);
                if (hit.HasFlag(PosterHit.Delete)) RequestDeletePreset(p);
                HandlePosterCommon(hit, key, p.Name, p.CoverImagePath, Array.Empty<HoverIcon>(), "我的搭配");
            }

            if (ImGui.BeginPopup("PresetContextPopup##Wardrobe"))
            {
                try
                {
                    var ctxPreset = _config.Presets.FirstOrDefault(x => x != null && string.Equals(x.Id, _ctxPresetId, StringComparison.OrdinalIgnoreCase));
                    if (ctxPreset != null) DrawPresetContextMenu(ctxPreset);
                    else ImGui.CloseCurrentPopup();
                }
                finally
                {
                    ImGui.EndPopup();
                }
            }
            ImGui.SetCursorScreenPos(origin);
            ImGui.Dummy(new Vector2(1f, rows * rowPitch + 6f));
        }
        finally
        {
            ImGui.EndChild();
            ImGui.PopStyleVar();
        }
    }

    private void ApplyPresetToSelf(ModPreset p)
    {
        _wardrobeSelectedPresetId = p.Id;
        _wardrobeConflictWarning = string.Empty;
        _wardrobe.ClearTemporaryEquipmentKeepHair();
        bool ok = _presetService.ApplyPreset(p, out var fb);
        _wardrobePassiveIssue = ok ? _wardrobe.DiagnosePassiveIssuesForPreset(p) : null;
        SetToast(string.IsNullOrWhiteSpace(fb) ? (ok ? "已换上套装「" + p.Name + "」" : "换装失败") : fb, !ok);
    }

    private void TogglePresetFavoriteWithToast(ModPreset p)
    {
        _presetService.TogglePresetFavorite(p);
        _saveConfig();
        SetToast(p.IsFavorite ? "已收藏套装「" + p.Name + "」★" : "已取消收藏套装「" + p.Name + "」");
    }

    private void RephotoPresetWithToast(ModPreset p)
    {
        bool ok = _presetService.RephotoPreset(p, out var fb);
        _cardImageIndex[PresetPreviewKey(p.Id)] = 0;
        SetToast(string.IsNullOrWhiteSpace(fb) ? (ok ? "正在为「" + p.Name + "」重拍封面…" : "重拍失败") : fb, !ok);
    }

    private void RequestDeletePreset(ModPreset p)
    {
        _confirmDeleteKind = "preset";
        _confirmDeleteId = p.Id;
        _confirmDeleteLabel = p.Name;
        _openConfirmDeletePopup = true;
    }

    // 当前选中目标的类型 → 持久绑定里记录的 TargetKind（Player / Pet / Npc）。只用于显示标签与记录，实际匹配靠目标名。
    private static string TargetKindOf(IGameObject? obj)
    {
        try
        {
            if (obj == null) return "Npc";
            var kind = obj.ObjectKind;
            if (kind == ObjectKind.Pc) return "Player";
            if (kind == ObjectKind.Companion) return "Pet";
            if ((kind == ObjectKind.BattleNpc || kind == ObjectKind.EventNpc) && obj.SubKind == (byte)BattleNpcSubKind.Pet) return "Pet";
            return "Npc";
        }
        catch
        {
            return "Npc";
        }
    }

    private (int ObjectIndex, string Name, string Kind, bool Valid) GetSelectedTargetInfo()
    {
        try
        {
            var t = _targetManager?.Target;
            if (t == null) return (0, string.Empty, string.Empty, false);
            int idx = t.ObjectIndex;
            string name = string.Empty;
            try { name = t.Name?.ToString() ?? string.Empty; } catch { name = string.Empty; }
            if (idx <= 0) return (0, string.Empty, string.Empty, false);
            if (string.IsNullOrWhiteSpace(name)) name = "目标 #" + idx;
            return (idx, name, TargetKindOf(t), true);
        }
        catch
        {
            return (0, string.Empty, string.Empty, false);
        }
    }

    private void ApplyPresetToSelectedTarget(ModPreset p)
    {
        var t = GetSelectedTargetInfo();
        if (!t.Valid) { SetToast("当前没有选中的目标：请先在游戏里选中要换装的玩家 / 宠物 / NPC", true); return; }
        bool ok = _presetService.ApplyPresetToObject(p, t.ObjectIndex, out var fb);
        string msg = string.IsNullOrWhiteSpace(fb) ? (ok ? "已把「" + p.Name + "」应用到 " + t.Name + "（#" + t.ObjectIndex + "）" : "应用到目标失败") : fb;
        if (ok && msg.IndexOf(t.Name, StringComparison.Ordinal) < 0) msg = "已把「" + p.Name + "」应用到 " + t.Name + "（#" + t.ObjectIndex + "）：" + msg;
        SetToast(msg, !ok);
    }

    private void BindPresetToSelectedTarget(ModPreset p)
    {
        var t = GetSelectedTargetInfo();
        if (!t.Valid) { SetToast("当前没有选中的目标：请先在游戏里选中要绑定的玩家 / 宠物 / NPC", true); return; }
        bool ok = _wardrobe.AddOrUpdateTargetBinding(t.Name, t.Kind, p.Id, null, applyNow: true, out var fb);
        string msg = string.IsNullOrWhiteSpace(fb) ? (ok ? "已把「" + p.Name + "」设为「" + t.Name + "」的持久绑定并立即生效" : "设置持久绑定失败") : fb;
        SetToast(msg, !ok);
    }

    private void BindCardToSelectedTarget(CharacterCard card)
    {
        var t = GetSelectedTargetInfo();
        if (!t.Valid) { SetToast("当前没有选中的目标：请先在游戏里选中要绑定的玩家 / 宠物 / NPC", true); return; }
        bool ok = _wardrobe.AddOrUpdateTargetBinding(t.Name, t.Kind, null, card.Id, applyNow: true, out var fb);
        string msg = string.IsNullOrWhiteSpace(fb) ? (ok ? "已把角色卡「" + card.Name + "」设为「" + t.Name + "」的持久绑定并立即生效" : "设置持久绑定失败") : fb;
        SetToast(msg, !ok);
    }

    private void DrawPresetContextMenu(ModPreset p)
    {
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new Vector2(8f, 8f));
        ImGui.TextDisabled(FitText(ImGui.GetWindowDrawList(), "套装 · " + p.Name, 230f));
        ImGui.Separator();
        bool presetPinned = IsPresetPinned(p);
        if (ImGui.MenuItem(presetPinned ? "取消置顶##ctxPresetPin" : "📌 置顶到最前##ctxPresetPin"))
        {
            if (presetPinned) UnpinPreset(p); else PinPresetToFront(p);
        }
        if (presetPinned)
        {
            int pinIndex = GetPinnedIndex(_config.PinnedPresetIds, p.Id);
            int pinCount = _config.PinnedPresetIds?.Count ?? 0;
            if (ImGui.MenuItem("↑ 上移一位##ctxPresetPinUp", string.Empty, false, pinIndex > 0)) MovePinnedPreset(p, -1);
            if (ImGui.MenuItem("↓ 下移一位##ctxPresetPinDown", string.Empty, false, pinIndex >= 0 && pinIndex < pinCount - 1)) MovePinnedPreset(p, 1);
        }
        ImGui.Separator();
        if (ImGui.MenuItem("穿上这套##ctxPresetApply")) ApplyPresetToSelf(p);
        if (_presetService.IsGlamourerImportedPreset(p) && ImGui.MenuItem("重新挑选 Mod...##ctxPresetRepickGlamourer"))
        {
            if (_presetService.BeginRepickGlamourerPreset(p, out var fb))
                _openGlamourerPickerPopup = true;
            else
                SetToast(fb);
        }
        var t = GetSelectedTargetInfo();
        if (ImGui.MenuItem(t.Valid ? "应用到当前选中目标：" + t.Name + "（#" + t.ObjectIndex + "）##ctxPresetTarget" : "应用到当前选中目标（他人/宠物）##ctxPresetTarget", string.Empty, false, t.Valid))
            ApplyPresetToSelectedTarget(p);
        if (!t.Valid && ImGui.IsItemHovered()) ImGui.SetTooltip("当前没有选中的目标：先在游戏里选中要换装的玩家、宠物或 NPC");
        if (ImGui.MenuItem("📌 设为当前目标持久绑定（自动生效）##ctxPresetBindPersist", string.Empty, false, t.Valid))
            BindPresetToSelectedTarget(p);
        if (ImGui.IsItemHovered())
        {
            if (t.Valid) ImGui.SetTooltip("把「" + p.Name + "」绑定到当前选中目标「" + t.Name + "」（" + TargetKindLabel(t.Kind) + "）：立即应用一次，今后目标再进入视野或重新选中都会自动生效。\n已绑定同名目标时会更新为这套并重新启用。");
            else ImGui.SetTooltip("当前没有选中的目标：先在游戏里选中要绑定的玩家、宠物或 NPC");
        }
        ImGui.Separator();
        if (ImGui.MenuItem("绑定职业...##ctxPresetBind")) OpenBindJobsPopup(p);
        if (ImGui.MenuItem("编辑备注...##ctxPresetNote")) OpenPresetNotePopup(p);
        ImGui.Separator();
        if (ImGui.MenuItem("重拍封面##ctxPresetRephoto")) RephotoPresetWithToast(p);
        if (ImGui.MenuItem("从剪贴板粘贴封面##ctxPresetPaste"))
        {
            bool ok = _presetService.TryPastePresetCover(p, out var fb);
            _cardImageIndex[PresetPreviewKey(p.Id)] = 0;
            _previewCache.ClearMemoryCache();
            SetToast(string.IsNullOrWhiteSpace(fb) ? (ok ? "已从剪贴板粘贴套装封面" : "粘贴失败") : fb, !ok);
        }
        if (ImGui.MenuItem("设为默认主封面##ctxPresetPrimary"))
        {
            string cur = GetCardImagePath(PresetPreviewKey(p.Id), _cardImageIndex.TryGetValue(PresetPreviewKey(p.Id), out var pi) ? pi : 0, 0);
            if (cur.Length == 0) { SetToast("这套搭配还没有封面", true); }
            else
            {
                bool ok = _previewCache.PromotePreviewToPrimary(PresetPreviewKey(p.Id), cur, out var fb);
                _cardImageIndex[PresetPreviewKey(p.Id)] = 0;
                _previewCache.ClearMemoryCache();
                if (ok) { p.CoverImagePath = cur; _saveConfig(); }
                SetToast(string.IsNullOrWhiteSpace(fb) ? (ok ? "已设为默认主封面" : "设置失败") : fb, !ok);
            }
        }
        if (ImGui.MenuItem("删除 / 屏蔽当前封面##ctxPresetDeleteCover"))
        {
            string cur = GetCardImagePath(PresetPreviewKey(p.Id), _cardImageIndex.TryGetValue(PresetPreviewKey(p.Id), out var pd) ? pd : 0, 0);
            bool ok = _previewCache.DeleteOrHidePreview(PresetPreviewKey(p.Id), cur, out var fb);
            _cardImageIndex[PresetPreviewKey(p.Id)] = 0;
            _previewCache.ClearMemoryCache();
            if (ok) { var left = GetPresetImages(p); p.CoverImagePath = left.FirstOrDefault() ?? string.Empty; _saveConfig(); }
            SetToast(string.IsNullOrWhiteSpace(fb) ? (ok ? "已删除 / 屏蔽当前封面" : "删除封面失败") : fb, !ok);
        }
        ImGui.Separator();
        if (ImGui.MenuItem("重命名...##ctxPresetRename")) OpenRenamePresetPopup(p);
        if (ImGui.MenuItem(p.IsFavorite ? "★ 取消收藏##ctxPresetFav" : "☆ 收藏##ctxPresetFav")) TogglePresetFavoriteWithToast(p);
        string rk = PresetPreviewKey(p.Id);
        bool excluded = _config.RandomExcludedMods.Contains(rk);
        if (ImGui.MenuItem("🚫 不参与随机##ctxPresetRandomExclude", string.Empty, excluded))
        {
            if (excluded) _config.RandomExcludedMods.Remove(rk); else _config.RandomExcludedMods.Add(rk);
            _saveConfig();
            SetToast(excluded ? "已恢复「" + p.Name + "」参与随机" : "已把「" + p.Name + "」标为不参与随机");
        }
        ImGui.Separator();
        using (UiTheme.PushButton(ButtonKind.Danger))
        {
            if (ImGui.Button("删除这套搭配##ctxPresetDelete", new Vector2(220f, 0f))) RequestDeletePreset(p);
        }
        ImGui.PopStyleVar();
    }

    // ===================== OC 角色卡 =====================
    private string _wardrobeSelectedCardId = string.Empty;

    private List<string> GetCardImages(CharacterCard c)
    {
        var list = new List<string>(_previewCache.GetPreviewPaths(CardCoverKey(c.Id)));
        if (list.Count == 0 && !string.IsNullOrWhiteSpace(c.CoverImagePath) && File.Exists(c.CoverImagePath)) list.Add(c.CoverImagePath);
        return list;
    }

    private List<CharacterCard> GetFilteredCharacterCards(out int totalCount)
    {
        string key = $"{_indexService.DataRevision}|{_wardrobeSearch}|{_wardrobeRandomPick}|{_config.CharacterCards.Count}";
        if (string.Equals(_cardGalleryCacheKey, key, StringComparison.Ordinal))
        {
            totalCount = _cardGalleryTotalCount;
            return _cardGalleryCache;
        }

        var all = _config.CharacterCards.Where(c => c != null && !string.IsNullOrWhiteSpace(c.Id)).ToList();
        var items = all.Where(CharacterCardMatchesSearch).ToList();
        ApplyRandomFirst(items, c => c.Id);
        _cardGalleryTotalCount = all.Count;
        _cardGalleryCache = items;
        _cardGalleryCacheKey = key;
        totalCount = all.Count;
        return items;
    }

    private void DrawCharacterCardGallery()
    {
        var items = GetFilteredCharacterCards(out int allCount);

        // 顶部主按钮：+ 保存当前角色卡
        using (UiTheme.PushButton(ButtonKind.Primary))
        {
            if (ImGui.Button("＋ 保存当前角色卡##OpenSaveCardBtn", new Vector2(0f, 30f))) OpenSaveCardModal();
        }
        if (ImGui.IsItemHovered()) ImGui.SetTooltip("把当前角色的种族 / 捏脸 / 全部颜色保存为 OC 角色卡；\n可选同时保存当前发型，并自动抓拍封面。");
        ImGui.SameLine();
        ImGui.AlignTextToFramePadding();
        ImGui.TextDisabled("共 " + allCount + " 张角色卡 · 单击一秒变身（只换种族/捏脸/颜色，不动衣服和武器）");

        if (items.Count == 0)
        {
            ImGui.Dummy(new Vector2(1f, 18f));
            ImGui.TextColored(UiTheme.TextMuted, allCount == 0 ? "还没有保存过角色卡。" : "没有匹配搜索条件的角色卡。");
            ImGui.TextDisabled("· 点上方「＋ 保存当前角色卡」：起个 OC 名称、写点备注，可选同时保存当前发型；");
            ImGui.TextDisabled("· 之后点角色卡就能一秒变身，发型页的「★ 当前种族」胶囊也会自动跟着联动高亮。");
            return;
        }

        const float gap = 14f;
        float availW = ImGui.GetContentRegionAvail().X;
        float availH = MathF.Max(80f, ImGui.GetContentRegionAvail().Y - 8f);
        ComputeGalleryLayout(availW, gap, out int cols, out float cardW, out float cardH);

        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, Vector2.Zero);
        ImGui.BeginChild("##CharacterCardGallery", new Vector2(availW, availH), false, ImGuiWindowFlags.None);
        try
        {
            Vector2 origin = ImGui.GetCursorScreenPos();
            origin.X += 4f; origin.Y += 4f;
            string? cardActiveId = _config.ActiveCharacterCardId;
            int total = items.Count;
            int rows = (total + cols - 1) / cols;
            float rowPitch = cardH + gap;
            float scrollY = ImGui.GetScrollY();
            int firstRow = Math.Max(0, (int)MathF.Floor(scrollY / rowPitch) - 1);
            int lastRow = Math.Min(rows - 1, (int)MathF.Ceiling((scrollY + availH) / rowPitch) + 1);
            int startIdx = firstRow * cols;
            int endIdx = Math.Min(total - 1, (lastRow + 1) * cols - 1);

            for (int idx = startIdx; idx <= endIdx; idx++)
            {
                var card = items[idx];
                int r = idx / cols, c = idx % cols;
                Vector2 pos = new(origin.X + c * (cardW + gap), origin.Y + r * rowPitch);
                string key = CardCoverKey(card.Id);
                bool isRandomPick = _wardrobeRandomPick.Length > 0 && string.Equals(_wardrobeRandomPick, card.Id, StringComparison.OrdinalIgnoreCase);
                bool active = string.Equals(cardActiveId, card.Id, StringComparison.OrdinalIgnoreCase) || string.Equals(_wardrobeSelectedCardId, card.Id, StringComparison.OrdinalIgnoreCase);
                var images = GetCardImages(card);
                string raceName = string.IsNullOrWhiteSpace(card.RaceDisplayName) ? RaceCatalog.GetRaceDisplayName(card.RaceCode) : card.RaceDisplayName;

                var spec = new PosterSpec
                {
                    IdKey = "card_" + card.Id + "_" + idx,
                    PreviewKey = key,
                    Title = card.Name,
                    Subtitle = string.IsNullOrWhiteSpace(card.Note) ? raceName + (card.IncludeHair ? " · 含发型" : " · 保留发型") : card.Note,
                    Images = images,
                    ImageIndex = _cardImageIndex.TryGetValue(key, out var ii) ? ii : 0,
                    Selected = active,
                    Glow = active || isRandomPick,
                    Favorite = card.IsFavorite,
                    Focus = CardFocus.Top,
                    IdScope = "card",
                    PlaceholderGlyph = "OC",
                    Tip = "OC 角色卡「" + card.Name + "」\n种族：" + raceName + " · " + (card.IncludeHair ? "包含发型" : "不包含发型") + (string.IsNullOrWhiteSpace(card.CustomizePlusProfileId) ? string.Empty : "\nCustomize+ 身材：" + (string.IsNullOrWhiteSpace(card.CustomizePlusProfileName) ? card.CustomizePlusProfileId : card.CustomizePlusProfileName)) + (string.IsNullOrWhiteSpace(card.Note) ? string.Empty : "\n" + card.Note) + "\n单击一秒变身 · 右键更多操作",
                };
                spec.Badges.Add((raceName, UiTheme.WithAlpha(UiTheme.Primary, 0.92f), UiTheme.OnAccent));
                if (card.IncludeHair) spec.Badges.Add(("含发型", UiTheme.WithAlpha(UiTheme.CardBg, 0.9f), UiTheme.Text));
                if (!string.IsNullOrWhiteSpace(card.CustomizePlusProfileId)) spec.Badges.Add(("C+ 身材", UiTheme.Cyan, new Vector4(0.04f, 0.1f, 0.13f, 1f)));
                if (isRandomPick) spec.Badges.Add(("🎲 随机", UiTheme.Cyan, new Vector4(0.04f, 0.1f, 0.13f, 1f)));
                if (card.IsFavorite) spec.Badges.Add(("★", UiTheme.WithAlpha(UiTheme.CardBg, 0.9f), UiTheme.Primary));
                spec.Hover.Add(new HoverIcon("★", card.IsFavorite ? "取消收藏" : "收藏这张角色卡"));
                spec.Hover.Add(new HoverIcon("📷", "重拍封面（抓拍当前画面）"));
                spec.Hover.Add(new HoverIcon("🗑", "删除这张角色卡（不改动角色当前外观）"));

                var hit = DrawPosterCard(spec, pos, cardW, cardH);

                if (hit.HasFlag(PosterHit.Clicked)) ApplyCharacterCardToSelf(card);
                if (hit.HasFlag(PosterHit.RightClicked))
                {
                    _ctxCardId = card.Id;
                    ImGui.OpenPopup("CardContextPopup##Wardrobe");
                }
                if (hit.HasFlag(PosterHit.Favorite))
                {
                    card.IsFavorite = !card.IsFavorite;
                    _saveConfig();
                    SetToast(card.IsFavorite ? "已收藏角色卡「" + card.Name + "」★" : "已取消收藏角色卡「" + card.Name + "」");
                }
                if (hit.HasFlag(PosterHit.Photo)) CaptureCharacterCardCover(card);
                if (hit.HasFlag(PosterHit.Delete)) RequestDeleteCharacterCard(card);
                HandlePosterCommon(hit, key, card.Name, card.CoverImagePath, Array.Empty<HoverIcon>(), "角色卡");
            }

            if (ImGui.BeginPopup("CardContextPopup##Wardrobe"))
            {
                try
                {
                    var ctxCard = _config.CharacterCards.FirstOrDefault(x => x != null && string.Equals(x.Id, _ctxCardId, StringComparison.OrdinalIgnoreCase));
                    if (ctxCard != null) DrawCardContextMenu(ctxCard);
                    else ImGui.CloseCurrentPopup();
                }
                finally
                {
                    ImGui.EndPopup();
                }
            }
            ImGui.SetCursorScreenPos(origin);
            ImGui.Dummy(new Vector2(1f, rows * rowPitch + 6f));
        }
        finally
        {
            ImGui.EndChild();
            ImGui.PopStyleVar();
        }
    }

    private bool ApplyCharacterCardToSelf(CharacterCard card)
    {
        _wardrobeSelectedCardId = card.Id;
        _wardrobeConflictWarning = string.Empty;
        _wardrobePassiveIssue = null;
        bool ok = _wardrobe.ApplyCharacterCard(card, 0, out var fb);
        if (ok)
        {
            _config.ActiveCharacterCardId = card.Id;
            // 联动：发型页「★ 当前种族」跟随角色卡种族高亮
            if (!string.IsNullOrWhiteSpace(card.RaceCode))
            {
                _wardrobeRaceOverride = RaceCatalog.NormalizeRaceCode(card.RaceCode);
                if (_wardrobeCategory != "发型") _wardrobeRaceFilter = string.Empty;
                else
                {
                    // 若当前已选了别的种族筛选，跟随切到新种族（若该种族有发型则只显示它，否则回全部）
                    string norm = _wardrobeRaceOverride;
                    bool anyHair = GetModsInCategory("发型", false).Any(m => HairSupportsRace(m, norm));
                    _wardrobeRaceFilter = anyHair ? norm : string.Empty;
                }
            }
            _saveConfig();
            RefreshWardrobeContext();
        }
        string msg = string.IsNullOrWhiteSpace(fb) ? (ok ? "已变身为 OC「" + card.Name + "」（只换种族/捏脸/颜色，不动衣服与武器）" : "变身失败") : fb;
        SetToast(msg, !ok);
        return ok;
    }

    private void ApplyCharacterCardToSelectedTarget(CharacterCard card)
    {
        var t = GetSelectedTargetInfo();
        if (!t.Valid) { SetToast("当前没有选中的目标：请先在游戏里选中要变身的玩家 / 宠物 / NPC", true); return; }
        bool ok = _wardrobe.ApplyCharacterCard(card, t.ObjectIndex, out var fb);
        string msg = string.IsNullOrWhiteSpace(fb) ? (ok ? "已把角色卡「" + card.Name + "」应用到 " + t.Name + "（#" + t.ObjectIndex + "）" : "应用到目标失败") : fb;
        if (ok && msg.IndexOf(t.Name, StringComparison.Ordinal) < 0) msg = "已把角色卡「" + card.Name + "」应用到 " + t.Name + "（#" + t.ObjectIndex + "）：" + msg;
        SetToast(msg, !ok);
    }

    private void CaptureCharacterCardCover(CharacterCard card)
    {
        string key = CardCoverKey(card.Id);
        ScheduleCleanManualCapture(key, string.Empty, "角色卡「" + card.Name + "」", saved =>
        {
            var paths = _previewCache.GetPreviewPaths(key);
            if (!string.IsNullOrWhiteSpace(saved)) card.CoverImagePath = saved!;
            else if (paths.Count > 0) card.CoverImagePath = paths[0];
            _saveConfig();
        });
    }

    private void PasteCharacterCardCover(CharacterCard card)
    {
        string key = CardCoverKey(card.Id);
        bool ok = _previewCache.TryPasteFromClipboard(key, out var msg);
        _cardImageIndex[key] = 0;
        _previewCache.ClearMemoryCache();
        if (ok)
        {
            var paths = _previewCache.GetPreviewPaths(key);
            if (paths.Count > 0) { card.CoverImagePath = paths[0]; _saveConfig(); }
        }
        SetToast(string.IsNullOrWhiteSpace(msg) ? (ok ? "已从剪贴板为角色卡粘贴封面" : "粘贴失败：剪贴板里没有可用的图片") : msg, !ok);
    }

    private void RequestDeleteCharacterCard(CharacterCard card)
    {
        _confirmDeleteKind = "card";
        _confirmDeleteId = card.Id;
        _confirmDeleteLabel = card.Name;
        _openConfirmDeletePopup = true;
    }

    private void DrawCardContextMenu(CharacterCard card)
    {
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new Vector2(8f, 8f));
        ImGui.TextDisabled(FitText(ImGui.GetWindowDrawList(), "角色卡 · " + card.Name, 230f));
        ImGui.Separator();
        if (ImGui.MenuItem("变身为这个 OC##ctxCardApply")) ApplyCharacterCardToSelf(card);
        var t = GetSelectedTargetInfo();
        if (ImGui.MenuItem(t.Valid ? "应用到当前选中目标：" + t.Name + "（#" + t.ObjectIndex + "）##ctxCardTarget" : "应用到当前选中目标（他人/宠物）##ctxCardTarget", string.Empty, false, t.Valid))
            ApplyCharacterCardToSelectedTarget(card);
        if (!t.Valid && ImGui.IsItemHovered()) ImGui.SetTooltip("当前没有选中的目标：先在游戏里选中要变身的玩家、宠物或 NPC");
        if (ImGui.MenuItem("📌 设为当前目标持久绑定（自动生效）##ctxCardBindPersist", string.Empty, false, t.Valid))
            BindCardToSelectedTarget(card);
        if (ImGui.IsItemHovered())
        {
            if (t.Valid) ImGui.SetTooltip("把角色卡「" + card.Name + "」绑定到当前选中目标「" + t.Name + "」（" + TargetKindLabel(t.Kind) + "）：立即应用一次，今后目标再进入视野或重新选中都会自动生效。\n已绑定同名目标时会更新为这张角色卡并重新启用。");
            else ImGui.SetTooltip("当前没有选中的目标：先在游戏里选中要绑定的玩家、宠物或 NPC");
        }
        if (ImGui.BeginMenu("Customize+ 身材绑定##ctxCardCPlusMenu"))
        {
            if (_customizePlus?.IsAvailable == true)
            {
                var profiles = _customizePlus.GetProfiles();
                Guid.TryParse(card.CustomizePlusProfileId, out var boundCPlusId);
                if (profiles.Count == 0) ImGui.MenuItem("没有可用的 Customize+ 预设", string.Empty, false, false);
                for (int i = 0; i < profiles.Count; i++)
                {
                    var profile = profiles[i];
                    bool selected = boundCPlusId != Guid.Empty && boundCPlusId == profile.Id;
                    if (ImGui.MenuItem(profile.Name + (profile.IsEnabled ? "（启用中）" : string.Empty) + "##ctxCardCPlus_" + i, string.Empty, selected))
                    {
                        card.CustomizePlusProfileId = profile.Id.ToString("D");
                        card.CustomizePlusProfileName = profile.Name;
                        _saveConfig();
                        SetToast("已将角色卡「" + card.Name + "」绑定到 Customize+ 身材「" + profile.Name + "」");
                    }
                }
                if (!string.IsNullOrWhiteSpace(card.CustomizePlusProfileId))
                {
                    ImGui.Separator();
                    if (ImGui.MenuItem("解绑 Customize+ 身材##ctxCardCPlusUnbind"))
                    {
                        card.CustomizePlusProfileId = string.Empty;
                        card.CustomizePlusProfileName = string.Empty;
                        _saveConfig();
                        SetToast("已解绑角色卡「" + card.Name + "」的 Customize+ 身材（不变更当前已生效身材）");
                    }
                }
            }
            else ImGui.MenuItem("Customize+ 未启用", string.Empty, false, false);
            ImGui.EndMenu();
        }
        ImGui.Separator();
        if (ImGui.MenuItem("编辑备注...##ctxCardNote")) OpenCardNotePopup(card);
        if (ImGui.MenuItem("重拍封面（抓拍当前画面）##ctxCardRephoto")) CaptureCharacterCardCover(card);
        if (ImGui.MenuItem("从剪贴板贴图##ctxCardPaste")) PasteCharacterCardCover(card);
        if (ImGui.MenuItem("查看大图##ctxCardZoom"))
        {
            string cur = GetCardImagePath(CardCoverKey(card.Id), _cardImageIndex.TryGetValue(CardCoverKey(card.Id), out var ci) ? ci : 0, 0);
            if (!string.IsNullOrEmpty(cur)) _lightboxImagePath = cur; else SetToast("这张角色卡还没有封面", true);
        }
        if (ImGui.MenuItem("设为默认主封面##ctxCardPrimary"))
        {
            string cur = GetCardImagePath(CardCoverKey(card.Id), _cardImageIndex.TryGetValue(CardCoverKey(card.Id), out var pi) ? pi : 0, 0);
            if (cur.Length == 0) SetToast("这张角色卡还没有封面", true);
            else
            {
                bool ok = _previewCache.PromotePreviewToPrimary(CardCoverKey(card.Id), cur, out var fb);
                _cardImageIndex[CardCoverKey(card.Id)] = 0;
                _previewCache.ClearMemoryCache();
                if (ok) { card.CoverImagePath = cur; _saveConfig(); }
                SetToast(string.IsNullOrWhiteSpace(fb) ? (ok ? "已设为默认主封面" : "设置失败") : fb, !ok);
            }
        }
        if (ImGui.MenuItem("删除 / 屏蔽当前封面##ctxCardDeleteCover"))
        {
            string cur = GetCardImagePath(CardCoverKey(card.Id), _cardImageIndex.TryGetValue(CardCoverKey(card.Id), out var di) ? di : 0, 0);
            bool ok = _previewCache.DeleteOrHidePreview(CardCoverKey(card.Id), cur, out var fb);
            _cardImageIndex[CardCoverKey(card.Id)] = 0;
            _previewCache.ClearMemoryCache();
            if (ok) { card.CoverImagePath = string.Empty; _saveConfig(); }
            SetToast(string.IsNullOrWhiteSpace(fb) ? (ok ? "已删除 / 屏蔽当前封面" : "删除封面失败") : fb, !ok);
        }
        ImGui.Separator();
        string rk = CardCoverKey(card.Id);
        bool excluded = _config.RandomExcludedMods.Contains(rk);
        if (ImGui.MenuItem("🚫 不参与随机##ctxCardRandomExclude", string.Empty, excluded))
        {
            if (excluded) _config.RandomExcludedMods.Remove(rk); else _config.RandomExcludedMods.Add(rk);
            _saveConfig();
            SetToast(excluded ? "已恢复「" + card.Name + "」参与随机" : "已把「" + card.Name + "」标为不参与随机");
        }
        ImGui.Separator();
        using (UiTheme.PushButton(ButtonKind.Danger))
        {
            if (ImGui.Button("删除这张角色卡##ctxCardDelete", new Vector2(220f, 0f))) RequestDeleteCharacterCard(card);
        }
        ImGui.PopStyleVar();
    }

    // ===================== 散件卡片 · 体型小标记 =====================
    // 只在明确的单系底模上落一枚极简小标记，优先显示细分（如 Bibo+ / YAB / TitanFirm），
    // 没有细分就退回家族名；Unknown / Universal 不显示，保持画报卡片干净。
    private static void AddModBodyBadge(PosterSpec spec, ModEntry mod)
    {
        if (spec == null || mod == null) return;
        string family = (mod.BodyFamily ?? string.Empty).Trim();
        bool explicitSingleFamily =
            string.Equals(family, "Bibo", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(family, "TRE", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(family, "Gen3", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(family, "TBSE", StringComparison.OrdinalIgnoreCase);
        if (!explicitSingleFamily) return;

        string subType = (mod.BodySubType ?? string.Empty).Trim();
        string label = subType.Length > 0 ? subType : family;
        if (label.Length == 0) return;

        spec.Badges.Add((label, UiTheme.WithAlpha(UiTheme.CardBg, 0.88f), UiTheme.TextMuted));
    }
}
