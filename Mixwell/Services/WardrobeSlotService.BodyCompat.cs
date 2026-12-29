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
    // ===================== 多体型识别与底模自动防冲突 =====================

    private const string UnknownBodyFamily = "Unknown";
    private const string UniversalBodyFamily = "Universal";

    private static string NormalizeBodyFamily(string? family)
    {
        if (string.IsNullOrWhiteSpace(family)) return UnknownBodyFamily;
        var trimmed = family.Trim();
        if (trimmed.Equals("Universal", StringComparison.OrdinalIgnoreCase)) return UniversalBodyFamily;
        if (trimmed.Equals("Bibo", StringComparison.OrdinalIgnoreCase) || trimmed.Equals("Bibo+", StringComparison.OrdinalIgnoreCase)
            || trimmed.Equals("Rue", StringComparison.OrdinalIgnoreCase) || trimmed.Equals("YAB", StringComparison.OrdinalIgnoreCase)
            || trimmed.Equals("Eve", StringComparison.OrdinalIgnoreCase) || trimmed.Equals("Lithe", StringComparison.OrdinalIgnoreCase)
            || trimmed.Equals("Neobelly", StringComparison.OrdinalIgnoreCase) || trimmed.Equals("Urs", StringComparison.OrdinalIgnoreCase)
            || trimmed.Equals("TRE", StringComparison.OrdinalIgnoreCase) || trimmed.Equals("Lavabod", StringComparison.OrdinalIgnoreCase)) return "Bibo";
        if (trimmed.Equals("Gen3", StringComparison.OrdinalIgnoreCase)) return "Gen3";
        if (trimmed.Equals("TBSE", StringComparison.OrdinalIgnoreCase)) return "TBSE";
        return UnknownBodyFamily;
    }

    private static bool IsExplicitBodyFamily(string normalizedFamily)
        => normalizedFamily == "Bibo" || normalizedFamily == "TRE" || normalizedFamily == "Gen3" || normalizedFamily == "TBSE";

    private Guid GetCurrentCollectionId() => _modSource.GetCurrentCollection()?.Id ?? Guid.Empty;

    /// <summary>只读：当前集合中已启用且优先级最高的底模家族；没有激活底模时返回 "Unknown"。</summary>
    public string GetCurrentActiveBodyFamily()
    {
        var active = FindActiveBaseBody(GetCurrentCollectionId());
        return NormalizeBodyFamily(active?.BodyFamily);
    }

    /// <summary>
    /// 只读：判断 Mod 是否与指定底模家族兼容。
    /// 没有体型关键词(Unknown)或已支持多家族(Universal)的 Mod 视为通用；目标家族未知/通用时不限制。
    /// </summary>
    public bool IsModCompatibleWithBodyFamily(ModEntry mod, string family)
        => IsModCompatibleWithBodyFamilyCore(mod, family);

    /// <summary>纯逻辑：判断 Mod 是否与指定底模家族兼容（供业务与单元测试共用）。</summary>
    public static bool IsModCompatibleWithBodyFamilyCore(ModEntry? mod, string? family)
    {
        if (mod == null) return false;
        var modFamily = NormalizeBodyFamily(mod.BodyFamily);
        if (modFamily == UnknownBodyFamily || modFamily == UniversalBodyFamily) return true;

        var targetFamily = NormalizeBodyFamily(family);
        if (targetFamily == UnknownBodyFamily || targetFamily == UniversalBodyFamily) return true;
        if (string.Equals(modFamily, targetFamily, StringComparison.OrdinalIgnoreCase)) return true;

        if (mod.OptionGroups != null)
        {
            foreach (var group in mod.OptionGroups)
            {
                if (group?.Options == null) continue;
                foreach (var option in group.Options)
                {
                    if (ModIndexService.TryDetectBodyInfo(option, out var optionFamily, out _) &&
                        string.Equals(optionFamily, targetFamily, StringComparison.OrdinalIgnoreCase))
                        return true;
                }
            }
        }
        return false;
    }

    public static string? GetCrossBodyFamilyWarning(ModEntry? candidate, ModEntry? lockedBodyMod, ModEntry? lockedLegsMod, WardrobeApplyScope targetScope)
    {
        if (targetScope is not (WardrobeApplyScope.Body or WardrobeApplyScope.Legs or WardrobeApplyScope.OutfitSet)) return null;
        var locked = lockedBodyMod ?? lockedLegsMod;
        if (candidate == null || locked == null) return null;
        var candidateFamily = NormalizeBodyFamily(candidate.BodyFamily);
        var lockedFamily = NormalizeBodyFamily(locked.BodyFamily);
        if (candidateFamily is UnknownBodyFamily or UniversalBodyFamily || lockedFamily is UnknownBodyFamily or UniversalBodyFamily) return null;
        if (IsModCompatibleWithBodyFamilyCore(candidate, lockedFamily)) return null;
        if (candidateFamily == lockedFamily) return null;
        var candidateName = candidateFamily == "Bibo" ? "Bibo+" : candidateFamily;
        return $"提示：此件为 {candidateName} 体系（当前已锁为 {lockedFamily}），腰/肤色可能有接缝";
    }

    private bool TryGetEffectiveModState(Guid colId, string dir, out bool enabled, out int priority, out Dictionary<string, List<string>>? settings)
    {
        if (_temporaryBodyMods.TryGetValue(dir, out var temp))
        {
            enabled = temp.Enabled;
            priority = temp.Priority;
            settings = temp.Settings;
            return true;
        }
        if (colId != Guid.Empty && _modSource.TryGetModSettings(colId, dir, out var liveEnabled, out var livePriority, out var liveSettings))
        {
            enabled = liveEnabled;
            priority = livePriority;
            settings = liveSettings;
            return true;
        }
        enabled = false;
        priority = 0;
        settings = null;
        return false;
    }

    private static bool IsBodyBaseCandidate(ModEntry? entry)
    {
        if (entry == null || string.IsNullOrWhiteSpace(entry.DirectoryName)) return false;
        if (IsSkeletonLikeMod(entry)) return false;
        if (entry.IsBaseBodyMod) return true;
        if (IsClothingRelatedMod(entry)) return false;
        bool hasBodyCategory = entry.Categories != null && entry.Categories.Contains("体型/皮肤");
        return (hasBodyCategory || LooksLikeBodyPack(entry)) && ProvidesBodyResource(entry);
    }

    private static bool IsSkeletonLikeMod(ModEntry? entry)
    {
        if (entry == null) return false;
        static bool HasSkeleton(string? value)
            => !string.IsNullOrWhiteSpace(value)
               && (value.Contains("skeleton", StringComparison.OrdinalIgnoreCase)
                   || value.Contains("骨骼", StringComparison.OrdinalIgnoreCase)
                   || value.Contains(".sklb", StringComparison.OrdinalIgnoreCase));
        if (HasSkeleton(entry.DirectoryName) || HasSkeleton(entry.DisplayName)) return true;
        if (entry.ReplacedGamePaths != null && entry.ReplacedGamePaths.Any(HasSkeleton)) return true;
        if (entry.Categories != null && entry.Categories.Any(HasSkeleton)) return true;
        return false;
    }

    private ModEntry? FindActiveBaseBody(Guid colId)
    {
        ModEntry? best = null;
        var bestPriority = int.MinValue;
        foreach (var entry in _indexService.GetAllEntriesSnapshot())
        {
            if (!IsBodyBaseCandidate(entry)) continue;
            if (!TryGetEffectiveModState(colId, entry!.DirectoryName, out var enabled, out var priority, out _)) continue;
            if (!enabled) continue;
            if (best == null || priority > bestPriority ||
                (priority == bestPriority && string.Compare(entry.DirectoryName, best.DirectoryName, StringComparison.OrdinalIgnoreCase) < 0))
            {
                best = entry;
                bestPriority = priority;
            }
        }
        return best;
    }

    private bool EnsureBaseBodyMatches(ModEntry mod, out string bodyNote, out List<(string Dir, TemporaryBodyAdjustment? Previous)> rollback)
    {
        bodyNote = string.Empty;
        rollback = new List<(string Dir, TemporaryBodyAdjustment? Previous)>();
        if (mod == null || IsBodyBaseCandidate(mod)) return false;

        var family = NormalizeBodyFamily(mod.BodyFamily);
        if (!IsExplicitBodyFamily(family)) return false;

        var colId = GetCurrentCollectionId();
        var active = FindActiveBaseBody(colId);
        var activeFamily = NormalizeBodyFamily(active?.BodyFamily);
        if (active != null && string.Equals(activeFamily, family, StringComparison.OrdinalIgnoreCase))
            return false;

        var allBases = new List<(ModEntry Entry, bool Enabled, int Priority)>();
        var maxEnabledPriority = int.MinValue;
        foreach (var entry in _indexService.GetAllEntriesSnapshot())
        {
            if (!IsBodyBaseCandidate(entry)) continue;
            TryGetEffectiveModState(colId, entry!.DirectoryName, out var enabled, out var priority, out _);
            allBases.Add((entry, enabled, priority));
            if (enabled && priority > maxEnabledPriority) maxEnabledPriority = priority;
        }

        var candidates = allBases
            .Where(b => string.Equals(NormalizeBodyFamily(b.Entry.BodyFamily), family, StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(b => b.Enabled)
            .ThenByDescending(b => b.Entry.IsBaseBodyMod)
            .ThenByDescending(b => b.Priority)
            .ThenBy(b => b.Entry.DisplayName ?? string.Empty, StringComparer.OrdinalIgnoreCase)
            .ThenBy(b => b.Entry.DirectoryName, StringComparer.OrdinalIgnoreCase)
            .ToList();
        if (candidates.Count == 0) return false;

        var target = candidates[0].Entry;
        var activationPriority = maxEnabledPriority == int.MinValue ? 1 : Math.Max(1, maxEnabledPriority + 1);

        var targetSettings = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        if (colId != Guid.Empty && _modSource.TryGetModSettings(colId, target.DirectoryName, out _, out _, out var targetLive) && targetLive != null)
            targetSettings = CloneSettings(targetLive);

        if (!_modSource.TrySetTemporaryModOnPlayer(target.DirectoryName, true, activationPriority, targetSettings))
        {
            _log.Warning($"[Mixwell] [衣橱散件] 自动启用目标底模的临时层失败：{target.DirectoryName}");
            return false;
        }
        RecordTemporaryBodyAdjustment(target.DirectoryName, new TemporaryBodyAdjustment { Enabled = true, Priority = activationPriority, Settings = targetSettings }, rollback);

        var targetPaths = new HashSet<string>(target.ReplacedGamePaths ?? new List<string>(), StringComparer.OrdinalIgnoreCase);
        if (targetPaths.Count > 0)
        {
            foreach (var (other, enabled, priority) in allBases)
            {
                if (!enabled) continue;
                if (string.Equals(other.DirectoryName, target.DirectoryName, StringComparison.OrdinalIgnoreCase)) continue;
                if (other.ReplacedGamePaths == null || other.ReplacedGamePaths.Count == 0) continue;
                if (!other.ReplacedGamePaths.Any(p => !string.IsNullOrEmpty(p) && targetPaths.Contains(p))) continue;
                if (_activeTempMods.Values.Contains(other.DirectoryName, StringComparer.OrdinalIgnoreCase)) continue;

                var otherSettings = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
                if (colId != Guid.Empty && _modSource.TryGetModSettings(colId, other.DirectoryName, out _, out _, out var otherLive) && otherLive != null)
                    otherSettings = CloneSettings(otherLive);

                if (_modSource.TrySetTemporaryModOnPlayer(other.DirectoryName, false, priority, otherSettings))
                    RecordTemporaryBodyAdjustment(other.DirectoryName, new TemporaryBodyAdjustment { Enabled = false, Priority = priority, Settings = otherSettings }, rollback);
                else
                    _log.Warning($"[Mixwell] [衣橱散件] 临时禁用冲突底模失败：{other.DirectoryName}");
            }
        }

        var targetName = string.IsNullOrWhiteSpace(target.DisplayName) ? target.DirectoryName : target.DisplayName;
        bodyNote = $"已自动匹配底模：{targetName}。";
        _log.Information($"[Mixwell] [衣橱散件] 自动切换底模 -> {target.DirectoryName} family={family} priority={activationPriority} previous={active?.DirectoryName ?? "none"}");
        return true;
    }

    private void RecordTemporaryBodyAdjustment(string dir, TemporaryBodyAdjustment adjustment, List<(string Dir, TemporaryBodyAdjustment? Previous)> rollback)
    {
        if (!rollback.Any(r => string.Equals(r.Dir, dir, StringComparison.OrdinalIgnoreCase)))
        {
            _temporaryBodyMods.TryGetValue(dir, out var previous);
            rollback.Add((dir, previous));
        }
        _temporaryBodyMods[dir] = adjustment;
    }

    private void RollbackTemporaryBodyAdjustments(List<(string Dir, TemporaryBodyAdjustment? Previous)>? rollback)
    {
        if (rollback == null || rollback.Count == 0) return;
        for (var i = rollback.Count - 1; i >= 0; i--)
        {
            var (dir, previous) = rollback[i];
            if (previous == null)
            {
                _modSource.TryRemoveTemporaryModOnPlayer(dir);
                _temporaryBodyMods.Remove(dir);
                continue;
            }
            if (_modSource.TrySetTemporaryModOnPlayer(dir, previous.Enabled, previous.Priority, CloneSettings(previous.Settings)))
                _temporaryBodyMods[dir] = previous;
            else
                _log.Warning($"[Mixwell] [衣橱散件] 底模临时层回滚失败：{dir}");
        }
    }

    private int RemoveTemporaryBodyAdjustments()
    {
        var warnings = 0;
        if (_temporaryBodyMods.Count == 0) return warnings;
        var protectedDirs = new HashSet<string>(_activeTempMods.Values, StringComparer.OrdinalIgnoreCase);
        foreach (var dir in _temporaryBodyMods.Keys.ToList())
        {
            if (protectedDirs.Contains(dir)) continue;
            _temporaryBodyMods.Remove(dir);
            if (!_modSource.IsAvailable) { warnings++; continue; }
            if (!_modSource.TryRemoveTemporaryModOnPlayer(dir)) warnings++;
        }
        return warnings;
    }

    private static string GetDefaultBodySubType(string family) => family switch
    {
        "Bibo" => "Bibo+",
        "TRE" => "TitanFirm",
        "Gen3" => "Gen3",
        "TBSE" => "TBSE",
        _ => string.Empty,
    };

    private static bool FillBodyOptionGroups(ModEntry mod, ModEntry? activeBase, Dictionary<string, List<string>> settings)
    {
        if (mod == null || activeBase == null || settings == null) return false;
        if (mod.OptionGroups == null || mod.OptionGroups.Count == 0) return false;

        var activeFamily = NormalizeBodyFamily(activeBase.BodyFamily);
        if (activeFamily == UnknownBodyFamily) return false;
        var activeSubType = (activeBase.BodySubType ?? string.Empty).Trim();
        var filled = false;

        foreach (var group in mod.OptionGroups)
        {
            if (group?.Options == null || group.Options.Count == 0 || string.IsNullOrWhiteSpace(group.GroupName)) continue;

            var optionHits = new List<(string Option, string Family, string SubType)>();
            foreach (var option in group.Options)
            {
                if (string.IsNullOrWhiteSpace(option)) continue;
                if (ModIndexService.TryDetectBodyInfo(option, out var optionFamily, out var optionSubType))
                    optionHits.Add((option, optionFamily, optionSubType));
            }
            if (optionHits.Count == 0) continue;

            if (settings.TryGetValue(group.GroupName, out var existing) && existing != null && existing.Count > 0)
                continue;

            string? chosen = null;
            if (activeSubType.Length > 0)
            {
                foreach (var hit in optionHits)
                {
                    if (string.Equals(hit.SubType, activeSubType, StringComparison.OrdinalIgnoreCase))
                    {
                        chosen = hit.Option;
                        break;
                    }
                }
            }
            if (chosen == null && IsExplicitBodyFamily(activeFamily))
            {
                var sameFamily = optionHits.Where(h => string.Equals(h.Family, activeFamily, StringComparison.OrdinalIgnoreCase)).ToList();
                if (sameFamily.Count > 0)
                {
                    var defaultSubType = GetDefaultBodySubType(activeFamily);
                    foreach (var hit in sameFamily)
                    {
                        if (string.Equals(hit.SubType, defaultSubType, StringComparison.OrdinalIgnoreCase))
                        {
                            chosen = hit.Option;
                            break;
                        }
                    }
                    chosen ??= sameFamily[0].Option;
                }
            }

            if (chosen == null) continue;
            settings[group.GroupName] = new List<string> { chosen };
            filled = true;
        }
        return filled;
    }

    private void RematchActiveTemporaryClothingBodyOptions(string? skipDir)
    {
        if (_activeTempMods.Count == 0) return;
        var colId = GetCurrentCollectionId();
        var activeBase = FindActiveBaseBody(colId);
        if (activeBase == null) return;

        var snapshot = _indexService.GetAllEntriesSnapshot();
        foreach (var dir in _activeTempMods.Values.Distinct(StringComparer.OrdinalIgnoreCase).ToList())
        {
            if (string.Equals(dir, skipDir, StringComparison.OrdinalIgnoreCase)) continue;
            ModEntry? entry = null;
            foreach (var candidate in snapshot)
            {
                if (candidate != null && string.Equals(candidate.DirectoryName, dir, StringComparison.OrdinalIgnoreCase))
                {
                    entry = candidate;
                    break;
                }
            }
            if (entry == null || entry.IsBaseBodyMod) continue;

            var settings = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
            if (colId != Guid.Empty && _modSource.TryGetModSettings(colId, dir, out _, out _, out var liveSettings) && liveSettings != null)
                settings = CloneSettings(liveSettings);

            if (!FillBodyOptionGroups(entry, activeBase, settings)) continue;
            if (_modSource.TrySetTemporaryModOnPlayer(dir, true, ComputeTemporaryPriority(entry), settings))
                _log.Information($"[Mixwell] [衣橱散件] 底模变化后重匹配临时服装体型选项：{dir} -> {activeBase.BodyFamily}/{activeBase.BodySubType}");
            else
                _log.Warning($"[Mixwell] [衣橱散件] 底模变化后重匹配临时服装体型选项失败：{dir}");
        }
    }

}
