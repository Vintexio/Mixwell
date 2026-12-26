using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Threading;
using Dalamud.Plugin;
using Dalamud.Plugin.Services;
using Luna;
using Penumbra.Api.Enums;
using Penumbra.Api.IpcSubscribers;

namespace ModAtlas.Modules.DynamicPriority;

public sealed class PriorityChangeRecord
{
    public DateTime Timestamp { get; init; }
    public Guid CollectionId { get; init; }
    public string CollectionName { get; init; } = string.Empty;
    public string ModDirectory { get; init; } = string.Empty;
    public string ModDisplayName { get; init; } = string.Empty;
    public string ModPath { get; init; } = string.Empty;
    public int OldPriority { get; init; }
    public int NewPriority { get; init; }
    public string Reason { get; init; } = string.Empty;
    public List<string> ConflictingModNames { get; init; } = [];
}

public sealed class DynamicPriorityService : IDisposable
{
    private readonly IDalamudPluginInterface _pi;
    private readonly DynamicPriorityConfig _config;
    private readonly IPluginLog _log;
    private readonly IChatGui _chat;
    private readonly IFramework _framework;
    private readonly Action _saveConfig;
    private readonly Func<bool>? _shouldSuppress;
    private readonly Func<string, bool>? _isBaseBodyMod;

    private readonly ApiVersion _apiVersion;
    private readonly GetCollections _getCollections;
    private readonly GetCollection _getCollection;
    private readonly GetModList _getModList;
    private readonly GetModPath _getModPath;
    private readonly GetChangedItems _getChangedItems;
    private readonly GetCurrentModSettings _getCurrentModSettings;
    private readonly GetAllModSettings _getAllModSettings;
    private readonly TrySetModPriority _trySetModPriority;
    private readonly TrySetMod _trySetMod;

    private readonly EventSubscriber<ModSettingChange, Guid, string, bool> _modSettingChanged;
    private readonly EventSubscriber _penumbraInitialized;
    private readonly EventSubscriber _penumbraDisposed;

    private readonly object _historyLock = new();
    private readonly List<PriorityChangeRecord> _history = [];
    private const int MaxHistoryCount = 60;

    private bool _isAdjusting;
    private bool _disposed;
    private readonly ConcurrentQueue<PendingChange> _pendingChanges = new();

    // Penumbra 的变更通知可能比触发它的 IPC 调用晚一点到达。暂停状态结束后再吸收一个很短的收尾窗口，
    // 防止 ModAtlas 自己还原/清理时产生的尾部通知在下一帧被误当成玩家刚做的操作。
    private const int SuppressionSettleMs = 250;
    private long _suppressUntilUtcTicks;

    private readonly record struct PendingChange(ModSettingChange ChangeType, Guid CollectionId, string ModDir);

    public bool IsPenumbraAvailable { get; private set; }
    public (int Breaking, int Features) PenumbraApiVer { get; private set; }
    public string LastStatusMessage { get; private set; } = "初始化中...";

    public DynamicPriorityService(
        IDalamudPluginInterface pi,
        DynamicPriorityConfig config,
        IPluginLog log,
        IChatGui chat,
        IFramework framework,
        Action saveConfig,
        Func<bool>? shouldSuppress = null,
        Func<string, bool>? isBaseBodyMod = null)
    {
        _pi = pi;
        _config = config;
        _log = log;
        _chat = chat;
        _framework = framework;
        _saveConfig = saveConfig;
        _shouldSuppress = shouldSuppress;
        _isBaseBodyMod = isBaseBodyMod;

        _apiVersion = new ApiVersion(pi);
        _getCollections = new GetCollections(pi);
        _getCollection = new GetCollection(pi);
        _getModList = new GetModList(pi);
        _getModPath = new GetModPath(pi);
        _getChangedItems = new GetChangedItems(pi);
        _getCurrentModSettings = new GetCurrentModSettings(pi);
        _getAllModSettings = new GetAllModSettings(pi);
        _trySetModPriority = new TrySetModPriority(pi);
        _trySetMod = new TrySetMod(pi);

        _modSettingChanged = ModSettingChanged.Subscriber(pi, OnModSettingChanged);
        _penumbraInitialized = Initialized.Subscriber(pi, RefreshPenumbraStatus);
        _penumbraDisposed = Disposed.Subscriber(pi, OnPenumbraDisposed);

        // 用主循环队列处理 Penumbra 通知：一来统一切回框架线程，二来在 ModAtlas 试穿/换装结束时
        // 能按当时的状态再次判定让路，不会把临时优先级误当成玩家刚启用的服装。
        _framework.Update += OnFrameworkUpdate;
        RefreshPenumbraStatus();
    }

