using System;
using System.Collections.Generic;
using ModAtlas.Core.Models;

namespace ModAtlas.Core.Interfaces;

/// <summary>
/// 可插拔 Mod 分类器接口（支持串联 Lumina 路径分类、关键词规则、未来 AI 分类等）。
/// </summary>
public interface IModClassifier
{
    string Name { get; }
    void Classify(ModEntry entry);
}

/// <summary>
/// Mod 底层引擎适配接口（解耦 Penumbra IPC，未来升级 API 或换引擎仅改实现类）。
/// </summary>
public interface IModSourceAdapter : IDisposable
{
    bool IsAvailable { get; }
    string StatusText { get; }
    string? GetModDirectory();
    (Guid Id, string Name)? GetCurrentCollection();
    Dictionary<string, string> GetModList();
    bool TryGetModSettings(Guid collectionId, string modDir, out bool enabled, out int priority, out Dictionary<string, List<string>> settings);
    bool TrySetModEnabled(Guid collectionId, string modDir, bool enabled);
    bool TrySetModPriority(Guid collectionId, string modDir, int priority);
    bool TrySetModSetting(Guid collectionId, string modDir, string groupName, string optionName);
    /// <summary>原子写入一个选项组（单选或复选）；空列表恢复默认，多选保持全部选中项。</summary>
    bool TrySetModSettings(Guid collectionId, string modDir, string groupName, IReadOnlyList<string> optionNames);
    bool TryInstallMod(string modPackagePath);
    void RedrawSelf();

    // ---- Stage 1：Penumbra 玩家临时层（统一衣橱会话） ----
    /// <summary>给当前玩家（objectIndex=0）挂载/更新一个临时 Mod；settings 为空时继承 Mod 当前选项。</summary>
    bool TrySetTemporaryModOnPlayer(string modDir, bool enabled, int priority, Dictionary<string, List<string>>? settings = null);
    bool TryAddSlotTemporaryMod(string tag, Guid collectionId, Dictionary<string, string> filePaths, string manipString, int priority) => false;
    bool TryRemoveSlotTemporaryMod(string tag, Guid collectionId, int priority) => false;
    /// <summary>移除当前玩家身上的指定临时 Mod。</summary>
    bool TryRemoveTemporaryModOnPlayer(string modDir);
    /// <summary>移除当前玩家身上的全部 ModAtlas 临时 Mod。</summary>
    bool TryRemoveAllTemporaryModsOnPlayer();
    /// <summary>打开 Penumbra 主窗口并定位到指定 Mod。</summary>
    bool TryOpenModInPenumbra(string modDir);

    // ---- Wave 2B：Penumbra 集合快捷切换 ----
    /// <summary>列出当前 Penumbra 中全部非空集合（Id, 名称）。</summary>
    IReadOnlyList<(Guid Id, string Name)> GetCollections();
    /// <summary>把本地玩家（objectIndex=0）切换到指定集合，并重绘角色。</summary>
    bool TrySetLocalPlayerCollection(Guid collectionId);
}

/// <summary>
/// 外观试穿适配接口（解耦 Glamourer IPC，未启用时优雅降级）。
/// </summary>
public interface IAppearanceAdapter : IDisposable
{
    bool IsAvailable { get; }
    string StatusText { get; }
    string? CapturePlayerStateBase64();
    bool ApplyPlayerStateBase64(string stateBase64, int objectIndex = 0);
    bool RevertPlayer();
    bool EquipItemOnPlayer(ulong itemId, byte equipSlotCategory);

    /// <summary>切换玩家当前发型（Glamourer Customize.Hairstyle）。</summary>
    bool SetHairStyleOnPlayer(int hairId);

