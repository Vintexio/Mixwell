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
    public sealed class PassiveCheckIssue
    {
        public string Message { get; init; } = string.Empty;
        public string FixLabel { get; init; } = string.Empty;
        public string? SuggestedModDir { get; init; }
        public bool NeedsEnableDynamicPriority { get; init; }
    }

    public PassiveCheckIssue? DiagnosePassiveIssuesForMod(ModEntry? mod, WardrobeApplyScope scope)
    {
        if (mod == null || scope == WardrobeApplyScope.Hair || scope == WardrobeApplyScope.Weapon)
            return null;
        return DiagnosePassiveIssuesCore(new[] { mod });
    }

    public PassiveCheckIssue? DiagnoseCurrentEnabledClothingIssues()
    {
        var snapshot = _indexService.GetAllEntriesSnapshot();
        if (snapshot == null || snapshot.Count == 0) return null;
        var activeTempDirs = new HashSet<string>(_activeTempMods.Values, StringComparer.OrdinalIgnoreCase);
        var enabledClothing = snapshot
            .Where(m => m != null && !m.IsBaseBodyMod && IsClothingRelatedMod(m)
                        && (m.IsEnabled || activeTempDirs.Contains(m.DirectoryName)))
            .ToList();
        return DiagnosePassiveIssuesCore(enabledClothing);
    }

    public PassiveCheckIssue? DiagnosePassiveIssuesForPreset(ModPreset? preset)
    {
        if (preset == null) return null;
        var snapshot = _indexService.GetAllEntriesSnapshot();
        if (snapshot == null || snapshot.Count == 0) return null;

        var targetMods = new List<ModEntry>();
        if (preset.EnabledMods is { Count: > 0 })
        {
            var byDir = snapshot
                .Where(m => m != null && !string.IsNullOrWhiteSpace(m.DirectoryName))
                .ToDictionary(m => m.DirectoryName, StringComparer.OrdinalIgnoreCase);
            foreach (var item in preset.EnabledMods)
            {
                if (item != null && item.Enabled && !string.IsNullOrWhiteSpace(item.ModDir) && byDir.TryGetValue(item.ModDir, out var m))
                    targetMods.Add(m);
            }
        }
        else
        {
            // 纯 Glamourer 预设：检查当前集合中处于启用状态的服装 Mod
            foreach (var m in snapshot)
            {
                if (m != null && m.IsEnabled && !m.IsBaseBodyMod && IsClothingRelatedMod(m))
                    targetMods.Add(m);
            }
        }
        return DiagnosePassiveIssuesCore(targetMods);
    }

    public bool TryApplyPassiveIssueFix(PassiveCheckIssue? issue, out string feedback)
    {
        if (issue == null) { feedback = "当前没有需要修复的问题。"; return false; }

        if (!string.IsNullOrWhiteSpace(issue.SuggestedModDir))
        {
            if (!_modSource.IsAvailable) { feedback = "Penumbra 未连接，无法自动启用素体。"; return false; }
            var colId = _indexService.CurrentCollectionId;
            if (colId == Guid.Empty) { feedback = "当前没有可用的 Penumbra 合集。"; return false; }
            if (!_modSource.TrySetModEnabled(colId, issue.SuggestedModDir, true))
            {
                feedback = $"自动启用「{issue.SuggestedModDir}」失败，请前往 Penumbra 手动启用。";
                return false;
            }
            _modSource.RedrawSelf();
            _indexService.RefreshLivePenumbraStatesAndConflicts();
            feedback = $"已自动启用基础素体「{issue.SuggestedModDir}」并刷新人物。";
            _log.Information($"[Mixwell] [被动排查] {feedback}");
            return true;
        }

        if (issue.NeedsEnableDynamicPriority)
        {
            _config.DynamicPriority.Enabled = true;
            _saveConfig();
            _modSource.RedrawSelf();
            _indexService.RefreshLivePenumbraStatesAndConflicts();
            feedback = "已开启「动态提权」，后续试穿或换装将自动处理覆盖冲突。";
            _log.Information($"[Mixwell] [被动排查] {feedback}");
            return true;
        }

        feedback = "请按提示前往 Penumbra 检查对应 Mod。";
        return false;
    }

    private PassiveCheckIssue? DiagnosePassiveIssuesCore(IEnumerable<ModEntry> targetMods)
    {
        // 必须读取全库快照（包含纯底层素体 Mod），不能受「仅收录可试穿」显示开关过滤！
        var snapshot = _indexService.GetAllEntriesSnapshot();
        if (snapshot == null || snapshot.Count == 0) return null;

        var activeTempDirs = new HashSet<string>(_activeTempMods.Values, StringComparer.OrdinalIgnoreCase);
        var activeBaseBodies = new List<ModEntry>();
        var activeBodyFamilies = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var m in snapshot)
        {
            if (m == null || string.IsNullOrWhiteSpace(m.BodyFamily)) continue;
            if (string.Equals(m.BodyFamily, "Unknown", StringComparison.OrdinalIgnoreCase)
                || string.Equals(m.BodyFamily, "Universal", StringComparison.OrdinalIgnoreCase))
                continue;
            bool isActive = m.IsEnabled || activeTempDirs.Contains(m.DirectoryName);
            if (!isActive) continue;
            if (m.IsBaseBodyMod)
            {
                activeBaseBodies.Add(m);
                activeBodyFamilies.Add(m.BodyFamily);
            }
            else if (ProvidesBodyResource(m))
            {
                // 兼容官方 Bibo+ / YAB / Rue 等带贴图或内衣的完整素体包（虽非“纯底模”，但已实际提供该族素体）
                activeBodyFamilies.Add(m.BodyFamily);
            }
        }

        // 1. 检查：服装要求的素体族在当前集合里是否有对应启用中的基础素体
        foreach (var m in targetMods)
        {
            if (m == null || IsBodyBaseCandidate(m) || !IsClothingRelatedMod(m)) continue;
            string reqFamily = m.BodyFamily;
            string reqSubType = m.BodySubType;
            if (string.IsNullOrWhiteSpace(reqFamily)
                || string.Equals(reqFamily, "Unknown", StringComparison.OrdinalIgnoreCase))
            {
                // 兼容未重建索引的旧缓存条目：实时用名称/作者/描述/目录名补检一次
                if (ModIndexService.TryDetectBodyInfo($"{m.DisplayName} {m.Author} {m.Description} {m.DirectoryName}", out var liveFamily, out var liveSub))
                {
                    reqFamily = liveFamily;
                    reqSubType = liveSub;
                }
            }
            if (string.IsNullOrWhiteSpace(reqFamily)
                || string.Equals(reqFamily, "Unknown", StringComparison.OrdinalIgnoreCase)
                || string.Equals(reqFamily, "Universal", StringComparison.OrdinalIgnoreCase))
                continue;

            // 衣服本身自带身体模型/材质或当前集合已有任意启用中的同族素体包，均不误报
            if (ProvidesBodyResource(m) || activeBodyFamilies.Contains(reqFamily))
                continue;

            // 先找严格 IsBaseBodyMod，找不到再兜底找含该素体族名且含 body/base/素体关键词的 Mod
            var candidate = snapshot
                .Where(b => b != null
                            && string.Equals(b.BodyFamily, reqFamily, StringComparison.OrdinalIgnoreCase)
                            && (b.IsBaseBodyMod || LooksLikeBodyPack(b)))
                .OrderByDescending(b => b.IsBaseBodyMod ? 1 : 0)
                .ThenByDescending(b => b.DisplayName.Contains("Base", StringComparison.OrdinalIgnoreCase)
                                     || b.DisplayName.Contains("Body", StringComparison.OrdinalIgnoreCase) ? 1 : 0)
                .ThenByDescending(b => b.Priority)
                .FirstOrDefault();

            string modLabel = string.IsNullOrWhiteSpace(m.DisplayName) ? m.DirectoryName : m.DisplayName;
            string familyDisplay = !string.IsNullOrWhiteSpace(reqSubType) && !string.Equals(reqSubType, reqFamily, StringComparison.OrdinalIgnoreCase)
                ? $"{reqFamily}（{reqSubType}）"
                : reqFamily;
            string candLabel = candidate == null ? string.Empty
                : (string.IsNullOrWhiteSpace(candidate.DisplayName) ? candidate.DirectoryName : candidate.DisplayName);
            return new PassiveCheckIssue
            {
                Message = candidate != null
                    ? $"缺失体型：「{modLabel}」需要 {familyDisplay} 素体，当前集合未启用。"
                    : $"缺失体型：「{modLabel}」需要 {familyDisplay} 素体（Mod 库中未找到对应素体包，可能导致身体消失）。",
                FixLabel = candidate != null ? $"一键启用 {candLabel}" : string.Empty,
                SuggestedModDir = candidate?.DirectoryName,
            };
        }

        // 2. 检查：未开启「动态提权」，且同时启用了多个素体底座或目标 Mod 被覆盖
        if (!_config.DynamicPriority.Enabled)
        {
            int distinctBodyFamilies = activeBaseBodies
                .Select(b => b.BodyFamily)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .Count();
            bool hasShadowed = targetMods.Any(m => m != null && m.IsShadowedByConflict)
                               || activeBaseBodies.Any(b => b.IsShadowedByConflict);
            if (distinctBodyFamilies >= 2 || hasShadowed)
            {
                return new PassiveCheckIssue
                {
                    Message = "未开启「动态提权」，且当前集合存在多素体或 Mod 覆盖冲突（可能导致身体消失或效果不生效）。",
                    FixLabel = "一键开启动态提权",
                    NeedsEnableDynamicPriority = true,
                };
            }
        }

        return null;
    }

    private static bool ProvidesBodyResource(ModEntry mod)
    {
        if (LooksLikeBodyPack(mod)) return true;
        if (mod.ReplacedGamePaths != null)
        {
            foreach (var p in mod.ReplacedGamePaths)
            {
                if (string.IsNullOrEmpty(p)) continue;
                if (p.Contains("/obj/body/", StringComparison.OrdinalIgnoreCase)
                    || p.Contains("_bibo.", StringComparison.OrdinalIgnoreCase)
                    || p.Contains("bibo", StringComparison.OrdinalIgnoreCase) && p.EndsWith(".mtrl", StringComparison.OrdinalIgnoreCase))
                    return true;
            }
        }
        return false;
    }

    private static bool LooksLikeBodyPack(ModEntry mod)
    {
        string text = $"{mod.DisplayName} {mod.DirectoryName}";
        if (text.Contains("body", StringComparison.OrdinalIgnoreCase)
            || text.Contains("base", StringComparison.OrdinalIgnoreCase)
            || text.Contains("素体", StringComparison.Ordinal)
            || text.Contains("底座", StringComparison.Ordinal))
            return true;
        if (mod.ReplacedGamePaths != null)
        {
            foreach (var p in mod.ReplacedGamePaths)
            {
                if (!string.IsNullOrEmpty(p) && p.Contains("/obj/body/", StringComparison.OrdinalIgnoreCase))
                    return true;
            }
        }
        return false;
    }

    private static bool IsClothingRelatedMod(ModEntry mod)
    {
        if (mod.Categories == null || mod.Categories.Count == 0) return false;
        foreach (var cat in mod.Categories)
        {
            if (cat is "上衣" or "下装" or "套装" or "手部" or "脚部" or "头部" or "饰品")
                return true;
        }
        return false;
    }

}