    /// <summary>供面板保存当前自动提权设置；与 ModAtlas 主配置共用同一次落盘。</summary>
    public void SaveConfig() => _saveConfig();

    /// <summary>ModAtlas 正在临时调整 Penumbra 时，自动提权让路。</summary>
    public bool IsSuppressed => _shouldSuppress?.Invoke() == true;

    /// <summary>
    /// 暂停谓词成立时刷新收尾窗口的时间戳；窗口内到达的唤醒通知一律丢弃，
    /// 避免恢复瞬间把 ModAtlas 的还原动作再提权一次。
    /// </summary>
    private bool YieldsToAutomation()
    {
        var now = DateTime.UtcNow;
        if (_shouldSuppress?.Invoke() == true)
        {
            Volatile.Write(ref _suppressUntilUtcTicks, now.AddMilliseconds(SuppressionSettleMs).Ticks);
            return true;
        }
        return now.Ticks < Volatile.Read(ref _suppressUntilUtcTicks);
    }

    private void OnFrameworkUpdate(IFramework framework)
    {
        if (_disposed)
            return;
        if (YieldsToAutomation())
        {
            _pendingChanges.Clear();
            return;
        }

        while (_pendingChanges.TryDequeue(out var pending))
        {
            if (_disposed)
                return;
            if (!_config.Enabled || _isAdjusting || string.IsNullOrEmpty(pending.ModDir))
                continue;
            if (YieldsToAutomation())
            {
                // 试穿/换装可能在队列出队的瞬间开始；剩余通知全部作废，包括这次刚取出的那条。
                _pendingChanges.Clear();
                return;
            }

            var shouldHandle = pending.ChangeType switch
            {
                ModSettingChange.EnableState => _config.TriggerOnEnable,
                ModSettingChange.Setting => _config.TriggerOnOptionChange,
                _ => false,
            };
            if (!shouldHandle)
                continue;

            try
            {
                if (!IsPenumbraAvailable)
                {
                    RefreshPenumbraStatus();
                    if (!IsPenumbraAvailable)
                        continue;
                }

                ProcessModActivation(pending.CollectionId, pending.ModDir, pending.ChangeType);
            }
            catch (Exception ex)
            {
                _log.Error(ex, "Dynamic priority adjustment failed for mod {ModDir}", pending.ModDir);
            }
        }
    }

    public void RefreshPenumbraStatus()
    {
        try
        {
            var ver = _apiVersion.Invoke();
            PenumbraApiVer = ver;
            IsPenumbraAvailable = ver.Breaking >= 5;
            LastStatusMessage = IsPenumbraAvailable
                ? $"已连接 Penumbra API v{ver.Breaking}.{ver.Features}"
                : $"Penumbra API 版本过低 (v{ver.Breaking}.{ver.Features})";
        }
        catch (Exception ex)
        {
            IsPenumbraAvailable = false;
            LastStatusMessage = "未检测到 Penumbra（请确认 Penumbra 已启用）";
            _log.Debug(ex, "Penumbra API check failed.");
        }
    }

    private void OnPenumbraDisposed()
    {
        if (_disposed)
            return;
        IsPenumbraAvailable = false;
        LastStatusMessage = "Penumbra 已卸载";
    }

