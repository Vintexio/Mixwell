using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Dalamud.Plugin.Services;
using ModAtlas.Core.Interfaces;
using ModAtlas.Core.Models;
using SharpCompress.Archives;
using SharpCompress.Common;

namespace ModAtlas.Services;

/// <summary>
/// 下载目录收件箱（Inbox）监控服务：
/// 检测新增 .pmp / .ttmp2 / .zip / .7z / .rar，支持多体型防呆勾选导入与自动提取压缩包内预览图。
/// </summary>
public sealed class InboxWatcherService : IDisposable
{
    private static readonly HashSet<string> DirectModExts = new(StringComparer.OrdinalIgnoreCase) { ".pmp", ".ttmp2" };
    private static readonly HashSet<string> ArchiveExts = new(StringComparer.OrdinalIgnoreCase) { ".zip", ".7z", ".rar" };
    private static readonly HashSet<string> ImageExts = new(StringComparer.OrdinalIgnoreCase) { ".png", ".jpg", ".jpeg", ".webp" };

    private readonly Configuration _config;
    private readonly IModSourceAdapter _modSource;
    private readonly ModIndexService _indexService;
    private readonly PreviewCacheService _previewCache;
    private readonly IPluginLog _log;
    private readonly string _extractTempDir;
    private readonly List<FileSystemWatcher> _watchers = new();
    private readonly object _watcherLock = new();

    private readonly object _lock = new();
    private readonly List<InboxItem> _pendingItems = new();

    public IReadOnlyList<InboxItem> PendingItems
    {
        get { lock (_lock) return _pendingItems.ToList(); }
    }

    public int PendingCount
    {
        get { lock (_lock) return _pendingItems.Count; }
    }

    public InboxWatcherService(
        Configuration config,
        IModSourceAdapter modSource,
        ModIndexService indexService,
        PreviewCacheService previewCache,
        IPluginLog log,
        string dataDirectory)
    {
        _config = config;
        _modSource = modSource;
        _indexService = indexService;
        _previewCache = previewCache;
        _log = log;
        _extractTempDir = Path.Combine(dataDirectory, "inbox_temp");
        Directory.CreateDirectory(_extractTempDir);

        RestartWatchers();
    }

    public void RestartWatchers()
    {
        lock (_watcherLock)
        {
            foreach (var w in _watchers)
            {
                w.EnableRaisingEvents = false;
                w.Dispose();
            }
            _watchers.Clear();

            if (!_config.EnableInboxWatcher) return;

            foreach (var dir in _config.InboxWatchPaths.Distinct(StringComparer.OrdinalIgnoreCase))
            {
                if (string.IsNullOrWhiteSpace(dir) || !Directory.Exists(dir))
                    continue;

                try
                {
                    var watcher = new FileSystemWatcher(dir)
                    {
                        IncludeSubdirectories = false,
                        NotifyFilter = NotifyFilters.FileName | NotifyFilters.CreationTime | NotifyFilters.LastWrite
                    };
                    watcher.Created += (_, e) => OnFileDetected(e.FullPath);
                    watcher.Renamed += (_, e) => OnFileDetected(e.FullPath);
                    watcher.EnableRaisingEvents = true;
                    _watchers.Add(watcher);
                }
                catch (Exception ex)
                {
                    _log.Warning($"[Mixwell] 监听目录失败 ({dir})：{ex.Message}");
                }
            }
        }
    }

    private void OnFileDetected(string filePath)
    {
        var ext = Path.GetExtension(filePath);
        if (!DirectModExts.Contains(ext) && !ArchiveExts.Contains(ext))
            return;

        Task.Run(async () =>
        {
            // 等待浏览器下载落盘完成
            await Task.Delay(1500);
            if (!File.Exists(filePath)) return;

            InspectAndEnqueue(filePath);
        });
    }

