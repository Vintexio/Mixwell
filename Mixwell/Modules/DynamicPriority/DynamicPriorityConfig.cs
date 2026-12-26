using System;
using System.Collections.Generic;
using System.IO;
using Dalamud.Configuration;
using Dalamud.Plugin.Services;
using Newtonsoft.Json;

namespace ModAtlas.Modules.DynamicPriority;

public enum DynamicPriorityMode
{
    /// <summary>
    /// 精准冲突模式：仅当新启用的 Mod 与其他已启用 Mod 修改了同一物品/部位时，将其优先级提到冲突项之上。
    /// </summary>
    ConflictAware = 0,

    /// <summary>
    /// 全局 MRU 模式：只要启用了非排除的 Mod，就直接把它的优先级提到动态区间的最顶部。
    /// </summary>
    AlwaysTopMru = 1,
}

/// <summary>
/// 自动动态优先级配置。属性名、类型与默认值沿用 PenumbraDynamicPriority.Configuration，
/// 以便直接读取旧插件的 JSON，并作为 ModAtlas 配置中的 DynamicPriority 节点持久化。
/// </summary>
[Serializable]
public sealed class DynamicPriorityConfig : IPluginConfiguration
{
    public int Version { get; set; } = 1;

    public bool Enabled { get; set; } = true;

    public DynamicPriorityMode Mode { get; set; } = DynamicPriorityMode.ConflictAware;

    public bool TriggerOnEnable { get; set; } = true;

    public bool TriggerOnOptionChange { get; set; } = true;

    /// <summary>
    /// 仅在精准冲突模式下生效：自动关闭与当前服装修改了同一物品的其他已启用非排除 Mod。
    /// </summary>
    public bool AutoDisableConflictingMods { get; set; } = false;

    /// <summary>
    /// 跳过优先级低于或等于阈值的 Mod（默认 -1，即负数优先级视为锁定的基础/体型层，新装服装默认 0 不受影响）。
    /// </summary>
    public bool SkipLowPriorityBaseLayer { get; set; } = true;

    public int BaseLayerMaxPriority { get; set; } = -1;

    /// <summary>
    /// 动态优先级起始值（默认 10，把 0 及负数留给底层基础/体型 Mod）。
    /// </summary>
    public int MinDynamicPriority { get; set; } = 10;

    /// <summary>
    /// 动态优先级上限阈值（默认 490，超过后自动压缩重排；把 500+ 留给 Glamourer 临时关联 Mod 或手动置顶项）。
    /// </summary>
    public int MaxDynamicPriorityBeforeCompact { get; set; } = 490;

    public bool PrintChatNotice { get; set; } = false;

    /// <summary>
    /// Penumbra 虚拟路径或 Mod 名称包含以下任意关键词时自动跳过（默认覆盖常见体型/骨骼/皮肤/基础层）。
    /// </summary>
    [JsonProperty(ObjectCreationHandling = ObjectCreationHandling.Replace)]
    public List<string> IgnoreKeywords { get; set; } =
    [
        "体型",
        "身体",
        "皮肤",
        "骨骼",
        "基础",
        "底模",
        "妆容",
        "指甲",
        "纹身",
        "body",
        "bibo",
        "tbse",
        "gen3",
        "yab",
        "eve",
        "rue",
        "skin",
        "skeleton",
        "base",
        "makeup",
        "nail",
        "tattoo",
    ];

    /// <summary>
    /// 手动排除的 Mod 目录名列表（永不参与动态提权）。
    /// </summary>
    [JsonProperty(ObjectCreationHandling = ObjectCreationHandling.Replace)]
    public HashSet<string> ExcludedModDirs { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// 反序列化后补齐缺失/为 null 的集合，并恢复排除目录的大小写无关比较器。
    /// Dalamud 读取已保存配置时会重建集合，不能只依赖属性初始化器里的比较器。
    /// </summary>
    public void Normalize()
    {
        IgnoreKeywords ??= new DynamicPriorityConfig().IgnoreKeywords;
        ExcludedModDirs = new HashSet<string>(
            ExcludedModDirs ?? [],
            StringComparer.OrdinalIgnoreCase);
    }
}

/// <summary>
/// 一次性迁移旧独立插件的配置。迁移成功后立即落盘标记，之后即使用户删改旧文件也不会再次覆盖。
/// </summary>
public static class DynamicPriorityMigration
{
    public static string LegacyConfigPath
    {
        get
        {
            var appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
            return Path.Combine(appData, "XIVLauncherCN", "pluginConfigs", "PenumbraDynamicPriority.json");
        }
    }

    /// <summary>
    /// 返回 true 表示这次确实迁移并保存了新配置。
    /// legacyPath 仅供测试或特殊部署覆盖；插件正常调用时使用 <see cref="LegacyConfigPath"/>。
    /// </summary>
    public static bool TryMigrateLegacy(
        ModAtlas.Configuration config,
        IPluginLog log,
        Action saveConfig,
        string? legacyPath = null)
    {
        if (config.DynamicPriorityMigrated)
            return false;

        legacyPath ??= LegacyConfigPath;
        if (!File.Exists(legacyPath))
            return false;

        var previous = config.DynamicPriority;
        var previousMigrated = config.DynamicPriorityMigrated;
        try
        {
            // 必须 Replace：IgnoreKeywords 带有默认值初始化器，JSON.NET 的默认 Auto 会把旧用户的关键词
            // 追加到默认 22 项之后，导致“迁移”偷偷扩大忽略/排除范围。Replace 才保留旧文件的原意。
            var legacy = JsonConvert.DeserializeObject<DynamicPriorityConfig>(
                File.ReadAllText(legacyPath),
                new JsonSerializerSettings { ObjectCreationHandling = ObjectCreationHandling.Replace });
            if (legacy == null)
            {
                log.Warning($"[Mixwell] 历史自动提权配置为空或无法识别，暂不迁移：{legacyPath}");
                return false;
            }

            // 旧文件可能缺少后来新增的字段，或把集合显式写成 null；补回默认值并统一目录排除的大小写比较器。
            legacy.Normalize();

            config.DynamicPriority = legacy;
            config.DynamicPriorityMigrated = true;
            saveConfig();
            log.Information($"[Mixwell] 已从历史插件迁移自动提权配置（{legacy.ExcludedModDirs.Count} 个排除目录、{legacy.IgnoreKeywords.Count} 个忽略关键词）：{legacyPath}");
            return true;
        }
        catch (Exception ex)
        {
            // 读取或写盘失败都回滚到迁移前状态，不留下“内存里已迁移、磁盘上没保存”的半完成状态。
            config.DynamicPriority = previous;
            config.DynamicPriorityMigrated = previousMigrated;
            try
            {
                log.Warning(ex, $"[Mixwell] 读取历史自动提权配置失败，已保留当前配置并跳过本次迁移：{legacyPath}");
            }
            catch
            {
                // 日志服务本身异常时也不能阻断 ModAtlas 启动。
            }
            return false;
        }
    }
}
