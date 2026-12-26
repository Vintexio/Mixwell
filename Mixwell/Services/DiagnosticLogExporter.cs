using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using Dalamud.Plugin.Services;
using ModAtlas.Core.Interfaces;

namespace ModAtlas.Services;

/// <summary>
/// 诊断日志导出器：收集插件版本、联动 IPC 状态、索引/试穿现场、自检报告与 Dalamud 日志，
/// 生成一份可直接发给作者排查问题的 txt 文件。
/// </summary>
public static class DiagnosticLogExporter
{
    public static string Export(
        string dataDirectory,
        Configuration config,
        ModIndexService indexService,
        IModSourceAdapter? modSource,
        IAppearanceAdapter? appearance,
        IObjectTable? objectTable,
        SimpleHeelsAdapter? simpleHeels,
        CustomizePlusAdapter? customizePlus,
        PresetService? presetService,
        WardrobeSlotService? wardrobe)
    {
        var logsDir = Path.Combine(dataDirectory, "logs");
        Directory.CreateDirectory(logsDir);
        var exportPath = Path.Combine(logsDir, $"Mixwell_Log_{DateTime.Now:yyyyMMdd_HHmmss}.txt");

        var sb = new StringBuilder(32 * 1024);
        sb.AppendLine("=================================================================");
        sb.AppendLine("Mixwell 诊断日志报告");
        sb.AppendLine("=================================================================");
        sb.AppendLine($"导出时间: {DateTime.Now:yyyy-MM-dd HH:mm:ss zzz}");
        sb.AppendLine($"插件版本: {typeof(Plugin).Assembly.GetName().Version}");
        sb.AppendLine($"操作系统: {Environment.OSVersion}");
        sb.AppendLine($".NET 运行时: {Environment.Version}");
        sb.AppendLine($"配置目录: {dataDirectory}");
        sb.AppendLine();

        sb.AppendLine("---------------- [1] 外部插件 IPC 状态 ----------------");
        sb.AppendLine($"Penumbra: 可用={modSource?.IsAvailable} | 状态={modSource?.StatusText ?? "null"}");
        try
        {
            sb.AppendLine($"Penumbra ModRoot: {modSource?.GetModDirectory() ?? "(null)"}");
            var col = modSource?.GetCurrentCollection();
            sb.AppendLine($"Penumbra 当前集合: {(col.HasValue ? $"{col.Value.Name} ({col.Value.Id})" : "(null)")}");
        }
        catch (Exception ex)
        {
            sb.AppendLine($"Penumbra 读取异常: {ex.Message}");
        }

        sb.AppendLine($"Glamourer: 可用={appearance?.IsAvailable} | 状态={appearance?.StatusText ?? "null"}");
        try
        {
            var glaRace = RaceCatalog.GetCurrentRaceCode(appearance, objectTable);
            var gameRace = RaceCatalog.GetCurrentRaceCode(objectTable);
            sb.AppendLine($"当前种族(Glamourer优先): {glaRace} ({RaceCatalog.GetRaceDisplayName(glaRace)})");
            sb.AppendLine($"当前种族(游戏原生): {gameRace} ({RaceCatalog.GetRaceDisplayName(gameRace)})");
        }
        catch (Exception ex)
        {
            sb.AppendLine($"种族读取异常: {ex.Message}");
        }

        sb.AppendLine($"SimpleHeels: 可用={simpleHeels?.IsAvailable} | 状态={simpleHeels?.StatusText ?? "null"}");
        sb.AppendLine($"Customize+: 可用={customizePlus?.IsAvailable} | 状态={customizePlus?.StatusText ?? "null"}");
        sb.AppendLine();

        sb.AppendLine("---------------- [2] 索引与配置摘要 ----------------");
        try
        {
            var mods = indexService.GetSnapshot();
            sb.AppendLine($"Mod 总数: {mods?.Count ?? 0} | 扫描中={indexService.IsScanning} | 状态={indexService.LastStatusMessage}");
        }
        catch (Exception ex)
        {
            sb.AppendLine($"索引快照异常: {ex.Message}");
        }
        sb.AppendLine($"配置 ModRootPath: {config.ModRootPath}");
        sb.AppendLine($"OnlyGlamourerWearableMods: {config.OnlyGlamourerWearableMods}");
        sb.AppendLine($"AutoApplyOnJobChange: {config.AutoApplyOnJobChange}");
        sb.AppendLine($"AutoApplyHeelHeight: {config.AutoApplyHeelHeight}");
        sb.AppendLine($"DynamicPriority.Enabled: {config.DynamicPriority?.Enabled}");
        sb.AppendLine($"收藏 Mod 数: {config.FavoriteModDirs?.Count ?? 0} | 置顶 Mod 数: {config.PinnedModDirs?.Count ?? 0}");
        sb.AppendLine($"整套搭配数: {config.Presets?.Count ?? 0} | OC 角色卡数: {config.CharacterCards?.Count ?? 0}");
        sb.AppendLine($"已缓存封面 Mod 数: {config.ModPreviewFiles?.Count ?? 0}");
        sb.AppendLine($"当前生效整套: {(presetService?.HasActiveOutfit == true ? presetService.ActivePresetId : "(无)")}");

        if (wardrobe != null)
        {
            sb.AppendLine($"当前衣橱临时层数量: {wardrobe.ActiveTemporaryMods.Count}");
            foreach (var kv in wardrobe.ActiveTemporaryMods)
                sb.AppendLine($"  - {kv.Key}: {kv.Value}");
        }
        sb.AppendLine();

        var selfTestPath = Path.Combine(dataDirectory, "selftest_report.txt");
        if (File.Exists(selfTestPath))
        {
            sb.AppendLine("---------------- [3] 最近自检报告 ----------------");
            try
            {
                sb.AppendLine(File.ReadAllText(selfTestPath, Encoding.UTF8));
            }
            catch (Exception ex)
            {
                sb.AppendLine($"读取自检报告失败: {ex.Message}");
            }
            sb.AppendLine();
        }

        sb.AppendLine("---------------- [4] Dalamud 日志（Mixwell 相关 + 最近上下文） ----------------");
        AppendDalamudLogs(sb, dataDirectory);

        File.WriteAllText(exportPath, sb.ToString(), new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));
        return exportPath;
    }

    private static void AppendDalamudLogs(StringBuilder sb, string dataDirectory)
    {
        var candidateLogs = new[]
        {
            Path.GetFullPath(Path.Combine(dataDirectory, "..", "..", "dalamud.log")),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "XIVLauncherCN", "dalamud.log"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "XIVLauncher", "dalamud.log"),
        };

        string? logPath = candidateLogs.FirstOrDefault(File.Exists);
        if (string.IsNullOrWhiteSpace(logPath))
        {
            sb.AppendLine("未找到 dalamud.log 文件。");
            return;
        }

        sb.AppendLine($"日志来源: {logPath}");
        try
        {
            var allLines = new List<string>();
            using (var fs = new FileStream(logPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            using (var sr = new StreamReader(fs, Encoding.UTF8, detectEncodingFromByteOrderMarks: true))
            {
                string? line;
                while ((line = sr.ReadLine()) != null)
                    allLines.Add(line);
            }

            var mixwellLines = allLines
                .Where(l =>
                    l.Contains("[Mixwell]", StringComparison.OrdinalIgnoreCase) ||
                    l.Contains("ModAtlas", StringComparison.OrdinalIgnoreCase) ||
                    l.Contains("[动态排序]", StringComparison.Ordinal) ||
                    l.Contains("Penumbra", StringComparison.OrdinalIgnoreCase) ||
                    l.Contains("Glamourer", StringComparison.OrdinalIgnoreCase))
                .TakeLast(400)
                .ToList();

            sb.AppendLine($"--- 筛选日志（Mixwell / Penumbra / Glamourer，最近 {mixwellLines.Count} 行） ---");
            foreach (var l in mixwellLines)
                sb.AppendLine(l);

            sb.AppendLine();
            var tailLines = allLines.TakeLast(250).ToList();
            sb.AppendLine($"--- dalamud.log 末尾 {tailLines.Count} 行 ---");
            foreach (var l in tailLines)
                sb.AppendLine(l);
        }
        catch (Exception ex)
        {
            sb.AppendLine($"读取 dalamud.log 失败: {ex.Message}");
        }
    }
}
