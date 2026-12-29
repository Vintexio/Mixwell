using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Newtonsoft.Json.Linq;
using ModAtlas.Core.Models;

namespace ModAtlas.Services;

/// <summary>Resolves and safely narrows a Penumbra mod to one equipment slot.</summary>
public sealed class SlotIsolationBuilder
{
    private static readonly IReadOnlyDictionary<EquipSlot, string> Suffixes = new Dictionary<EquipSlot, string>
    {
        [EquipSlot.Head] = "_met.mdl", [EquipSlot.Body] = "_top.mdl", [EquipSlot.Hands] = "_glv.mdl",
        [EquipSlot.Legs] = "_dwn.mdl", [EquipSlot.Feet] = "_sho.mdl", [EquipSlot.Ears] = "_ear.mdl",
        [EquipSlot.Neck] = "_nek.mdl", [EquipSlot.Wrists] = "_wrs.mdl", [EquipSlot.RFinger] = "_rir.mdl", [EquipSlot.LFinger] = "_ril.mdl",
    };

    public Dictionary<string, string> Resolve(string modDir, IReadOnlyDictionary<string, List<string>>? optionSnapshot = null)
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (string.IsNullOrWhiteSpace(modDir) || !Directory.Exists(modDir)) return result;

        var metaPath = Path.Combine(modDir, "meta.json");
        bool loadedFromMeta = false;
        if (File.Exists(metaPath))
        {
            try
            {
                var root = JObject.Parse(File.ReadAllText(metaPath));
                if (root["DefaultData"] is JObject defaultData)
                {
                    CollectFilesObject(defaultData["Files"] as JObject, result, modDir);
                    loadedFromMeta = true;
                }
                if (root["Groups"] is JArray groups)
                {
                    foreach (var grp in groups.OfType<JObject>())
                        ApplyGroupObject(grp, optionSnapshot, result, modDir);
                    loadedFromMeta = true;
                }
            }
            catch { }
        }

        if (!loadedFromMeta)
        {
            var defaultModPath = Path.Combine(modDir, "default_mod.json");
            if (File.Exists(defaultModPath))
            {
                try
                {
                    var defObj = JObject.Parse(File.ReadAllText(defaultModPath));
                    CollectFilesObject(defObj["Files"] as JObject, result, modDir);
                }
                catch { }
            }
            try
            {
                foreach (var grpFile in Directory.EnumerateFiles(modDir, "group_*.json", SearchOption.TopDirectoryOnly).OrderBy(p => p, StringComparer.OrdinalIgnoreCase))
                {
                    try
                    {
                        var grpObj = JObject.Parse(File.ReadAllText(grpFile));
                        ApplyGroupObject(grpObj, optionSnapshot, result, modDir);
                    }
                    catch { }
                }
            }
            catch { }
        }

        return result.Where(p => File.Exists(p.Value)).ToDictionary(p => p.Key, p => p.Value, StringComparer.OrdinalIgnoreCase);
    }

    private static void ApplyGroupObject(JObject grp, IReadOnlyDictionary<string, List<string>>? optionSnapshot, IDictionary<string, string> result, string modDir)
    {
        if (grp["Options"] is not JArray options || options.Count == 0) return;
        var grpName = grp.Value<string>("Name") ?? string.Empty;
        var grpType = grp.Value<string>("Type") ?? "Single";
        List<string>? selected = null;
        if (optionSnapshot != null && !string.IsNullOrWhiteSpace(grpName))
        {
            if (!optionSnapshot.TryGetValue(grpName, out selected))
            {
                var match = optionSnapshot.FirstOrDefault(x => string.Equals(x.Key, grpName, StringComparison.OrdinalIgnoreCase));
                selected = match.Key == null ? null : match.Value;
            }
        }

        if (selected != null && selected.Count > 0)
        {
            var set = new HashSet<string>(selected, StringComparer.OrdinalIgnoreCase);
            foreach (var opt in options.OfType<JObject>())
            {
                var optName = opt.Value<string>("Name") ?? string.Empty;
                if (set.Contains(optName))
                    CollectFilesObject(opt["Files"] as JObject, result, modDir);
            }
            return;
        }

        if (grpType.Equals("Single", StringComparison.OrdinalIgnoreCase))
        {
            var defaultIdx = grp.Value<int?>("DefaultSettings") ?? 0;
            var opt = (defaultIdx >= 0 && defaultIdx < options.Count ? options[defaultIdx] : options[0]) as JObject;
            if (opt != null) CollectFilesObject(opt["Files"] as JObject, result, modDir);
        }
    }

    private static void CollectFilesObject(JObject? files, IDictionary<string, string> result, string modDir)
    {
        if (files == null) return;
        foreach (var file in files.Properties())
        {
            var relative = file.Value.Value<string>();
            if (!string.IsNullOrWhiteSpace(relative))
                result[file.Name] = Path.IsPathRooted(relative) ? relative : Path.Combine(modDir, relative.Replace('/', Path.DirectorySeparatorChar));
        }
    }

    public static Dictionary<string, string> FilterSlotFiles(IReadOnlyDictionary<string, string> allResolvedFiles, EquipSlot targetSlot)
    {
        var output = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (allResolvedFiles == null || !Suffixes.TryGetValue(targetSlot, out var suffix)) return output;
        foreach (var pair in allResolvedFiles)
        {
            var game = (pair.Key ?? string.Empty).Replace('\\', '/').ToLowerInvariant();
            var disk = pair.Value;
            if (string.IsNullOrWhiteSpace(disk)) continue;
            if (IsForbidden(game)) continue;
            if (game.EndsWith(".mdl", StringComparison.OrdinalIgnoreCase))
            {
                if (!game.EndsWith(suffix, StringComparison.OrdinalIgnoreCase)) continue;
            }
            else if (!game.EndsWith(".mtrl", StringComparison.OrdinalIgnoreCase) && !game.EndsWith(".tex", StringComparison.OrdinalIgnoreCase)) continue;
            if (!string.IsNullOrWhiteSpace(pair.Key)) output[pair.Key] = disk;
        }
        return output;
    }

    private static bool IsForbidden(string path)
    {
        if (path.Contains(".sklb", StringComparison.OrdinalIgnoreCase) || path.EndsWith(".pap", StringComparison.OrdinalIgnoreCase) || path.EndsWith(".tmb", StringComparison.OrdinalIgnoreCase) || path.EndsWith(".avfx", StringComparison.OrdinalIgnoreCase)) return true;
        if (path.Contains("bibo", StringComparison.OrdinalIgnoreCase) || path.Contains("gen3", StringComparison.OrdinalIgnoreCase) || path.Contains("tbse", StringComparison.OrdinalIgnoreCase) || path.Contains("body_", StringComparison.OrdinalIgnoreCase) || path.Contains("_b0001_", StringComparison.OrdinalIgnoreCase)) return true;
        if (path.Contains("chara/human/", StringComparison.OrdinalIgnoreCase) && new[] { "/body/", "/face/", "/hair/", "/tail/", "/skeleton/" }.Any(path.Contains)) return true;
        return false;
    }
}