    public List<PriorityChangeRecord> GetHistorySnapshot()
    {
        lock (_historyLock)
        {
            return [.. _history];
        }
    }

    public void ClearHistory()
    {
        lock (_historyLock)
        {
            _history.Clear();
        }
    }

    public bool RestorePriority(Guid collectionId, string modDir, int priority)
    {
        if (!IsPenumbraAvailable)
            return false;

        _isAdjusting = true;
        try
        {
            var ec = _trySetModPriority.Invoke(collectionId, modDir, priority, string.Empty);
            return ec is PenumbraApiEc.Success or PenumbraApiEc.NothingChanged;
        }
        catch (Exception ex)
        {
            _log.Error(ex, "RestorePriority failed for {ModDir}", modDir);
            return false;
        }
        finally
        {
            _isAdjusting = false;
        }
    }

    private void OnModSettingChanged(ModSettingChange changeType, Guid collectionId, string modDir, bool inherited)
    {
        if (_disposed || !_config.Enabled || _isAdjusting || inherited || string.IsNullOrEmpty(modDir))
            return;

        // 仅响应启用状态变化或选项变化，完全不干扰 Priority / TemporarySetting (Glamourer)
        var shouldHandle = changeType switch
        {
            ModSettingChange.EnableState => _config.TriggerOnEnable,
            ModSettingChange.Setting => _config.TriggerOnOptionChange,
            _ => false,
        };

        if (!shouldHandle)
            return;

        // ModAtlas 自己正在试穿/拍图/换整套时，Penumbra 随之发出的启停通知直接丢弃，
        // 尤其是结束试穿那一刻的「还原为原先启用」不能被误当成玩家新启用而再次提权。
        if (YieldsToAutomation())
            return;

        // 通知可能来自 IPC 线程；先入队，下一帧在主循环里再次检查让路条件后再生效。
        _pendingChanges.Enqueue(new PendingChange(changeType, collectionId, modDir));
    }

