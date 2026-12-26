using System;
using System.Collections.Generic;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Game.Character;
using FFXIVClientStructs.FFXIV.Client.System.Input;
using FFXIVClientStructs.FFXIV.Client.UI;
using FFXIVClientStructs.FFXIV.Client.UI.Misc;

namespace ModAtlas.Services;

/// <summary>
/// Stage 3：基于与当前 Dalamud 同版本的 FFXIVClientStructs 实现的安全自动切职业 / 拔刀 / 隐藏 HUD 辅助。
/// 所有原生指针访问都做空指针与异常保护：任何失败只会返回 false / 跳过，不会让游戏或插件崩溃。
/// </summary>
public sealed class GearsetSwitcherService : IDisposable
{
    private readonly IObjectTable _objectTable;
    private readonly ICondition _condition;
    private readonly IPluginLog _log;
    private readonly object _gate = new();

    private bool _hudHiddenByMe;
    private bool _disposed;

    public GearsetSwitcherService(IObjectTable objectTable, ICondition condition, IPluginLog log)
    {
        _objectTable = objectTable ?? throw new ArgumentNullException(nameof(objectTable));
        _condition = condition ?? throw new ArgumentNullException(nameof(condition));
        _log = log;
    }

    /// <summary>当前玩家职业 RowId（不在游戏内/读不到时返回 0）。</summary>
    public uint CurrentJobId
    {
        get
        {
            try { return _objectTable.LocalPlayer?.ClassJob.RowId ?? 0u; }
            catch { return 0u; }
        }
    }

    /// <summary>职业中文名（未知职业回退为 "职业 #id"）。</summary>
    public static string GetJobName(uint jobId)
    {
        JobNames.TryGetValue(jobId, out var name);
        return name ?? $"职业 {jobId}";
    }

    private static readonly Dictionary<uint, string> JobNames = new()
    {
        [1] = "剑术师", [2] = "格斗家", [3] = "斧术师", [4] = "枪术师", [5] = "弓箭手", [6] = "幻术师", [7] = "咒术师",
        [8] = "刻木匠", [9] = "锻铁匠", [10] = "铸甲匠", [11] = "雕金匠", [12] = "制革匠", [13] = "裁衣匠", [14] = "炼金术士", [15] = "烹调师",
        [16] = "采矿工", [17] = "园艺工", [18] = "捕鱼人",
        [19] = "骑士", [20] = "武僧", [21] = "战士", [22] = "龙骑士", [23] = "吟游诗人", [24] = "白魔法师", [25] = "黑魔法师",
        [26] = "秘术师", [27] = "召唤师", [28] = "学者", [29] = "双剑师", [30] = "忍者", [31] = "机工士", [32] = "暗黑骑士",
        [33] = "占星术士", [34] = "武士", [35] = "赤魔法师", [36] = "青魔法师", [37] = "绝枪战士", [38] = "舞者",
        [39] = "钐镰客", [40] = "贤者", [41] = "蝰蛇剑士", [42] = "绘灵法师",
    };

    /// <summary>
    /// 遍历 RaptureGearsetModule 的套装条目，查找第一个有效且 ClassJob == jobId 的套装。
    /// </summary>
    public bool HasGearsetForJob(uint jobId)
    {
        if (jobId == 0) return false;
        unsafe
        {
            try
            {
                var module = RaptureGearsetModule.Instance();
                if (module == null) return false;
                return FindEntryForJob(module, jobId) != null;
            }
            catch (Exception ex)
            {
                _log?.Debug($"[Mixwell] HasGearsetForJob({jobId}) 异常: {ex.Message}");
                return false;
            }
        }
    }

    private static unsafe RaptureGearsetModule.GearsetEntry* FindEntryForJob(RaptureGearsetModule* module, uint jobId)
    {
        try
        {
            var entries = module->Entries;
            for (int i = 0; i < entries.Length; i++)
            {
                fixed (RaptureGearsetModule.GearsetEntry* p = &entries[i])
                {
                    if (p == null) continue;
                    if ((p->Flags & RaptureGearsetModule.GearsetFlag.Exists) == 0) continue;
                    if (p->ClassJob != jobId) continue;
                    if (!module->IsValidGearset(p->Id)) continue;
                    return p;
                }
            }
        }
        catch
        {
            // ignore
        }
        return null;
    }

