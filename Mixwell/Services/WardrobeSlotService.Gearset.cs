using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using Dalamud.Game.ClientState.Objects.Enums;
using Dalamud.Game.ClientState.Objects.Types;
using Dalamud.Plugin.Services;
using ModAtlas.Core.Interfaces;
using ModAtlas.Core.Models;

namespace ModAtlas.Services;

public sealed partial class WardrobeSlotService
{
    // ===================== 目标持久绑定自动守护 =====================

    private static string BuildTargetBindingKey(TargetAppearanceBinding binding)
        => $"{binding.Id ?? string.Empty}|{binding.BoundPresetId ?? string.Empty}|{binding.BoundCardId ?? string.Empty}";

    private void ForgetAppliedTargetBinding(string? bindingId)
    {
        if (string.IsNullOrEmpty(bindingId) || _appliedTargetBindingKeys.Count == 0) return;
        var prefix = bindingId + "|";
        foreach (var entityId in _appliedTargetBindingKeys.Where(kv => kv.Value != null && kv.Value.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)).Select(kv => kv.Key).ToList())
            _appliedTargetBindingKeys.Remove(entityId);
    }

    private static string ReadTargetObjectName(IGameObject obj)
    {
        try { return obj.Name?.TextValue?.Trim() ?? string.Empty; }
        catch { return string.Empty; }
    }

    private static bool IsTargetObjectValid(IGameObject obj)
    {
        try { return obj.IsValid(); }
        catch { return false; }
    }

    /// <summary>
    /// 轻量守护：仅当存在已启用绑定时，最多每 1.5 秒遍历一次对象表（跳过索引 0 本地玩家）。
    /// 以 EntityId 记录 BindingId|BoundPresetId|BoundCardId，同一目标在视野内只应用一次；离开视野后清理，重新出现时再次生效。
    /// </summary>
    private void TickTargetBindings()
    {
        if (_objectTable == null) return;
        if (!_appearance.IsAvailable) return;
        var bindings = _config.TargetBindings;
        if (bindings == null || !bindings.Any(b => b != null && b.Enabled)) return;
        var now = DateTime.UtcNow;
        if (_lastTargetBindingScanUtc.HasValue && (now - _lastTargetBindingScanUtc.Value).TotalMilliseconds < TargetBindingScanIntervalMs) return;
        _lastTargetBindingScanUtc = now;

        int length;
        try { length = _objectTable.Length; }
        catch { return; }

        var visibleEntityIds = new HashSet<ulong>();
        for (int i = 1; i < length; i++)
        {
            IGameObject? obj;
            try { obj = _objectTable[i]; }
            catch { continue; }
            if (obj == null || obj.ObjectIndex == 0) continue;
            if (!IsTargetObjectValid(obj)) continue;
            var entityId = obj.EntityId;
            visibleEntityIds.Add(entityId);

            var name = ReadTargetObjectName(obj);
            if (name.Length == 0) continue;

            TargetAppearanceBinding? matched = null;
            foreach (var b in bindings)
            {
                if (b == null || !b.Enabled) continue;
                var targetName = (b.TargetName ?? string.Empty).Trim();
                if (targetName.Length == 0) continue;
                if (string.Equals(targetName, name, StringComparison.OrdinalIgnoreCase)) { matched = b; break; }
            }
            if (matched == null) continue;

            var key = BuildTargetBindingKey(matched);
            if (_appliedTargetBindingKeys.TryGetValue(entityId, out var appliedKey) && string.Equals(appliedKey, key, StringComparison.Ordinal))
                continue; // 同一目标在视野内只应用一次，绝不反复刷 Glamourer IPC

            var objectIndex = obj.ObjectIndex;
            ApplyTargetBindingToObject(matched, objectIndex, out var detail);
            // 无论本次成功与否都记下指纹：目标留在视野内时不重试刷屏；离开再出现或绑定变更后才再次应用。
            _appliedTargetBindingKeys[entityId] = key;
            _log.Information($"[Mixwell] [目标绑定] 自动守护 entity={entityId} object={objectIndex} binding={matched.Id} detail=[{detail}]");
        }

        // 对象离开视野（或失效）后清理记录：下次重新出现时自动再次生效。
        if (_appliedTargetBindingKeys.Count > 0)
        {
            foreach (var entityId in _appliedTargetBindingKeys.Keys.Where(id => !visibleEntityIds.Contains(id)).ToList())
                _appliedTargetBindingKeys.Remove(entityId);
        }
    }

    /// <summary>按目标名新增或覆盖持久绑定；applyNow=true 时立即对当前视野内的同名目标尝试应用一次。</summary>
    public bool AddOrUpdateTargetBinding(string targetName, string targetKind, string? presetId, string? cardId, bool applyNow, out string feedback)
    {
        _config.TargetBindings ??= new List<TargetAppearanceBinding>();
        var name = (targetName ?? string.Empty).Trim();
        if (name.Length == 0) { feedback = "目标名字不能为空。"; return false; }
        var preset = string.IsNullOrWhiteSpace(presetId) ? null : presetId.Trim();
        var card = string.IsNullOrWhiteSpace(cardId) ? null : cardId.Trim();
        if (preset == null && card == null) { feedback = $"请为「{name}」至少绑定一套搭配或一张角色卡。"; return false; }

        var existing = _config.TargetBindings.FirstOrDefault(b => b != null && string.Equals((b.TargetName ?? string.Empty).Trim(), name, StringComparison.OrdinalIgnoreCase));
        bool created = existing == null;
        var binding = existing ?? new TargetAppearanceBinding { Id = Guid.NewGuid().ToString("N"), TargetName = name };
        binding.TargetName = name;
        binding.TargetKind = string.IsNullOrWhiteSpace(targetKind) ? "Player" : targetKind.Trim();
        if (preset != null) binding.BoundPresetId = preset;
        if (card != null) binding.BoundCardId = card;
        binding.Enabled = true;
        if (created) _config.TargetBindings.Add(binding);
        _saveConfig();
        // 绑定内容变化后清掉旧的应用指纹：视野内的目标会按新绑定重新应用一次。
        ForgetAppliedTargetBinding(binding.Id);
        _log.Information($"[Mixwell] [目标绑定] {(created ? "新增" : "更新")} binding={binding.Id} target={binding.TargetName} kind={binding.TargetKind} preset={binding.BoundPresetId ?? "-"} card={binding.BoundCardId ?? "-"}");

        feedback = $"已{(created ? "新增" : "更新")}目标「{binding.TargetName}」的持久绑定。";
        if (!applyNow) return true;
        var ok = ReapplyTargetBindingNow(binding, out var applyFeedback);
        if (!string.IsNullOrWhiteSpace(applyFeedback)) feedback += applyFeedback;
        return ok;
    }

    /// <summary>删除指定 Id 的持久绑定；已经应用到目标身上的外观不会回滚。</summary>
    public bool RemoveTargetBinding(string id)
    {
        if (string.IsNullOrWhiteSpace(id)) return false;
        _config.TargetBindings ??= new List<TargetAppearanceBinding>();
        var key = id.Trim();
        var binding = _config.TargetBindings.FirstOrDefault(b => b != null && string.Equals(b.Id, key, StringComparison.OrdinalIgnoreCase));
        if (binding == null) return false;
        _config.TargetBindings.Remove(binding);
        ForgetAppliedTargetBinding(binding.Id);
        _saveConfig();
        _log.Information($"[Mixwell] [目标绑定] 移除 binding={binding.Id} target={binding.TargetName}");
        return true;
    }

    /// <summary>启用/停用指定持久绑定；停用会清掉应用指纹，重新启用后视野内目标会再次自动生效。</summary>
    public bool ToggleTargetBinding(string id, bool enabled)
    {
        if (string.IsNullOrWhiteSpace(id)) return false;
        _config.TargetBindings ??= new List<TargetAppearanceBinding>();
        var key = id.Trim();
        var binding = _config.TargetBindings.FirstOrDefault(b => b != null && string.Equals(b.Id, key, StringComparison.OrdinalIgnoreCase));
        if (binding == null) return false;
        if (binding.Enabled == enabled) return true;
        binding.Enabled = enabled;
        ForgetAppliedTargetBinding(binding.Id);
        _saveConfig();
        _log.Information($"[Mixwell] [目标绑定] {(enabled ? "启用" : "停用")} binding={binding.Id} target={binding.TargetName}");
        return true;
    }

    /// <summary>立即对当前视野内名字匹配的所有对象应用一次绑定（先角色卡 Customize，再套装外观）。</summary>
    public bool ReapplyTargetBindingNow(TargetAppearanceBinding binding, out string feedback)
    {
        if (binding == null) { feedback = "找不到要应用的目标绑定。"; return false; }
        var name = (binding.TargetName ?? string.Empty).Trim();
        if (name.Length == 0) { feedback = "目标绑定没有填写目标名字。"; return false; }
        if (string.IsNullOrWhiteSpace(binding.BoundPresetId) && string.IsNullOrWhiteSpace(binding.BoundCardId))
        { feedback = $"目标「{name}」还没有绑定搭配或角色卡。"; return false; }
        if (_objectTable == null) { feedback = "对象列表不可用，无法立即应用目标绑定。"; return false; }

        var matched = new List<(int ObjectIndex, ulong EntityId)>();
        int length;
        try { length = _objectTable.Length; }
        catch { feedback = "读取对象列表失败，无法立即应用目标绑定。"; return false; }
        for (int i = 1; i < length; i++)
        {
            try
            {
                var obj = _objectTable[i];
                if (obj == null || obj.ObjectIndex == 0) continue;
                if (!IsTargetObjectValid(obj)) continue;
                if (!string.Equals(ReadTargetObjectName(obj), name, StringComparison.OrdinalIgnoreCase)) continue;
                matched.Add((obj.ObjectIndex, obj.EntityId));
            }
            catch { continue; }
        }
        if (matched.Count == 0)
        {
            feedback = $"当前视野没有找到「{name}」，进入视野后会自动应用。";
            return false;
        }

        var key = BuildTargetBindingKey(binding);
        var details = new List<string>();
        int succeeded = 0;
        foreach (var (objectIndex, entityId) in matched)
        {
            var ok = ApplyTargetBindingToObject(binding, objectIndex, out var detail);
            if (ok) { _appliedTargetBindingKeys[entityId] = key; succeeded++; }
            details.Add(detail);
        }
        feedback = matched.Count == 1
            ? details[0]
            : (succeeded == matched.Count ? $"已对 {matched.Count} 个匹配目标应用绑定：" : $"已对 {matched.Count} 个匹配目标尝试应用绑定，成功 {succeeded} 个：") + string.Join(" ", details);
        return succeeded == matched.Count;
    }

    /// <summary>把一条绑定的两部分按顺序应用到指定目标：先 BoundCardId 的 Customize，再 BoundPresetId 的套装外观。</summary>
    private bool ApplyTargetBindingToObject(TargetAppearanceBinding binding, int objectIndex, out string feedback)
    {
        var targetName = string.IsNullOrWhiteSpace(binding.TargetName) ? $"目标 #{objectIndex}" : binding.TargetName.Trim();
        var applied = new List<string>();
        var failed = new List<string>();
        bool attempted = false;
        try
        {
            // 先应用角色卡 Customize（含/不含发型由角色卡自身决定）；不经过 ApplyCharacterCard，避免改写本机玩家的 ActiveCharacterCardId 与反复保存配置。
            var cardId = binding.BoundCardId?.Trim();
            if (!string.IsNullOrEmpty(cardId))
            {
                attempted = true;
                var card = _config.CharacterCards?.FirstOrDefault(c => c != null && string.Equals(c.Id, cardId, StringComparison.OrdinalIgnoreCase));
                if (card == null) failed.Add($"角色卡「{cardId}」不存在");
                else if (string.IsNullOrWhiteSpace(card.CustomizeJson)) failed.Add($"角色卡「{card.Name}」没有 Customize 数据");
                else if (!_appearance.IsAvailable) failed.Add("Glamourer 未连接，角色卡未应用");
                else
                {
                    var ok = _appearance.ApplyCustomizeJson(card.CustomizeJson, card.IncludeHair, objectIndex);
                    if (ok) applied.Add($"角色卡「{card.Name}」"); else failed.Add($"角色卡「{card.Name}」应用失败");
                    _log.Information($"[Mixwell] [目标绑定] card binding={binding.Id} card={card.Id} object={objectIndex} ok={ok}");
                }
            }

            // 再应用套装外观（Glamourer 快照，只作用于目标 objectIndex）。
            var presetId = binding.BoundPresetId?.Trim();
            if (!string.IsNullOrEmpty(presetId))
            {
                attempted = true;
                var preset = _config.Presets?.FirstOrDefault(p => p != null && string.Equals(p.Id, presetId, StringComparison.OrdinalIgnoreCase));
                if (preset == null) failed.Add($"搭配「{presetId}」不存在");
                else if (ApplyPresetToObject(preset, objectIndex, out var presetFeedback)) applied.Add($"搭配「{preset.Name}」");
                else failed.Add($"搭配「{preset.Name}」应用失败" + (string.IsNullOrWhiteSpace(presetFeedback) ? string.Empty : $"（{presetFeedback}）"));
            }
        }
        catch (Exception ex)
        {
            failed.Add("异常：" + ex.Message);
            _log.Warning($"[Mixwell] [目标绑定] 应用异常 binding={binding.Id} object={objectIndex}: {ex.Message}");
        }

        if (!attempted) { feedback = $"目标「{targetName}」还没有绑定搭配或角色卡，未应用。"; return false; }
        if (failed.Count == 0)
        {
            feedback = $"已向「{targetName}」（#{objectIndex}）应用：{string.Join(" + ", applied)}。";
            return true;
        }
        var parts = new List<string>();
        if (applied.Count > 0) parts.Add("成功：" + string.Join(" + ", applied));
        parts.Add("未成功：" + string.Join("；", failed));
        feedback = $"向「{targetName}」（#{objectIndex}）应用绑定时出现问题（{string.Join("；", parts)}）。";
        return false;
    }

    // ===================== 两层职业套装绑定 / 武器 =====================

    /// <summary>严格 单独绑定(BoundJobIds) > 职能组(BoundRoleGroups) > 全职业("All")；同级取配置顺序第一套。</summary>
    public ModPreset? ResolvePresetForJob(uint jobId)
    {
        if (jobId == 0) return null;
        var presets = _config.Presets ?? new List<ModPreset>();
        foreach (var preset in presets)
            if (preset?.BoundJobIds != null && preset.BoundJobIds.Contains(jobId)) return preset;
        var role = _indexService.Jobs?.GetRoleGroup(jobId);
        if (!string.IsNullOrWhiteSpace(role) && !string.Equals(role, JobCatalog.UnknownRoleGroup, StringComparison.OrdinalIgnoreCase))
        {
            foreach (var preset in presets)
                if (preset?.BoundRoleGroups != null && preset.BoundRoleGroups.Any(g => string.Equals(g, role, StringComparison.OrdinalIgnoreCase))) return preset;
        }
        foreach (var preset in presets)
            if (preset?.BoundRoleGroups != null && preset.BoundRoleGroups.Any(g => string.Equals(g, JobCatalog.AllRoleGroup, StringComparison.OrdinalIgnoreCase))) return preset;
        return null;
    }

    public bool BindWeaponToJob(uint jobId, string modDir, out string feedback)
    {
        if (jobId == 0) { feedback = "无效的职业 ID。"; return false; }
        var jobs = _indexService.Jobs;
        if (jobs != null && !jobs.IsValidJob(jobId)) { feedback = $"职业 ID {jobId} 不在当前 33 个有效职业目录中。"; return false; }
        if (string.IsNullOrWhiteSpace(modDir)) { feedback = "请选择一个武器 Mod 再绑定。"; return false; }
        var key = modDir.Trim();
        ModEntry? found = null;
        foreach (var entry in _indexService.GetAllEntriesSnapshot())
        {
            if (string.Equals(entry.DirectoryName, key, StringComparison.OrdinalIgnoreCase) || string.Equals(entry.FullPath, key, StringComparison.OrdinalIgnoreCase)) { found = entry; break; }
        }
        if (found == null) { feedback = $"找不到 Mod「{key}」，请先刷新图库索引。"; return false; }

        _config.JobWeaponBindings ??= new Dictionary<uint, string>();
        _config.JobWeaponBindings[jobId] = found.DirectoryName;
        _saveConfig();
        var jobName = jobs?.GetJobName(jobId) ?? jobId.ToString();
        var display = string.IsNullOrWhiteSpace(found.DisplayName) ? found.DirectoryName : found.DisplayName;
        feedback = $"已将武器「{display}」绑定到 {jobName}。";
        _log.Information($"[Mixwell] [衣橱散件] BindWeaponToJob job={jobId} mod={found.DirectoryName}");
        return true;
    }

    public bool BindWeaponToJob(uint jobId, string modDir) => BindWeaponToJob(jobId, modDir, out _);

    public bool UnbindWeaponForJob(uint jobId, out string feedback)
    {
        _config.JobWeaponBindings ??= new Dictionary<uint, string>();
        if (!_config.JobWeaponBindings.Remove(jobId)) { feedback = $"职业 ID {jobId} 当前没有绑定武器。"; return false; }
        _saveConfig();
        var jobName = _indexService.Jobs?.GetJobName(jobId) ?? jobId.ToString();
        feedback = $"已解除 {jobName} 的武器绑定（不影响已挂载的外观）。";
        _log.Information($"[Mixwell] [衣橱散件] UnbindWeaponForJob job={jobId}");
        return true;
    }

    public bool UnbindWeaponForJob(uint jobId) => UnbindWeaponForJob(jobId, out _);

    /// <summary>取当前职业绑定的武器 Mod 并叠加到 Weapon 临时槽位；切职业自动换装与 UI 都走这里。</summary>
    public bool ApplyBoundWeaponForJob(uint jobId, out string feedback)
    {
        _config.JobWeaponBindings ??= new Dictionary<uint, string>();
        if (!_config.JobWeaponBindings.TryGetValue(jobId, out var dir) || string.IsNullOrWhiteSpace(dir)) { feedback = "当前职业没有绑定武器。"; return false; }
        ModEntry? mod = null;
        foreach (var entry in _indexService.GetAllEntriesSnapshot())
            if (string.Equals(entry.DirectoryName, dir, StringComparison.OrdinalIgnoreCase)) { mod = entry; break; }
        if (mod == null) { feedback = $"当前职业绑定的武器 Mod「{dir}」已不在图库索引中。"; return false; }
        bool previous = _preserveFreshPresetReapply;
        _preserveFreshPresetReapply = true;
        bool ok;
        string applyFeedback;
        string? conflict;
        try { ok = ApplyModInScope(mod, WardrobeApplyScope.Weapon, null, out applyFeedback, out conflict); }
        finally { _preserveFreshPresetReapply = previous; }
        feedback = applyFeedback + (conflict != null ? " 注意：" + conflict : string.Empty);
        return ok;
    }

    // ===================== OC 角色卡 / 预设套用到目标 =====================

    public CharacterCard? SaveCurrentCharacterCard(string name, string? note, out string feedback)
        => SaveCurrentCharacterCard(name, note, true, null, out feedback);

    public CharacterCard? SaveCurrentCharacterCard(string name, string? note, bool includeHair, out string feedback)
        => SaveCurrentCharacterCard(name, note, includeHair, null, out feedback);

    /// <summary>保存当前角色的 Customize（肤色/瞳色/发色/唇色/妆色等）为 OC 角色卡；不改动原外观。</summary>
    public CharacterCard? SaveCurrentCharacterCard(string name, string? note, bool includeHair, string? coverImagePath, out string feedback, string? customizePlusProfileId = null, string? customizePlusProfileName = null)
    {
        name = (name ?? string.Empty).Trim();
        if (name.Length == 0) { feedback = "请先给这张角色卡起个名字。"; return null; }
        if (name.Length > 40) name = name[..40];
        if (!_appearance.IsAvailable) { feedback = "Glamourer 未连接，无法读取当前角色外观。"; return null; }
        var customize = _appearance.CaptureCustomizeJson(0);
        if (string.IsNullOrWhiteSpace(customize)) { feedback = "没能读取当前角色的 Customize，请确认已登录角色。"; return null; }

        string raceCode;
        string raceName;
        if (RaceCatalog.TryGetRaceCodeFromCustomizeJson(customize, out var parsed) && RaceCatalog.TryGetRaceName(parsed, out raceName))
        {
            raceCode = RaceCatalog.NormalizeRaceCode(parsed);
        }
        else
        {
            var fallbackCode = RaceCatalog.GetCurrentRaceCode(_objectTable);
            if (!string.IsNullOrWhiteSpace(fallbackCode) && fallbackCode != RaceCatalog.UnknownRaceName && RaceCatalog.TryGetRaceName(fallbackCode, out raceName))
                raceCode = RaceCatalog.NormalizeRaceCode(fallbackCode);
            else
            {
                raceCode = string.Empty;
                raceName = RaceCatalog.UnknownRaceName;
            }
        }

        var card = new CharacterCard
        {
            Id = Guid.NewGuid().ToString("N"),
            Name = name,
            Note = (note ?? string.Empty).Trim(),
            RaceCode = raceCode,
            RaceDisplayName = raceName,
            CustomizeJson = customize,
            IncludeHair = includeHair,
            CoverImagePath = string.IsNullOrWhiteSpace(coverImagePath) ? string.Empty : coverImagePath.Trim(),
            IsFavorite = false,
            CreatedAtUtc = DateTime.UtcNow,
            CustomizePlusProfileId = (customizePlusProfileId ?? string.Empty).Trim(),
            CustomizePlusProfileName = (customizePlusProfileName ?? string.Empty).Trim(),
        };
        _config.CharacterCards ??= new List<CharacterCard>();
        _config.CharacterCards.Insert(0, card);
        _saveConfig();
        feedback = $"已保存 OC 角色卡「{card.Name}」（{card.RaceDisplayName}）。";
        _log.Information($"[Mixwell] [衣橱散件] SaveCurrentCharacterCard id={card.Id} race={card.RaceCode} includeHair={includeHair}");
        return card;
    }

    /// <summary>仅在应用到自身时联动绑定身材；只关闭 ModAtlas 自己启用的旧预设，不误伤用户手动/其他插件的身材。</summary>
    private string ApplyBoundCustomizeProfile(CharacterCard card)
    {
        if (string.IsNullOrWhiteSpace(card.CustomizePlusProfileId))
        {
            if (!_modAtlasEnabledCustomizeProfileId.HasValue) return string.Empty;
            if (_customizePlus?.IsAvailable != true)
                return " Customize+ 未启用，上一张角色卡的 Customize+ 身材未关闭。";
            if (!_customizePlus.TryDisableProfile(_modAtlasEnabledCustomizeProfileId.Value))
                return " 上一张角色卡的 Customize+ 身材未能关闭，请手动检查。";
            _modAtlasEnabledCustomizeProfileId = null;
            return " 已关闭上一张角色卡的 Customize+ 身材。";
        }
        if (_customizePlus?.IsAvailable != true) return " Customize+ 未启用，身材未切换。";
        if (!Guid.TryParse(card.CustomizePlusProfileId.Trim(), out var newId) || newId == Guid.Empty)
            return " 绑定的 Customize+ 身材 ID 无效，未切换身材。";

        var previous = _modAtlasEnabledCustomizeProfileId;
        if (previous.HasValue && previous.Value != newId)
        {
            if (!_customizePlus.TryDisableProfile(previous.Value))
                return " 上一个 Customize+ 身材未能关闭，为避免叠加未启用新身材。";
            _modAtlasEnabledCustomizeProfileId = null;
        }
        if (!_customizePlus.TryEnableProfile(newId))
        {
            if (previous.HasValue && previous.Value != newId) _modAtlasEnabledCustomizeProfileId = null;
            return " Customize+ 身材预设启用失败。";
        }
        _modAtlasEnabledCustomizeProfileId = newId;
        var name = string.IsNullOrWhiteSpace(card.CustomizePlusProfileName) ? newId.ToString("D") : card.CustomizePlusProfileName;
        return $" 已联动 Customize+ 身材「{name}」。";
    }

    public bool ApplyCharacterCard(CharacterCard card, int objectIndex, out string feedback)
    {
        if (card == null || string.IsNullOrWhiteSpace(card.Id)) { feedback = "找不到这张角色卡。"; return false; }
        if (string.IsNullOrWhiteSpace(card.CustomizeJson)) { feedback = "这张旧角色卡没有 Customize 数据，无法应用。"; return false; }
        if (objectIndex < 0) { feedback = "无效的目标对象索引。"; return false; }
        if (!_appearance.IsAvailable) { feedback = "Glamourer 未连接，无法应用角色卡。"; return false; }
        var ok = _appearance.ApplyCustomizeJson(card.CustomizeJson, card.IncludeHair, objectIndex);
        if (!ok) { feedback = $"应用 OC 角色卡「{card.Name}」失败，详见日志。"; return false; }
        if (objectIndex == 0)
        {
            _config.ActiveCharacterCardId = card.Id;
            _saveConfig();
        }
        var cplusNote = objectIndex == 0 ? ApplyBoundCustomizeProfile(card) : string.Empty;
        feedback = objectIndex == 0
            ? $"已应用 OC 角色卡「{card.Name}」" + (card.IncludeHair ? "（含发型）。" : "（保留当前发型）。") + cplusNote
            : $"已把 OC 角色卡「{card.Name}」应用到目标 #{objectIndex}。";
        _log.Information($"[Mixwell] [衣橱散件] ApplyCharacterCard id={card.Id} object={objectIndex} includeHair={card.IncludeHair}");
        return true;
    }

    public bool ApplyCharacterCard(CharacterCard card, out string feedback) => ApplyCharacterCard(card, 0, out feedback);

    public bool DeleteCharacterCard(CharacterCard card, out string feedback) => DeleteCharacterCard(card?.Id ?? string.Empty, out feedback);

    public bool DeleteCharacterCard(string cardId, out string feedback)
    {
        _config.CharacterCards ??= new List<CharacterCard>();
        var found = _config.CharacterCards.FirstOrDefault(c => string.Equals(c.Id, cardId, StringComparison.OrdinalIgnoreCase));
        if (found == null) { feedback = "找不到要删除的角色卡。"; return false; }
        _config.CharacterCards.Remove(found);
        if (string.Equals(_config.ActiveCharacterCardId, found.Id, StringComparison.OrdinalIgnoreCase)) _config.ActiveCharacterCardId = string.Empty;
        _saveConfig();
        feedback = $"已删除 OC 角色卡「{found.Name}」，当前角色外观未改动。";
        return true;
    }

    /// <summary>把整套搭配的 Glamourer 外观快照应用到指定目标（ObjectIndex=0 时等同整套一键换装）。</summary>
    public bool ApplyPresetToObject(ModPreset preset, int objectIndex, out string feedback)
    {
        if (preset == null || string.IsNullOrWhiteSpace(preset.Id)) { feedback = "找不到这套搭配。"; return false; }
        if (objectIndex < 0) { feedback = "无效的目标对象索引。"; return false; }
        if (objectIndex == 0 && _presetService != null) return _presetService.ApplyPreset(preset, out feedback);
        if (string.IsNullOrWhiteSpace(preset.GlamourerStateBase64)) { feedback = "这套旧记录没有完整外观快照，无法应用到目标。"; return false; }
        if (!_appearance.IsAvailable) { feedback = "Glamourer 未连接，无法把搭配外观应用到目标。"; return false; }
        var ok = _appearance.ApplyPlayerStateBase64Partial(preset.GlamourerStateBase64, preset.IncludeWeapon, objectIndex);
        feedback = ok
            ? $"已把「{preset.Name}」的外观应用到目标 #{objectIndex}" + (preset.IncludeWeapon ? "（含武器）。" : "（保留目标当前武器）。")
            : $"把「{preset.Name}」应用到目标 #{objectIndex} 失败，详见日志。";
        _log.Information($"[Mixwell] [衣橱散件] ApplyPresetToObject preset={preset.Id} object={objectIndex} includeWeapon={preset.IncludeWeapon} ok={ok}");
        return ok;
    }

    /// <summary>被动身体/空调排查结果（用于试穿或切预设后暖黄提示与一键修复）。</summary>
}
