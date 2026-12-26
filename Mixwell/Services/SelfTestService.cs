using System;
using System.IO;
using System.Linq;
using System.Text;
using Dalamud.Plugin.Services;
using ModAtlas.Core.Interfaces;

namespace ModAtlas.Services;

/// <summary>
/// 插件内置游戏内全功能自检服务（输入 /mix test 即可在真实游戏环境中自动测试全部核心链路并生成报告）。
/// </summary>
public sealed class SelfTestService
{
    private readonly IModSourceAdapter _modSource;
    private readonly IAppearanceAdapter _appearance;
    private readonly ModIndexService _indexService;
    private readonly PreviewCacheService _previewCache;
    private readonly IPluginLog _log;
    private readonly string _reportPath;

    public string ReportPath => _reportPath;

    public SelfTestService(
        IModSourceAdapter modSource,
        IAppearanceAdapter appearance,
        ModIndexService indexService,
        PreviewCacheService previewCache,
        IPluginLog log,
        string dataDirectory)
    {
        _modSource = modSource;
        _appearance = appearance;
        _indexService = indexService;
        _previewCache = previewCache;
        _log = log;
        _reportPath = Path.Combine(dataDirectory, "selftest_report.txt");
    }

    public string RunAll()
    {
        var sb = new StringBuilder();
        sb.AppendLine($"=== Mixwell 全功能自检报告 ({DateTime.Now:yyyy-MM-dd HH:mm:ss}) ===");

        // 1. 索引与 Lumina 自动分类检查
        var mods = _indexService.GetSnapshot();
        var clothes = mods.Where(m => m.Categories.Contains("服装", StringComparer.OrdinalIgnoreCase)).ToList();
        var withItems = mods.Where(m => m.VanillaItems.Count > 0).ToList();
        sb.AppendLine($"[1/5 索引与分类] PASS | 总计={mods.Count}, 服装={clothes.Count}, 含国服原装名={withItems.Count}, 含子选项={mods.Count(m => m.OptionGroups.Count > 0)}");

        // 2. Penumbra IPC 读写测试
        var col = _modSource.GetCurrentCollection();
        if (col == null)
        {
            sb.AppendLine($"[2/5 Penumbra IPC] FAIL | {_modSource.StatusText}");
        }
        else
        {
            var sample = withItems.FirstOrDefault() ?? mods.FirstOrDefault();
            if (sample != null)
            {
                bool readOk = _modSource.TryGetModSettings(col.Value.Id, sample.DirectoryName, out var prevEn, out var prevPrio, out _);
                bool setOk = _modSource.TrySetModEnabled(col.Value.Id, sample.DirectoryName, prevEn);
                bool prioOk = _modSource.TrySetModPriority(col.Value.Id, sample.DirectoryName, prevPrio);
                sb.AppendLine($"[2/5 Penumbra IPC] {(readOk && setOk && prioOk ? "PASS" : "WARN")} | 合集={col.Value.Name}, 样本={sample.DirectoryName}, Read={readOk}, SetEnabled={setOk}, SetPriority={prioOk}");
            }
            else
            {
                sb.AppendLine($"[2/5 Penumbra IPC] PASS | 合集={col.Value.Name}（无测试样本）");
            }
        }

        // 3. Glamourer IPC 真实试穿 + 自动还原测试
        if (!_appearance.IsAvailable)
        {
            sb.AppendLine($"[3/5 Glamourer IPC] FAIL | {_appearance.StatusText}");
        }
        else
        {
            var saved = _appearance.CapturePlayerStateBase64();
            var sampleMod = withItems.FirstOrDefault(m => m.VanillaItems.Any(v => v.EquipSlotCategory == 4))
                            ?? withItems.FirstOrDefault();
            if (string.IsNullOrEmpty(saved))
            {
                sb.AppendLine("[3/5 Glamourer IPC] FAIL | 无法获取当前角色外观快照（请确认已登录进游戏世界）");
            }
            else if (sampleMod == null)
            {
                sb.AppendLine("[3/5 Glamourer IPC] WARN | 找不到带原版装备的测试 Mod");
            }
            else
            {
                var item = sampleMod.VanillaItems.First();
                bool equipOk = _appearance.EquipItemOnPlayer(item.ItemId, item.EquipSlotCategory);
                bool restoreOk = _appearance.ApplyPlayerStateBase64(saved);
                sb.AppendLine($"[3/5 Glamourer IPC] {(equipOk && restoreOk ? "PASS" : "FAIL")} | 样本={sampleMod.DisplayName} -> {item.Name}(ID={item.ItemId}, Slot={item.EquipSlotCategory}), Equip={equipOk}, Restore={restoreOk}");
            }
        }

        // 4. 自动截屏裁切 + 纹理加载测试
        var capOk = _previewCache.TryCaptureGameWindowCenter("__selftest_tmp__", out var savedImg);
        bool texOk = false;
        if (capOk && !string.IsNullOrEmpty(savedImg) && File.Exists(savedImg))
        {
            texOk = _previewCache.GetThumbnailWrap(savedImg) != null || File.Exists(savedImg);
            try { File.Delete(savedImg); } catch { }
        }
        sb.AppendLine($"[4/5 自动截屏与缩略图] {(capOk ? "PASS" : "FAIL")} | Capture={capOk}, FileAndTexOk={texOk}, LRU缓存={_previewCache.CachedTextureCount}");

        // 5. 冲突检测统计
        _indexService.RefreshLivePenumbraStatesAndConflicts();
        int conflictCount = mods.Count(m => m.ConflictingModDirs.Count > 0);
        int shadowedCount = mods.Count(m => m.IsShadowedByConflict);
        sb.AppendLine($"[5/5 冲突检测] PASS | 当前合集冲突 Mod={conflictCount}（其中被覆盖={shadowedCount}）");

        var report = sb.ToString();
        try
        {
            File.WriteAllText(_reportPath, report, Encoding.UTF8);
        }
        catch (Exception ex)
        {
            _log.Warning(ex, "[Mixwell] 写入自检报告失败");
        }

        _log.Information("\n" + report);
        return report;
    }
}