    /// <summary>玩家当前是否处于不可切职/不可操作的状态（战斗、死亡、坐骑、过场、施法、采集制作、跳跃等）。</summary>
    public bool IsBusyForGearChange()
    {
        try
        {
            if (_condition.Any(
                    ConditionFlag.InCombat, ConditionFlag.Unconscious, ConditionFlag.Mounted, ConditionFlag.RidingPillion,
                    ConditionFlag.BetweenAreas, ConditionFlag.BetweenAreas51, ConditionFlag.WatchingCutscene,
                    ConditionFlag.OccupiedInCutSceneEvent, ConditionFlag.Jumping, ConditionFlag.Casting,
                    ConditionFlag.Gathering, ConditionFlag.Fishing, ConditionFlag.ExecutingCraftingAction,
                    ConditionFlag.ExecutingGatheringAction, ConditionFlag.OccupiedSummoningBell,
                    ConditionFlag.OccupiedInEvent, ConditionFlag.OccupiedInQuestEvent))
                return true;
        }
        catch
        {
            // 读不到条件时保守认为可切（后续 Idle 检查 + 3s 超时兜底）
        }
        return false;
    }

    /// <summary>
    /// 尝试用套装切换到目标职业。
    /// 不可切（战斗中/过场/坐骑等）或找不到套装时安全返回 false，并给出可直接展示的 feedback。
    /// 返回 true 仅表示「套装切换请求已提交」，调用方应以 LocalPlayer.ClassJob.RowId 实际变化为准。
    /// </summary>
    public bool TrySwitchToJob(uint jobId, out string feedback)
    {
        feedback = string.Empty;
        if (_disposed) { feedback = "切换服务已释放"; return false; }
        if (jobId == 0) { feedback = "目标职业无效"; return false; }

        var jobName = GetJobName(jobId);
        var current = CurrentJobId;
        if (current != 0 && current == jobId)
        {
            feedback = $"当前已是【{jobName}】";
            return true;
        }
        if (current == 0)
        {
            feedback = "未读取到当前角色，无法切换职业";
            return false;
        }
        if (IsBusyForGearChange())
        {
            feedback = "当前状态无法切换职业（战斗/过场/坐骑等），已安全跳过";
            return false;
        }

        unsafe
        {
            try
            {
                var module = RaptureGearsetModule.Instance();
                if (module == null) { feedback = "套装模块未就绪"; return false; }
                var entry = FindEntryForJob(module, jobId);
                if (entry == null) { feedback = $"未找到【{jobName}】的装备套装"; return false; }
                int rc = module->EquipGearset(entry->Id, 0);
                if (rc == 0)
                {
                    feedback = $"切换到【{jobName}】失败（游戏拒绝切换）";
                    return false;
                }
                feedback = $"正在切换到【{jobName}】…";
                return true;
            }
            catch (Exception ex)
            {
                feedback = $"切换职业异常：{ex.Message}";
                _log?.Debug($"[Mixwell] TrySwitchToJob({jobId}) 异常: {ex}");
                return false;
            }
        }
    }

    /// <summary>玩家当前是否已拔出武器。</summary>
    public bool IsWeaponDrawn
    {
        get
        {
            unsafe
            {
                try
                {
                    var player = _objectTable.LocalPlayer;
                    if (player == null || player.Address == IntPtr.Zero) return false;
                    var character = (Character*)player.Address;
                    return character != null && character->IsWeaponDrawn;
                }
                catch { return false; }
            }
        }
    }

    /// <summary>
    /// 触发一次拔刀按键（默认 Z = FFXIV 默认拔刀键，可在设置里改）。
    /// 游戏状态不允许（战斗/过场/坐骑/读图等）或已经在拔刀状态时安全跳过并返回 false。
    /// </summary>
    public bool TriggerDrawWeapon(string? configuredKey = null)
    {
        if (_disposed) return false;
        try
        {
            if (IsWeaponDrawn) return true;
            if (IsBusyForGearChange()) return false;
            if (CurrentJobId == 0) return false;

            var key = MapKey(configuredKey);
            if (key == null) return false;

            unsafe
            {
                var mgr = InputDeviceManager.Instance();
                if (mgr == null || mgr->KeyboardDevice == null) return false;
                mgr->KeyboardDevice->SendKey(key.Value);
                return true;
            }
        }
        catch (Exception ex)
        {
            _log?.Debug($"[Mixwell] TriggerDrawWeapon 异常: {ex.Message}");
            return false;
        }
    }

    /// <summary>把配置里的按键名映射为 SeVirtualKey（支持 A-Z / 0-9 / Tab / F1~F12）。</summary>
    public static SeVirtualKey? MapKey(string? configured)
    {
        if (!TryValidateDrawWeaponKey(configured, out _, out var vk))
            return null;
        return vk;
    }