    private void ProcessModActivation(Guid collectionId, string modDir, ModSettingChange changeType)
    {
        var (ec, currentSettingOpt) = _getCurrentModSettings.Invoke(collectionId, modDir, string.Empty, false);
        if (ec != PenumbraApiEc.Success || currentSettingOpt is not { } currentSetting)
            return;

        var (enabled, currentPriority, _, _) = currentSetting;
        if (!enabled)
            return; // 被禁用时不做提权

        // 检查是否属于排除的体型/基础 Mod
        var modList = _getModList.Invoke();
        var displayName = modList.TryGetValue(modDir, out var dn) && !string.IsNullOrEmpty(dn) ? dn : modDir;
        var modPath = GetVirtualModPath(modDir);

        if (IsExcluded(modDir, displayName, modPath, currentPriority))
            return;

        // 获取当前集合所有已启用 Mod
        var (allEc, allSettings) = _getAllModSettings.Invoke(collectionId, false, true, 0);
        if (allEc != PenumbraApiEc.Success || allSettings == null)
            return;

        int? targetPriority = null;
        var conflictingDirs = new List<string>();
        var conflictingNames = new List<string>();
        string reason;

        if (_config.Mode == DynamicPriorityMode.ConflictAware)
        {
            var myItems = GetChangedItemKeys(modDir);
            if (myItems.Count == 0)
                return; // 该 Mod 没有常规物品变更（如纯底层材质/特效），精准模式下跳过

            var maxConflictPriority = int.MinValue;

            foreach (var (otherDir, otherSetting) in allSettings)
            {
                if (string.Equals(otherDir, modDir, StringComparison.OrdinalIgnoreCase))
                    continue;

                var (otherEnabled, otherPriority, _, _, _) = otherSetting;
                if (!otherEnabled)
                    continue;

                // 跳过基础/体型 Mod，不与体型争优先级
                var otherName = modList.TryGetValue(otherDir, out var odn) && !string.IsNullOrEmpty(odn) ? odn : otherDir;
                var otherPath = GetVirtualModPath(otherDir);
                if (IsExcluded(otherDir, otherName, otherPath, otherPriority))
                    continue;

                var otherItems = GetChangedItemKeys(otherDir);
                if (otherItems.Count == 0 || !myItems.Overlaps(otherItems))
                    continue;

                conflictingDirs.Add(otherDir);
                conflictingNames.Add(otherName);
                if (otherPriority > maxConflictPriority)
                    maxConflictPriority = otherPriority;
            }

            if (conflictingDirs.Count == 0)
                return; // 无冲突，无需改动优先级

            if (currentPriority <= maxConflictPriority)
            {
                targetPriority = Math.Max(_config.MinDynamicPriority, maxConflictPriority + 1);
            }

            reason = $"与 {conflictingNames.Count} 个 Mod 存在物品冲突";
        }
        else
        {
            // 全局 MRU 模式：找动态区间内最高优先级（忽略手动设在上限+100以上的置顶项）
            var upperCeiling = _config.MaxDynamicPriorityBeforeCompact + 100;
            var maxDynamicPriority = _config.MinDynamicPriority - 1;

            foreach (var (otherDir, otherSetting) in allSettings)
            {
                if (string.Equals(otherDir, modDir, StringComparison.OrdinalIgnoreCase))
                    continue;

                var (otherEnabled, otherPriority, _, _, _) = otherSetting;
                if (!otherEnabled || otherPriority >= upperCeiling)
                    continue;

                var otherName = modList.TryGetValue(otherDir, out var odn) && !string.IsNullOrEmpty(odn) ? odn : otherDir;
                var otherPath = GetVirtualModPath(otherDir);
                if (IsExcluded(otherDir, otherName, otherPath, otherPriority))
                    continue;

                if (otherPriority > maxDynamicPriority)
                    maxDynamicPriority = otherPriority;
            }

            var desired = Math.Max(_config.MinDynamicPriority, maxDynamicPriority + 1);
            if (currentPriority < desired)
                targetPriority = desired;

            reason = changeType == ModSettingChange.Setting ? "修改选项自动置顶" : "启用自动置顶";
        }

        _isAdjusting = true;
        try
        {
            // 可选：自动关闭同部位冲突的旧 Mod
            if (_config.Mode == DynamicPriorityMode.ConflictAware &&
                _config.AutoDisableConflictingMods &&
                conflictingDirs.Count > 0)
            {
                foreach (var cDir in conflictingDirs)
                {
                    _trySetMod.Invoke(collectionId, cDir, false, string.Empty);
                }
            }

            if (targetPriority is { } newPriority && newPriority != currentPriority)
            {
                var setEc = _trySetModPriority.Invoke(collectionId, modDir, newPriority, string.Empty);
                if (setEc == PenumbraApiEc.Success)
                {
                    var collections = _getCollections.Invoke();
                    var colName = collections.TryGetValue(collectionId, out var cn) ? cn : collectionId.ToString()[..8];

                    var rec = new PriorityChangeRecord
                    {
                        Timestamp = DateTime.Now,
                        CollectionId = collectionId,
                        CollectionName = colName,
                        ModDirectory = modDir,
                        ModDisplayName = displayName,
                        ModPath = modPath,
                        OldPriority = currentPriority,
                        NewPriority = newPriority,
                        Reason = reason,
                        ConflictingModNames = conflictingNames,
                    };

                    lock (_historyLock)
                    {
                        _history.Insert(0, rec);
                        if (_history.Count > MaxHistoryCount)
                            _history.RemoveAt(_history.Count - 1);
                    }

                    if (_config.PrintChatNotice)
                    {
                        _chat.Print($"[动态排序] {displayName}: 优先级 {currentPriority} → {newPriority} ({reason})");
                    }

                    // 超过阈值时自动压缩重排，避免数字膨胀侵占 Glamourer 空间
                    if (newPriority >= _config.MaxDynamicPriorityBeforeCompact)
                    {
                        CompactDynamicPrioritiesInternal(collectionId, modList);
                    }
                }
            }
        }
        finally
        {
            _isAdjusting = false;
        }
    }