    public void InspectAndEnqueue(string filePath)
    {
        try
        {
            var ext = Path.GetExtension(filePath);
            var item = new InboxItem
            {
                SourceFilePath = filePath,
                FileName = Path.GetFileName(filePath),
                IsArchive = ArchiveExts.Contains(ext)
            };

            if (DirectModExts.Contains(ext))
            {
                item.Variants.Add(new InboxPackageVariant
                {
                    EntryPath = filePath,
                    DisplayName = Path.GetFileName(filePath),
                    Selected = true
                });

                if (_config.AutoImportSinglePmp && ext.Equals(".pmp", StringComparison.OrdinalIgnoreCase))
                {
                    ImportSelected(item);
                    return;
                }
            }
            else if (ArchiveExts.Contains(ext))
            {
                using var archive = ArchiveFactory.Open(filePath);
                foreach (var entry in archive.Entries.Where(e => !e.IsDirectory))
                {
                    var key = entry.Key ?? string.Empty;
                    var eExt = Path.GetExtension(key);
                    if (DirectModExts.Contains(eExt))
                    {
                        item.Variants.Add(new InboxPackageVariant
                        {
                            EntryPath = key,
                            DisplayName = Path.GetFileName(key),
                            Selected = item.Variants.Count == 0 // 多体型包默认仅勾第一个防呆
                        });
                    }
                    else if (ImageExts.Contains(eExt))
                    {
                        item.EmbeddedImageEntries.Add(key);
                    }
                }

                // 忽略不含任何 FF14 Mod 包的普通压缩包
                if (item.Variants.Count == 0)
                    return;
            }

            lock (_lock)
            {
                if (_pendingItems.Any(x => x.SourceFilePath.Equals(filePath, StringComparison.OrdinalIgnoreCase)))
                    return;
                _pendingItems.Insert(0, item);
            }
        }
        catch (Exception ex)
        {
            _log.Debug($"[Mixwell] 检查收件箱文件失败 ({filePath})：{ex.Message}");
        }
    }

    public void IgnoreItem(string itemId)
    {
        lock (_lock)
        {
            _pendingItems.RemoveAll(x => x.Id == itemId);
        }
    }

    public string ImportSelected(InboxItem item)
    {
        var selected = item.Variants.Where(v => v.Selected).ToList();
        if (selected.Count == 0)
            return "请至少勾选一个要导入的 Mod 文件。";

        int ok = 0;
        var extractedImages = new List<string>();
        var sessionDir = Path.Combine(_extractTempDir, item.Id);
        Directory.CreateDirectory(sessionDir);

        try
        {
            if (!item.IsArchive)
            {
                if (_modSource.TryInstallMod(item.SourceFilePath))
                    ok++;
            }
            else
            {
                using var archive = ArchiveFactory.Open(item.SourceFilePath);
                foreach (var entry in archive.Entries.Where(e => !e.IsDirectory))
                {
                    var key = entry.Key ?? string.Empty;
                    if (selected.Any(v => v.EntryPath.Equals(key, StringComparison.OrdinalIgnoreCase)))
                    {
                        var dest = Path.Combine(sessionDir, Path.GetFileName(key));
                        entry.WriteToFile(dest, new ExtractionOptions { Overwrite = true });
                        if (_modSource.TryInstallMod(dest))
                            ok++;
                    }
                    else if (item.EmbeddedImageEntries.Contains(key, StringComparer.OrdinalIgnoreCase) && extractedImages.Count < 3)
                    {
                        var imgDest = Path.Combine(sessionDir, Path.GetFileName(key));
                        entry.WriteToFile(imgDest, new ExtractionOptions { Overwrite = true });
                        extractedImages.Add(imgDest);
                    }
                }
            }

            if (ok > 0)
            {
                IgnoreItem(item.Id);
                _indexService.StartBackgroundScan(forceFullRescan: false);

                // 如果有包内附带图，尝试按文件名匹配绑定到最新导入的 Mod
                if (extractedImages.Count > 0)
                {
                    var guessModName = Path.GetFileNameWithoutExtension(selected[0].DisplayName);
                    foreach (var img in extractedImages)
                        _previewCache.SaveResizedThumbnailFromFile(guessModName, img);
                }

                return $"已向 Penumbra 导入 {ok} 个 Mod 包" + (extractedImages.Count > 0 ? $"，并提取 {extractedImages.Count} 张预览图。" : "。");
            }

            return "Penumbra 导入未返回成功（请确认 Penumbra 已开启且路径有效）。";
        }
        catch (Exception ex)
        {
            _log.Warning(ex, "[Mixwell] 收件箱导入失败");
            return $"导入失败：{ex.Message}";
        }
    }

    public void Dispose()
    {
        lock (_watcherLock)
        {
            foreach (var w in _watchers)
            {
                w.EnableRaisingEvents = false;
                w.Dispose();
            }
            _watchers.Clear();
        }
    }
}