    // ---- Stage 1：Glamourer 外观局部应用 / Customize 读写 ----
    /// <summary>应用外观状态；includeWeapon=false 时保留目标当前主副手，仅应用非武器部位。解码失败安全回退 ApplyState。</summary>
    bool ApplyPlayerStateBase64Partial(string stateBase64, bool includeWeapon, int objectIndex = 0);
    /// <summary>
    /// 严格白名单局部应用：只覆盖 equipmentSlots 列出的装备键与 customizeFields 列出的 Customize 键。
    /// "*" 表示整个分支；空集合表示不碰该分支。无法读取目标当前状态或解码失败时拒绝应用，绝不回退为全量。
    /// </summary>
    bool ApplyPlayerStateBase64Scoped(string stateBase64, IReadOnlyCollection<string> equipmentSlots, IReadOnlyCollection<string> customizeFields, int objectIndex = 0);
    /// <summary>捕获目标当前 Glamourer State 中 Customize 节点的完整 JSON。</summary>
    string? CaptureCustomizeJson(int objectIndex = 0);
    /// <summary>仅用给定 Customize JSON 覆盖目标 Customize 并以 ApplyFlag.Customization 写回，不动衣服与武器。</summary>
    bool ApplyCustomizeJson(string customizeJson, bool includeHair, int objectIndex = 0);

    // ---- Wave 2B：Glamourer 深度操控 ----
    /// <summary>切换头盔/面罩/武器等元状态（metaKind: Hat / Visor / Weapon 等）。</summary>
    bool TrySetMetaState(string metaKind, bool value, int objectIndex = 0);
    /// <summary>读取当前元状态（来自 GetState 的 Equipment.Hat.Show / Visor.IsToggled / Weapon.Show）。</summary>
    bool TryGetMetaState(string metaKind, out bool value, int objectIndex = 0);
    /// <summary>把指定部位换成皇帝的新衣原版道具（一键隐藏），只改该部位。</summary>
    bool TryHideEquipmentSlot(EquipSlot slot, int objectIndex = 0);
    /// <summary>只修改目标当前穿着装备的双通道染剂，不更换装备本身。</summary>
    bool TrySetSlotDyes(EquipSlot slot, byte stain1, byte stain2, int objectIndex = 0);
    /// <summary>读取目标当前部位的双通道染剂。</summary>
    bool TryGetCurrentSlotDyes(EquipSlot slot, out byte stain1, out byte stain2, int objectIndex = 0);
    /// <summary>设置 7.0 眼镜 BonusItem（0 = 摘下眼镜）。</summary>
    bool TrySetGlasses(ushort glassesId, int objectIndex = 0);
    /// <summary>读取当前 7.0 眼镜 BonusItem（0 = 摘下眼镜；读取失败时返回 false）。</summary>
    bool TryGetGlasses(out ushort glassesId, int objectIndex = 0);
    /// <summary>只修改 Customize 中的发色/挑染开关/挑染色。</summary>
    bool TrySetHairColors(byte? hairColor, bool? highlightsEnabled, byte? highlightsColor, int objectIndex = 0);
    /// <summary>读取当前发色/挑染设置（读取失败时返回 false）。</summary>
    bool TryGetHairColors(out byte hairColor, out bool highlightsEnabled, out byte highlightsColor, int objectIndex = 0);
    /// <summary>列出本机 Glamourer 设计。</summary>
    IReadOnlyList<(Guid Id, string Name)> GetGlamourerDesigns();
    /// <summary>获取指定 Glamourer 设计的 Base64 快照。</summary>
    string? GetGlamourerDesignBase64(Guid designId);
    /// <summary>从 Glamourer 设计/状态 Base64 中提取穿戴的装备 ItemId、发型 ID 与种族码。</summary>
    bool TryExtractDesignRequirements(string? stateBase64, out HashSet<ulong> itemIds, out int hairId, out string raceCode);
    /// <summary>判断 Base64 快照是否为 Glamourer 设计文件（含 Identifier/FileVersion 与各部位 Apply 开关）。</summary>
    bool IsGlamourerDesignBase64(string? stateBase64);
}

/// <summary>
/// 可扩展功能模块接口（供第二阶段「外观预设」、第三阶段「自动切换」等无缝注册进主窗口标签页）。
/// </summary>
public interface IFeatureModule : IDisposable
{
    string Id { get; }
    string DisplayName { get; }
    int Order { get; }
    void DrawTab();
}