    public int CompactCurrentCollectionPriorities()
    {
        if (!IsPenumbraAvailable)
            return 0;

        var currentCol = _getCollection.Invoke(ApiCollectionType.Current);
        if (currentCol is not { } col)
            return 0;

        _isAdjusting = true;
        try
        {
            var modList = _getModList.Invoke();
            return CompactDynamicPrioritiesInternal(col.Item1, modList);
        }
        catch (Exception ex)
        {
            _log.Error(ex, "CompactCurrentCollectionPriorities failed");
            return 0;
        }
        finally
        {
            _isAdjusting = false;
        }
    }

    private int CompactDynamicPrioritiesInternal(Guid collectionId, Dictionary<string, string> modList)
    {
        var (allEc, allSettings) = _getAllModSettings.Invoke(collectionId, false, true, 0);
        if (allEc != PenumbraApiEc.Success || allSettings == null)
            return 0;

        var minP = _config.MinDynamicPriority;
        var maxP = _config.MaxDynamicPriorityBeforeCompact + 100;

        var candidates = new List<(string ModDir, int Priority)>();
        foreach (var (dir, setting) in allSettings)
        {
            var (enabled, priority, _, _, _) = setting;
            if (!enabled || priority < minP || priority > maxP)
                continue;

            var name = modList.TryGetValue(dir, out var dn) && !string.IsNullOrEmpty(dn) ? dn : dir;
            var path = GetVirtualModPath(dir);
            if (IsExcluded(dir, name, path, priority))
                continue;

            candidates.Add((dir, priority));
        }

        candidates.Sort((a, b) =>
        {
            var cmp = a.Priority.CompareTo(b.Priority);
            return cmp != 0 ? cmp : string.Compare(a.ModDir, b.ModDir, StringComparison.OrdinalIgnoreCase);
        });

        var nextPriority = minP;
        var updated = 0;
        foreach (var (dir, oldPriority) in candidates)
        {
            if (oldPriority != nextPriority)
            {
                var ec = _trySetModPriority.Invoke(collectionId, dir, nextPriority, string.Empty);
                if (ec == PenumbraApiEc.Success)
                    updated++;
            }
            nextPriority++;
        }

        return updated;
    }

    private bool IsExcluded(string modDir, string displayName, string virtualPath, int currentPriority)
    {
        // 纯底层基础体型模型不参与动态提权，避免被拉到服装层之上。
        if (_isBaseBodyMod?.Invoke(modDir) == true)
            return true;

        if (_config.ExcludedModDirs.Contains(modDir))
            return true;

        if (_config.SkipLowPriorityBaseLayer && currentPriority <= _config.BaseLayerMaxPriority)
            return true;

        foreach (var rawKw in _config.IgnoreKeywords)
        {
            var kw = rawKw.Trim();
            if (string.IsNullOrEmpty(kw))
                continue;

            if (virtualPath.Contains(kw, StringComparison.OrdinalIgnoreCase) ||
                displayName.Contains(kw, StringComparison.OrdinalIgnoreCase) ||
                modDir.Contains(kw, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    private string GetVirtualModPath(string modDir)
    {
        var (ec, fullPath, _, _) = _getModPath.Invoke(modDir, string.Empty);
        return ec == PenumbraApiEc.Success ? fullPath ?? string.Empty : string.Empty;
    }

    private HashSet<string> GetChangedItemKeys(string modDir)
    {
        var items = _getChangedItems.Invoke(modDir, string.Empty);
        if (items == null || items.Count == 0)
            return [];

        return new HashSet<string>(items.Keys, StringComparer.OrdinalIgnoreCase);
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;

        _framework.Update -= OnFrameworkUpdate;
        _pendingChanges.Clear();
        Volatile.Write(ref _suppressUntilUtcTicks, 0);
        _modSettingChanged.Dispose();
        _penumbraInitialized.Dispose();
        _penumbraDisposed.Dispose();
    }
}