    /// <summary>校验武器连拍拔刀按键是否有效（支持 A-Z / 0-9 / Tab / F1~F12）。</summary>
    public static bool TryValidateDrawWeaponKey(string? configured, out string normalized, out SeVirtualKey vk)
    {
        var s = (configured ?? string.Empty).Trim();
        if (s.Length == 0)
        {
            normalized = "Z";
            vk = (SeVirtualKey)(int)'Z';
            return true;
        }

        if (s.Equals("Tab", StringComparison.OrdinalIgnoreCase))
        {
            normalized = "Tab";
            vk = SeVirtualKey.TAB;
            return true;
        }

        if (s.Length == 1)
        {
            char c = char.ToUpperInvariant(s[0]);
            if ((c >= 'A' && c <= 'Z') || (c >= '0' && c <= '9'))
            {
                normalized = c.ToString();
                vk = (SeVirtualKey)(int)c;
                return true;
            }
        }

        if ((s[0] == 'F' || s[0] == 'f') && int.TryParse(s[1..], out int fNum) && fNum >= 1 && fNum <= 12)
        {
            normalized = "F" + fNum;
            vk = (SeVirtualKey)((int)SeVirtualKey.F1 + (fNum - 1));
            return true;
        }

        normalized = s;
        vk = default;
        return false;
    }

    /// <summary>把配置里的按键规范化（非法时回退 Z）。</summary>
    public static string NormalizeKey(string? configured)
        => TryValidateDrawWeaponKey(configured, out var normalized, out _) ? normalized : "Z";

    /// <summary>当前游戏 HUD 是否处于显示状态（读不到时返回 false）。</summary>
    public bool IsHudVisible
    {
        get
        {
            unsafe
            {
                try
                {
                    var mgr = RaptureAtkUnitManager.Instance();
                    if (mgr == null) return false;
                    return mgr->AtkUnitManager.IsUiFlagsSet(UiFlags.Hud);
                }
                catch { return false; }
            }
        }
    }

    /// <summary>
    /// 抓拍前调用：若配置开启、HUD 当前可见且尚未被本服务隐藏，则隐藏 HUD 并标记「由我隐藏」。
    /// 返回 true 表示现在 HUD 已被本服务隐藏（需要成对调用 RestoreHud）。
    /// </summary>
    public bool EnsureHudHidden()
    {
        if (_disposed) return false;
        lock (_gate)
        {
            try
            {
                unsafe
                {
                    var mgr = RaptureAtkUnitManager.Instance();
                    if (mgr == null) return false;
                    if (mgr->AtkUnitManager.IsUiFlagsSet(UiFlags.Hud))
                    {
                        // IsUiFlagsSet(UiFlags.Hud) == true 表示 HUD 已被隐藏（可能是玩家自己隐藏的）：不抢占、不标记。
                        return false;
                    }
                    mgr->AtkUnitManager.ToggleUi(UiFlags.Hud, true, false, false);
                    _hudHiddenByMe = true;
                    _log?.Information("[Mixwell] 抓拍前已自动隐藏游戏 HUD (UiFlags.Hud=true)");
                    return true;
                }
            }
            catch (Exception ex)
            {
                _log?.Debug($"[Mixwell] EnsureHudHidden 异常: {ex.Message}");
                return false;
            }
        }
    }

    /// <summary>
    /// 成对恢复：只有确实是本服务把 HUD 藏起来时才恢复显示。可在任何线程/任何阶段重复调用（幂等）。
    /// </summary>
    public void RestoreHud()
    {
        lock (_gate)
        {
            if (!_hudHiddenByMe) return;
            try
            {
                unsafe
                {
                    var mgr = RaptureAtkUnitManager.Instance();
                    // 原生管理器暂不可用（例如读图/登录中）时保留标记，下次 RestoreHud/Dispose 再补一次恢复。
                    if (mgr == null) return;
                    if (mgr->AtkUnitManager.IsUiFlagsSet(UiFlags.Hud))
                        mgr->AtkUnitManager.ToggleUi(UiFlags.Hud, false, false, false);
                    _hudHiddenByMe = false;
                    _log?.Information("[Mixwell] 抓拍结束已恢复游戏 HUD");
                }
            }
            catch (Exception ex)
            {
                _log?.Debug($"[Mixwell] RestoreHud 异常: {ex.Message}");
            }
        }
    }

    public bool IsHudHiddenByMe
    {
        get { lock (_gate) return _hudHiddenByMe; }
    }

    public void Dispose()
    {
        if (_disposed) return;
        try { RestoreHud(); } catch { }
        _disposed = true;
    }
}
