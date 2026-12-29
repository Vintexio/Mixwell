using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Dalamud.Interface.Textures;
using Dalamud.Interface.Textures.TextureWraps;
using Dalamud.Plugin.Services;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.Processing;
using SharpImage = SixLabors.ImageSharp.Image;
using SharpResizeOptions = SixLabors.ImageSharp.Processing.ResizeOptions;
using SharpResizeMode = SixLabors.ImageSharp.Processing.ResizeMode;
using SharpSize = SixLabors.ImageSharp.Size;

namespace ModAtlas.Services;

/// <summary>
/// 缩略图磁盘缓存 + 严格 LRU 显存纹理池（确保 1800+ Mod 不卡顿、不爆 VRAM）
/// 同时负责一级自带图提取、二级游戏截图裁切、三级剪贴板贴图，以及封面屏蔽与部位标签。
/// </summary>
public sealed class PreviewCacheService : IDisposable
{
    public const string FullSlotTag = "full";

    private readonly Configuration _config;
    private readonly ITextureProvider? _textureProvider;
    private readonly IPluginLog? _log;
    private readonly string _thumbDir;
    private readonly string _thumbDirPrefix;
    private readonly string _metaIndexPath;
    private readonly Action? _saveConfig;

    private readonly object _configLock = new();
    private readonly Dictionary<string, string> _metaTags = new(StringComparer.OrdinalIgnoreCase);
    private readonly object _lruLock = new();
    private readonly Dictionary<string, LinkedListNode<(string Path, ISharedImmediateTexture Texture)>> _lruMap = new(StringComparer.OrdinalIgnoreCase);
    private readonly LinkedList<(string Path, ISharedImmediateTexture Texture)> _lruList = new();
    private readonly ConcurrentDictionary<string, byte> _pendingImports = new(StringComparer.OrdinalIgnoreCase);
    private long _fileSequence;
    private long _revision = 1;

    /// <summary>封面索引版本号：每次新增/删除/屏蔽/置顶封面或清理缓存时递增。</summary>
    public long Revision => Interlocked.Read(ref _revision);

    public void BumpRevision() => Interlocked.Increment(ref _revision);

    public int CachedTextureCount
    {
        get { lock (_lruLock) return _lruList.Count; }
    }

    /// <summary>缩略图磁盘缓存目录绝对路径。</summary>
    public string ThumbnailDirectory => _thumbDir;

    /// <summary>统计缩略图目录中的图片文件数量与总字节数。</summary>
    public (int FileCount, long TotalBytes) GetDiskCacheStats()
    {
        int count = 0;
        long bytes = 0;
        try
        {
            if (!Directory.Exists(_thumbDir)) return (0, 0);
            foreach (var file in Directory.EnumerateFiles(_thumbDir))
            {
                var ext = Path.GetExtension(file);
                if (!ext.Equals(".jpg", StringComparison.OrdinalIgnoreCase)
                    && !ext.Equals(".jpeg", StringComparison.OrdinalIgnoreCase)
                    && !ext.Equals(".png", StringComparison.OrdinalIgnoreCase)
                    && !ext.Equals(".webp", StringComparison.OrdinalIgnoreCase))
                    continue;
                try
                {
                    bytes += new FileInfo(file).Length;
                    count++;
                }
                catch { }
            }
        }
        catch { }
        return (count, bytes);
    }

    /// <summary>
    /// 清理无效或孤立的缩略图文件与元数据：
    /// 1) 清理 ModPreviewFiles 中磁盘已不存在的断链；
    /// 2) 删除缩略图目录中未被 ModPreviewFiles / Presets / CharacterCards 引用的孤立图片文件；
    /// 3) 清理 PreviewMetaTags 中对应的无效记录。
    /// </summary>
    public (int DeletedFiles, int PrunedMetaEntries, long FreedBytes) CleanupOrphanThumbnails()
    {
        int deletedFiles = 0;
        int prunedMeta = 0;
        long freedBytes = 0;
        bool changed = false;

        var referenced = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        lock (_configLock)
        {
            foreach (var kv in _config.ModPreviewFiles.ToList())
            {
                var list = kv.Value;
                if (list == null)
                {
                    _config.ModPreviewFiles.Remove(kv.Key);
                    changed = true;
                    continue;
                }
                int before = list.Count;
                list.RemoveAll(p => string.IsNullOrWhiteSpace(p) || !File.Exists(p));
                if (list.Count != before) changed = true;
                if (list.Count == 0)
                {
                    _config.ModPreviewFiles.Remove(kv.Key);
                    changed = true;
                }
                else
                {
                    foreach (var p in list)
                    {
                        var norm = NormalizePath(p);
                        if (norm.Length > 0) referenced.Add(norm);
                    }
                }
            }

            if (_config.Presets != null)
            {
                foreach (var p in _config.Presets)
                {
                    if (p == null || string.IsNullOrWhiteSpace(p.CoverImagePath)) continue;
                    var norm = NormalizePath(p.CoverImagePath);
                    if (norm.Length > 0) referenced.Add(norm);
                }
            }

            if (_config.CharacterCards != null)
            {
                foreach (var c in _config.CharacterCards)
                {
                    if (c == null || string.IsNullOrWhiteSpace(c.CoverImagePath)) continue;
                    var norm = NormalizePath(c.CoverImagePath);
                    if (norm.Length > 0) referenced.Add(norm);
                }
            }

            if (Directory.Exists(_thumbDir))
            {
                foreach (var file in Directory.EnumerateFiles(_thumbDir))
                {
                    var ext = Path.GetExtension(file);
                    if (!ext.Equals(".jpg", StringComparison.OrdinalIgnoreCase)
                        && !ext.Equals(".jpeg", StringComparison.OrdinalIgnoreCase)
                        && !ext.Equals(".png", StringComparison.OrdinalIgnoreCase)
                        && !ext.Equals(".webp", StringComparison.OrdinalIgnoreCase))
                        continue;

                    var norm = NormalizePath(file);
                    if (referenced.Contains(norm)) continue;

                    long len = 0;
                    try { len = new FileInfo(file).Length; } catch { }
                    try
                    {
                        RemoveFromLru(file);
                        File.Delete(file);
                        deletedFiles++;
                        freedBytes += len;
                        changed = true;
                    }
                    catch { }
                }
            }

            foreach (var key in _metaTags.Keys.ToList())
            {
                var norm = NormalizePath(key);
                if (!File.Exists(key) || (IsCacheFile(key) && !referenced.Contains(norm)))
                {
                    if (_metaTags.Remove(key))
                    {
                        prunedMeta++;
                        changed = true;
                    }
                }
            }
            if (changed)
                SaveMetaIndexLocked();
        }

        if (changed)
            PersistConfig();

        return (deletedFiles, prunedMeta, freedBytes);
    }

    public PreviewCacheService(Configuration config, ITextureProvider textureProvider, IPluginLog log, string dataDirectory, Action? saveConfig = null)
    {
        _config = config;
        _textureProvider = textureProvider;
        _log = log;
        _saveConfig = saveConfig;
        _thumbDir = Path.GetFullPath(Path.Combine(dataDirectory, "thumbnails"));
        _thumbDirPrefix = _thumbDir.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
        _metaIndexPath = Path.Combine(_thumbDir, "index.json");
        Directory.CreateDirectory(_thumbDir);

        bool migratedFromConfig;
        lock (_configLock)
        {
            migratedFromConfig = LoadAndMigrateMetaIndexLocked();
            NormalizeConfigLocked();
            SaveMetaIndexLocked();
        }
        if (migratedFromConfig)
            PersistConfig();
        CleanupLegacyNormalMapThumbnailsAsync();
    }

    public List<string> GetPreviewPaths(string modDir)
    {
        lock (_configLock)
        {
            return GetPreviewPathsLocked(modDir);
        }
    }

    private List<string> GetPreviewPathsLocked(string modDir)
    {
        if (string.IsNullOrWhiteSpace(modDir)) return new List<string>();
        if (_config.ModPreviewFiles.TryGetValue(modDir, out var list) && list is { Count: > 0 })
            return list.Where(p => !string.IsNullOrWhiteSpace(p) && File.Exists(p)).ToList();
        return new List<string>();
    }

    public bool HasAnyPreview(string modDir) => GetPreviewPaths(modDir).Count > 0;
    public bool SetPreferredPreview(string modDir, string previewPath)
    {
        if (string.IsNullOrWhiteSpace(modDir) || string.IsNullOrWhiteSpace(previewPath)) return false;
        lock (_configLock)
        {
            NormalizeConfigLocked();
            if (!_config.ModPreviewFiles.TryGetValue(modDir, out var list) || list == null) return false;
            var existing = list.FirstOrDefault(p => string.Equals(NormalizePath(p), NormalizePath(previewPath), StringComparison.OrdinalIgnoreCase));
            if (existing == null) return false;
            list.Remove(existing);
            list.Insert(0, existing);
            SaveMetaIndexLocked();
            PersistConfig();
            return true;
        }
    }

    /// <summary>
    /// 按 LRU 策略获取 ImGui 可绘制纹理，超出显存上限自动淘汰最久未用的条目。
    /// </summary>
    public IDalamudTextureWrap? GetThumbnailWrap(string filePath)
    {
        if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath))
            return null;

        ISharedImmediateTexture shared;
        lock (_lruLock)
        {
            if (_lruMap.TryGetValue(filePath, out var existing))
            {
                _lruList.Remove(existing);
                _lruList.AddFirst(existing);
                shared = existing.Value.Texture;
            }
            else
            {
            if (_textureProvider == null) return null;
            shared = _textureProvider.GetFromFile(filePath);
                var node = new LinkedListNode<(string, ISharedImmediateTexture)>((filePath, shared));
                _lruList.AddFirst(node);
                _lruMap[filePath] = node;

                int limit = Math.Clamp(_config.MaxCachedTextures, 16, 256);
                while (_lruList.Count > limit)
                {
                    var last = _lruList.Last!;
                    _lruList.RemoveLast();
                    _lruMap.Remove(last.Value.Path);
                }
            }
        }

        return shared.GetWrapOrDefault();
    }

    /// <summary>
    /// 后台将原图缩放压缩为轻量 PNG 缩略图并绑定到指定 Mod（一级自动提图）。
    /// 已屏蔽来源在排队前、任务执行时、落盘绑定前都会检查，绝不重新提取。
    /// </summary>
    public void EnsureEmbeddedThumbnailsAsync(string modDir, IReadOnlyList<string> sourceImages, string? slotTag = null)
    {
        if (string.IsNullOrWhiteSpace(modDir) || sourceImages == null || sourceImages.Count == 0 || HasAnyPreview(modDir))
            return;

        if (!sourceImages.Take(3).Any(src => !string.IsNullOrWhiteSpace(src) && !IsHiddenSource(src)))
            return;

        if (!_pendingImports.TryAdd(modDir, 0))
            return;

        var normalizedSlot = NormalizePreviewSlotTag(slotTag);
        // 拷贝列表快照，避免调用方随后清空/修改原集合。
        var sources = sourceImages.Take(3).ToList();
        Task.Run(() =>
        {
            try
            {
                foreach (var src in sources)
                {
                    if (IsHiddenSource(src)) continue;
                    SaveResizedThumbnailFromFile(modDir, src, "embedded", normalizedSlot);
                }
            }
            catch (Exception ex)
            {
                _log?.Debug($"[Mixwell] 提取自带图失败 ({modDir})：{ex.Message}");
            }
            finally
            {
                _pendingImports.TryRemove(modDir, out _);
            }
        });
    }

    /// <summary>缩放并缓存一张图片。sourceKind: embedded（默认，可被屏蔽）/capture/clipboard。</summary>
    public string? SaveResizedThumbnailFromFile(string modDir, string sourceFilePath, string sourceKind = "embedded", string? slotTag = null)
    {
        if (string.IsNullOrWhiteSpace(modDir) || string.IsNullOrWhiteSpace(sourceFilePath) || !File.Exists(sourceFilePath)) return null;
        var isEmbedded = string.Equals(sourceKind, "embedded", StringComparison.OrdinalIgnoreCase);
        var origin = isEmbedded ? NormalizePath(sourceFilePath) : null;
        if (origin != null && IsHiddenSource(origin)) return null;
        try
        {
            using var img = SharpImage.Load(sourceFilePath);
            if (isEmbedded && (img.Width < 180 || img.Height < 180 || (double)img.Width / img.Height > 3.5 || (double)img.Width / img.Height < 0.28)) return null;
            return SaveResizedImage(modDir, img, sourceKind, slotTag, origin);
        }
        catch (Exception ex)
        {
            _log?.Warning($"[Mixwell] 缩放封面失败 ({sourceFilePath})：{ex.Message}");
            return null;
        }
    }

    /// <summary>
    /// 三级兜底：从 Windows 剪贴板（Ctrl+V）读取图片并保存为封面。
    /// </summary>
    public bool TryPasteFromClipboard(string modDir, out string message, string? slotTag = null)
    {
        try
        {
            if (!System.Windows.Forms.Clipboard.ContainsImage())
            {
                message = "剪贴板中没有图片，请先复制一张图片后再点粘贴。";
                return false;
            }

            using var bmp = System.Windows.Forms.Clipboard.GetImage();
            if (bmp == null)
            {
                message = "无法读取剪贴板图片。";
                return false;
            }

            using var ms = new MemoryStream();
            bmp.Save(ms, ImageFormat.Png);
            ms.Position = 0;

            using var img = SharpImage.Load(ms);
            var saved = SaveResizedImage(modDir, img, "clipboard", slotTag, null);
            message = saved != null ? "已从剪贴板保存并绑定封面！" : "保存剪贴板图片失败。";
            return saved != null;
        }
        catch (Exception ex)
        {
            message = $"剪贴板贴图异常：{ex.Message}";
            return false;
        }
    }

    /// <summary>检查当前游戏主窗口是否可安全抓拍（未最小化且处于前台）。</summary>
    public static bool CheckGameWindowCapturable(out IntPtr gameHwnd, out string failureReason)
    {
        gameHwnd = IntPtr.Zero;
        failureReason = string.Empty;
        try
        {
            gameHwnd = Process.GetCurrentProcess().MainWindowHandle;
            if (gameHwnd == IntPtr.Zero)
            {
                failureReason = "未检测到游戏主窗口句柄";
                return false;
            }
            if (IsIconic(gameHwnd))
            {
                failureReason = "游戏窗口当前处于最小化状态，无法抓拍画面";
                return false;
            }
            var fgHwnd = GetForegroundWindow();
            if (fgHwnd != IntPtr.Zero && fgHwnd != gameHwnd)
            {
                failureReason = "游戏窗口当前不在前台（可能被其他窗口遮挡），请先切回游戏窗口";
                return false;
            }
            return true;
        }
        catch (Exception ex)
        {
            failureReason = $"检测游戏窗口状态异常：{ex.Message}";
            return false;
        }
    }

    /// <summary>
    /// 二级自动拍图：截取当前游戏窗口中心角色区域并保存为轻量封面。
    /// </summary>
    public bool TryCaptureGameWindowCenter(string modDir, out string? savedPath, string? slotTag = null)
        => TryCaptureGameWindowCenter(modDir, out savedPath, slotTag, out _);

    /// <summary>
    /// 二级自动拍图（带明确失败原因）：抓拍前检查游戏窗口是否最小化或不在前台。
    /// </summary>
    public bool TryCaptureGameWindowCenter(string modDir, out string? savedPath, string? slotTag, out string? failureReason)
    {
        savedPath = null;
        failureReason = null;
        try
        {
            if (!CheckGameWindowCapturable(out var hwnd, out var checkReason))
            {
                failureReason = checkReason;
                _log?.Warning($"[Mixwell] 跳过窗口抓拍（{modDir}）：{checkReason}");
                return false;
            }
            if (!GetWindowRect(hwnd, out var rect))
            {
                failureReason = "无法读取游戏窗口矩形区域";
                return false;
            }

            int winW = rect.Right - rect.Left;
            int winH = rect.Bottom - rect.Top;
            if (winW < 200 || winH < 200)
            {
                failureReason = $"游戏窗口尺寸异常（{winW}×{winH}）";
                return false;
            }

            float wRatio = Math.Clamp(_config.CaptureCropWidthRatio, 0.2f, 1.0f);
            float hRatio = Math.Clamp(_config.CaptureCropHeightRatio, 0.2f, 1.0f);

            int cropW = (int)(winW * wRatio);
            int cropH = (int)(winH * hRatio);
            int startX = rect.Left + (winW - cropW) / 2;
            int startY = rect.Top + (winH - cropH) / 2;

            using var bitmap = new Bitmap(cropW, cropH, PixelFormat.Format32bppArgb);
            using (var g = Graphics.FromImage(bitmap))
            {
                g.CopyFromScreen(startX, startY, 0, 0, new System.Drawing.Size(cropW, cropH), CopyPixelOperation.SourceCopy);
            }

            using var ms = new MemoryStream();
            bitmap.Save(ms, ImageFormat.Png);
            ms.Position = 0;

            using var img = SharpImage.Load(ms);
            savedPath = SaveResizedImage(modDir, img, "capture", slotTag, null);
            if (savedPath == null)
            {
                failureReason = "保存截屏缩略图失败";
                return false;
            }
            return true;
        }
        catch (Exception ex)
        {
            failureReason = $"截取游戏画面异常：{ex.Message}";
            _log?.Warning($"[Mixwell] 截取游戏画面失败：{ex.Message}");
            return false;
        }
    }

    private static readonly Regex ScreenShotDirRegex = new(@"^\s*ScreenShotDir\s+""([^""]+)""", RegexOptions.Multiline | RegexOptions.Compiled);
    private static readonly string[] NativeScreenshotExtensions = { ".png", ".jpg", ".jpeg", ".bmp" };

    /// <summary>解析 FFXIV 原生截图目录（优先读取 FFXIV.cfg 的 ScreenShotDir）。</summary>
    public static string ResolveFfxivScreenshotDirectory()
    {
        var docs = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
        string[] candidateNames = { "FINAL FANTASY XIV - A Realm Reborn", "FINAL FANTASY XIV - CHINA" };
        string fallback = Path.Combine(docs, "My Games", candidateNames[0], "screenshots");
        foreach (var name in candidateNames)
        {
            var baseDir = Path.Combine(docs, "My Games", name);
            if (!Directory.Exists(baseDir)) continue;
            var cfgPath = Path.Combine(baseDir, "FFXIV.cfg");
            try
            {
                if (File.Exists(cfgPath))
                {
                    var content = File.ReadAllText(cfgPath);
                    var m = ScreenShotDirRegex.Match(content);
                    if (m.Success)
                    {
                        var dir = m.Groups[1].Value.Trim();
                        if (!string.IsNullOrWhiteSpace(dir)) return dir;
                    }
                }
            }
            catch { }
            var defShots = Path.Combine(baseDir, "screenshots");
            if (Directory.Exists(defShots)) return defShots;
            fallback = defShots;
        }
        return fallback;
    }

    /// <summary>按下硬件级 PrintScreen (VK_SNAPSHOT) 键（需隔 1~2 帧再松开，确保游戏主循环检测到）。</summary>
    /// <summary>原生截图快捷键预设与虚拟键码解析（兼容无 PrintScreen 键的笔记本/客制化键盘）。</summary>
    public static bool TryResolveNativeScreenshotVk(string? keyName, out byte vk, out string normalized)
    {
        var s = (keyName ?? string.Empty).Trim();
        if (s.Length == 0 || s.Equals("PrintScreen", StringComparison.OrdinalIgnoreCase) || s.Equals("PrtSc", StringComparison.OrdinalIgnoreCase))
        {
            vk = 0x2C; // VK_SNAPSHOT
            normalized = "PrintScreen";
            return true;
        }
        if (s.Equals("ScrollLock", StringComparison.OrdinalIgnoreCase)) { vk = 0x91; normalized = "ScrollLock"; return true; }
        if (s.Equals("Insert", StringComparison.OrdinalIgnoreCase)) { vk = 0x2D; normalized = "Insert"; return true; }
        if (s.Equals("Home", StringComparison.OrdinalIgnoreCase)) { vk = 0x24; normalized = "Home"; return true; }
        if (s.Equals("End", StringComparison.OrdinalIgnoreCase)) { vk = 0x23; normalized = "End"; return true; }
        if (s.Equals("Pause", StringComparison.OrdinalIgnoreCase)) { vk = 0x13; normalized = "Pause"; return true; }
        if ((s[0] == 'F' || s[0] == 'f') && int.TryParse(s[1..], out int fNum) && fNum >= 1 && fNum <= 12)
        {
            vk = (byte)(0x70 + (fNum - 1));
            normalized = "F" + fNum;
            return true;
        }
        vk = 0x2C;
        normalized = s;
        return false;
    }

    public static bool PressNativeScreenshotKey(string? configuredKey = null)
    {
        try
        {
            if (!CheckGameWindowCapturable(out _, out _))
                return false;

            TryResolveNativeScreenshotVk(configuredKey, out byte vk, out _);
            uint flags = IsExtendedVirtualKey(vk) ? 0x0001u : 0u;
            byte scan = vk == 0x2C ? (byte)0x37 : (byte)0;
            keybd_event(vk, scan, flags, UIntPtr.Zero);
            return true;
        }
        catch
        {
            return false;
        }
    }

    public static void ReleaseNativeScreenshotKey(string? configuredKey = null)
    {
        try
        {
            TryResolveNativeScreenshotVk(configuredKey, out byte vk, out _);
            uint flags = (IsExtendedVirtualKey(vk) ? 0x0001u : 0u) | 0x0002u;
            byte scan = vk == 0x2C ? (byte)0x37 : (byte)0;
            keybd_event(vk, scan, flags, UIntPtr.Zero);
        }
        catch { }
    }

    private static bool IsExtendedVirtualKey(byte vk)
        => vk is 0x2C or 0x2D or 0x24 or 0x23;

    public static bool IsNativeScreenshotFile(string filePath)
    {
        if (string.IsNullOrWhiteSpace(filePath)) return false;
        var ext = Path.GetExtension(filePath);
        return NativeScreenshotExtensions.Any(e => string.Equals(ext, e, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    /// 读取 FF14 原生截图文件、按配置居中裁切并保存为 Mixwell 封面，随后删除临时原生截图文件避免堆积。
    /// </summary>
    public bool TryCropAndSaveScreenshotFile(string modDir, string sourceFilePath, out string? savedPath, string? slotTag = null)
    {
        savedPath = null;
        if (string.IsNullOrWhiteSpace(modDir) || string.IsNullOrWhiteSpace(sourceFilePath) || !File.Exists(sourceFilePath))
            return false;

        try
        {
            using var fs = new FileStream(sourceFilePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            if (fs.Length < 1024) return false;

            using var img = SharpImage.Load(fs);
            float wRatio = Math.Clamp(_config.CaptureCropWidthRatio, 0.2f, 1.0f);
            float hRatio = Math.Clamp(_config.CaptureCropHeightRatio, 0.2f, 1.0f);
            int cropW = Math.Max(64, (int)(img.Width * wRatio));
            int cropH = Math.Max(64, (int)(img.Height * hRatio));
            int startX = Math.Max(0, (img.Width - cropW) / 2);
            int startY = Math.Max(0, (img.Height - cropH) / 2);
            cropW = Math.Min(cropW, img.Width - startX);
            cropH = Math.Min(cropH, img.Height - startY);

            if (cropW < img.Width || cropH < img.Height)
            {
                img.Mutate(x => x.Crop(new SixLabors.ImageSharp.Rectangle(startX, startY, cropW, cropH)));
            }

            savedPath = SaveResizedImage(modDir, img, "capture", slotTag, null);
            if (savedPath != null)
            {
                try { File.Delete(sourceFilePath); } catch { }
                return true;
            }
            return false;
        }
        catch
        {
            return false;
        }
    }

    private string? SaveResizedImage(string modDir, SharpImage img, string sourceKind, string? slotTag, string? originPath)
    {
        if (originPath != null && IsHiddenSource(originPath)) return null;

        // 封面同时用于 3:4 画报卡与 78% 视口高清大图预览：保存分辨率提升至最高 1280px 宽（避免 320px 缩略图放大发糊）。
        int targetW = Math.Clamp(Math.Max(_config.ThumbnailWidth, 1080), 720, 1440);
        if (img.Width > targetW)
        {
            img.Mutate(x => x.Resize(new SharpResizeOptions
            {
                Size = new SharpSize(targetW, 0),
                Mode = SharpResizeMode.Max,
                Sampler = KnownResamplers.Lanczos3,
            }));
        }

        var hash = ComputeShortHash(modDir);
        var seq = Interlocked.Increment(ref _fileSequence);
        var fileName = $"{hash}_{DateTime.UtcNow.Ticks}_{seq}.png";
        var destPath = Path.Combine(_thumbDir, fileName);
        img.SaveAsPng(destPath);

        lock (_configLock)
        {
            // 原图可能恰好在缩放期间被屏蔽：此时删掉刚生成的缓存副本，不写回配置。
            if (originPath != null && IsHiddenSourceLocked(originPath))
            {
                TryDeleteCacheFile(destPath);
                return null;
            }

            var list = GetOrCreatePreviewListLocked(modDir);
            list.RemoveAll(p => string.Equals(NormalizePath(p), destPath, StringComparison.OrdinalIgnoreCase));
            _metaTags[destPath] = BuildMeta(sourceKind, slotTag, originPath);
            // 全身图始终占据主封面位；部位图（头部/下装/发型/武器/饰品等）排在已有全身封面之后，
            // 只作为该部位的专属封面参与「按部位优先」排序，绝不顶掉已有的全身封面。
            var normalizedSlot = NormalizePreviewSlotTag(slotTag);
            if (normalizedSlot == FullSlotTag)
            {
                list.Insert(0, destPath);
            }
            else
            {
                int insertAt = 0;
                while (insertAt < list.Count && IsFullBodyPreviewLocked(list[insertAt])) insertAt++;
                list.Insert(insertAt, destPath);
            }
            SaveMetaIndexLocked();
        }
        // 拍图/贴图等即时写入的封面立即落盘，确保部位标签与封面路径不会因重启丢失。
        if (!string.Equals(sourceKind, "embedded", StringComparison.OrdinalIgnoreCase))
            PersistConfig();
        else
            Interlocked.Increment(ref _revision);
        return destPath;
    }

    private bool IsFullBodyPreviewLocked(string imagePath)
    {
        var tag = ReadMetaTokenLocked(imagePath, "slot");
        return string.IsNullOrEmpty(tag) || NormalizePreviewSlotTag(tag) == FullSlotTag;
    }

    /// <summary>
    /// 该 Mod 是否已经有指定部位的封面（与 GetPreviewPathsForScope 的匹配规则一致）：
    /// full 仅认全身/旧无标签封面；其他部位认对应标签，accessories 额外认各饰品子标签。
    /// 供按分类连拍判断「这一部位是否已拍过」，不会因为已有全身封面而误跳过部位拍图。
    /// </summary>
    public bool HasPreviewForSlot(string modDir, string? slotTag)
    {
        if (string.IsNullOrWhiteSpace(modDir)) return false;
        var wanted = NormalizePreviewSlotTag(slotTag);
        lock (_configLock)
        {
            foreach (var path in GetPreviewPathsLocked(modDir))
            {
                var tag = ReadMetaTokenLocked(path, "slot");
                tag = tag == null ? string.Empty : NormalizePreviewSlotTag(tag);
                if (wanted == FullSlotTag)
                {
                    if (tag.Length == 0 || tag == FullSlotTag) return true;
                }
                else if (tag.Equals(wanted, StringComparison.OrdinalIgnoreCase)
                         || wanted == "accessories" && IsAccessorySlotTag(tag))
                {
                    return true;
                }
            }
        }
        return false;
    }

    /// <summary>把某张已有预览图设为该 Mod 的默认主封面（列表首位），仅调整索引与顺序，不重写图片。</summary>
    public bool PromotePreviewToPrimary(string modDir, string imagePath, out string feedback)
    {
        if (string.IsNullOrWhiteSpace(modDir) || string.IsNullOrWhiteSpace(imagePath))
        {
            feedback = "找不到可设为封面的预览图。";
            return false;
        }
        var normalized = NormalizePath(imagePath);
        lock (_configLock)
        {
            NormalizeConfigLocked();
            if (!_config.ModPreviewFiles.TryGetValue(modDir, out var list) || list == null)
            {
                feedback = "该 Mod 还没有预览图。";
                return false;
            }
            var existing = list.FirstOrDefault(p => string.Equals(NormalizePath(p), normalized, StringComparison.OrdinalIgnoreCase));
            if (existing == null)
            {
                feedback = "这张预览图不在当前 Mod 的图集里。";
                return false;
            }
            list.Remove(existing);
            list.Insert(0, existing);
            _saveConfig?.Invoke();
            feedback = "已设为默认主封面。";
            return true;
        }
    }

    private static string BuildMeta(string sourceKind, string? slotTag, string? originPath)
    {
        var source = string.Equals(sourceKind, "capture", StringComparison.OrdinalIgnoreCase) ? "capture"
            : string.Equals(sourceKind, "clipboard", StringComparison.OrdinalIgnoreCase) ? "clipboard"
            : "embedded";
        var builder = new StringBuilder();
        builder.Append("source=").Append(source);
        builder.Append(";slot=").Append(NormalizePreviewSlotTag(slotTag));
        if (source == "embedded" && !string.IsNullOrWhiteSpace(originPath))
            builder.Append(";origin=").Append(originPath);
        return builder.ToString();
    }

    /// <summary>返回该缩略图的部位标签（如 top / wep / hair / full）；没有记录时返回空串。</summary>
    public string GetPreviewSlotTag(string imagePath)
        => GetMetaToken(imagePath, "slot") ?? string.Empty;

    /// <summary>返回该缩略图的来源标签：embedded / capture / clipboard；没有记录时返回空串。</summary>
    public string GetPreviewSourceTag(string imagePath)
        => GetMetaToken(imagePath, "source") ?? string.Empty;

    private string? GetMetaToken(string imagePath, string tokenName)
    {
        if (string.IsNullOrWhiteSpace(imagePath)) return null;
        lock (_configLock)
        {
            string? meta = null;
            if (!_metaTags.TryGetValue(imagePath, out meta))
            {
                var normalized = NormalizePath(imagePath);
                foreach (var kv in _metaTags)
                {
                    if (string.Equals(NormalizePath(kv.Key), normalized, StringComparison.OrdinalIgnoreCase)) { meta = kv.Value; break; }
                }
            }
            if (string.IsNullOrWhiteSpace(meta)) return null;
            foreach (var part in meta.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                var eq = part.IndexOf('=');
                if (eq <= 0) continue;
                if (!part.AsSpan(0, eq).Trim().Equals(tokenName.AsSpan(), StringComparison.OrdinalIgnoreCase)) continue;
                var value = part[(eq + 1)..].Trim();
                if (tokenName == "slot") return NormalizePreviewSlotTag(value);
                return value.ToLowerInvariant();
            }
            return null;
        }
    }

    /// <summary>
    /// 按部位优先返回封面路径：与 preferredSlotTag 匹配的排最前，其次通用全身图，最后其他部位；同档保持原有顺序。
    /// preferredSlotTag 为空时保持原有顺序。
    /// </summary>
    public List<string> GetPreviewPathsForScope(string modDir, string? preferredSlotTag)
    {
        lock (_configLock)
        {
            var paths = GetPreviewPathsLocked(modDir);
            if (string.IsNullOrWhiteSpace(preferredSlotTag) || paths.Count <= 1) return paths;
            var wanted = NormalizePreviewSlotTag(preferredSlotTag);
            if (wanted.Length == 0) return paths;

            var ranked = new List<(string Path, int Index, int Rank)>(paths.Count);
            for (int i = 0; i < paths.Count; i++)
            {
                var tag = ReadMetaTokenLocked(paths[i], "slot");
                tag = tag == null ? string.Empty : NormalizePreviewSlotTag(tag);
                int rank;
                if (tag.Equals(wanted, StringComparison.OrdinalIgnoreCase)
                    || wanted == "accessories" && IsAccessorySlotTag(tag))
                    rank = 0;
                else if (tag.Length == 0 || tag == FullSlotTag)
                    rank = 1;
                else
                    rank = 2;
                ranked.Add((paths[i], i, rank));
            }
            return ranked.OrderBy(x => x.Rank).ThenBy(x => x.Index).Select(x => x.Path).ToList();
        }
    }

    private static bool IsAccessorySlotTag(string tag)
        => tag is "ear" or "nek" or "wrs" or "rir" or "accessories";

    /// <summary>把 Stage 2 传入的部位/作用域名称规范成稳定标签；未知名称保留小写原值。</summary>
    public static string NormalizePreviewSlotTag(string? slotTag)
    {
        var value = (slotTag ?? string.Empty).Trim().ToLowerInvariant();
        if (value.Length == 0) return FullSlotTag;
        return value switch
        {
            "all" or "outfitset" or "outfit" or "full" or "全身" or "套装" or "整套" or "总览" => FullSlotTag,
            "weapon" or "wep" or "武器" => "wep",
            "head" or "met" or "头部" => "met",
            "body" or "top" or "上衣" => "top",
            "hands" or "glv" or "手部" => "glv",
            "legs" or "dwn" or "下装" => "dwn",
            "feet" or "sho" or "脚部" => "sho",
            "hair" or "发型" => "hair",
            "accessories" or "accessory" or "饰品" => "accessories",
            "ear" or "earring" or "耳饰" => "ear",
            "nek" or "neck" or "necklace" or "项链" => "nek",
            "wrs" or "wrist" or "bracelet" or "手镯" => "wrs",
            "rir" or "ring" or "戒指" => "rir",
            _ => value
        };
    }

    /// <summary>
    /// 删除/屏蔽一张封面：
    /// 1) 缓存拍图/贴图/嵌入缩略图：只删缩略图目录内的缓存文件并清理 ModPreviewFiles；
    /// 2) 嵌入源图：额外把原来源路径写入 HiddenPreviewPaths，清理该来源全部缓存副本，并阻止以后重新提取；
    /// 3) 传入的是原 Mod 目录中的源图路径时只屏蔽、不删除、不修改原文件。
    /// 永远不删除 _thumbDir 之外的文件。
    /// </summary>
    public bool DeleteOrHidePreview(string modDir, string imagePath, out string feedback)
    {
        feedback = string.Empty;
        if (string.IsNullOrWhiteSpace(imagePath))
        {
            feedback = "封面路径为空，未做任何修改。";
            return false;
        }

        var candidate = NormalizePath(imagePath);
        bool changed = false;

        lock (_configLock)
        {
            NormalizeConfigLocked();
            bool candidateExists = File.Exists(candidate);
            bool candidateListed = IsListedPreviewLocked(candidate);
            string? metaOrigin = ReadMetaTokenLocked(candidate, "origin");
            bool candidateIsCache = IsCacheFile(candidate);

            if (candidateIsCache)
            {
                // 嵌入图：先记录来源，再清理所有指向该来源的缓存副本。
                if (!string.IsNullOrWhiteSpace(metaOrigin))
                {
                    var origin = NormalizePath(metaOrigin);
                    if (!IsHiddenSourceLocked(origin))
                    {
                        _config.HiddenPreviewPaths.Add(origin);
                        changed = true;
                    }

                    foreach (var cached in FindCachedPreviewsByOriginLocked(origin))
                        changed |= DeleteCacheEntryLocked(cached);
                    changed |= DeleteCacheEntryLocked(candidate);
                }
                else
                {
                    // 拍图/贴图或没有来源记录的旧缓存：只删缓存文件与列表项，不动任何原图目录。
                    changed |= DeleteCacheEntryLocked(candidate);
                }

                if (!candidateExists && !candidateListed && !changed)
                {
                    feedback = "未找到这张缓存封面，可能已被删除。";
                    return false;
                }

                if (!changed)
                {
                    feedback = "该封面已不存在或无需改动。";
                    return false;
                }

                feedback = !string.IsNullOrWhiteSpace(metaOrigin)
                    ? "已删除缓存封面并屏蔽来源图；原 Mod 文件未改动，后台不会再提取该来源。"
                    : "已删除缓存封面并清理预览列表。";
                SaveMetaIndexLocked();
                PersistConfig();
                return true;
            }

            // 传入的不是缓存文件：视作原 Mod 的嵌入源图，只写屏蔽集合，绝不 File.Delete。
            bool knownOrigin = !string.IsNullOrWhiteSpace(metaOrigin) && string.Equals(NormalizePath(metaOrigin), candidate, StringComparison.OrdinalIgnoreCase);
            bool referencedByMeta = _metaTags.Values.Any(v => ExtractOrigin(v) is { } o && string.Equals(NormalizePath(o), candidate, StringComparison.OrdinalIgnoreCase));
            bool referencedByList = candidateListed;
            if (!candidateExists && !knownOrigin && !referencedByMeta && !referencedByList)
            {
                feedback = "找不到该封面文件，未做任何修改。";
                return false;
            }

            if (!IsHiddenSourceLocked(candidate))
            {
                _config.HiddenPreviewPaths.Add(candidate);
                changed = true;
            }

            foreach (var cached in FindCachedPreviewsByOriginLocked(candidate))
                changed |= DeleteCacheEntryLocked(cached);

            // 若旧配置错误地把源图直接列在预览表里，只移除列表项，原文件保持原样。
            foreach (var key in _config.ModPreviewFiles.Keys.ToList())
            {
                var list = _config.ModPreviewFiles[key];
                if (list == null) continue;
                if (list.RemoveAll(p => string.Equals(NormalizePath(p), candidate, StringComparison.OrdinalIgnoreCase)) > 0)
                    changed = true;
            }

            if (!changed)
            {
                feedback = "该来源图已在屏蔽列表中，原 Mod 文件保持不动。";
                return false;
            }

            SaveMetaIndexLocked();
            PersistConfig();
            feedback = "已屏蔽该来源图（写入 HiddenPreviewPaths）并清理缓存副本；未删除原始 Mod 文件。";
            return true;
        }
    }

    private List<string> FindCachedPreviewsByOriginLocked(string origin)
    {
        var found = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var kv in _metaTags)
        {
            var o = ExtractOrigin(kv.Value);
            if (o == null || !string.Equals(NormalizePath(o), origin, StringComparison.OrdinalIgnoreCase)) continue;
            var cached = NormalizePath(kv.Key);
            if (IsCacheFile(cached)) found.Add(cached);
        }
        return found.ToList();
    }

    /// <summary>仅删除白名单缓存目录内的文件，并从所有预览列表、标签和 LRU 中剔除。调用方必须持有 _configLock。</summary>
    private bool DeleteCacheEntryLocked(string path)
    {
        var normalized = NormalizePath(path);
        if (!IsCacheFile(normalized)) return false;

        bool changed = false;
        foreach (var key in _config.ModPreviewFiles.Keys.ToList())
        {
            var list = _config.ModPreviewFiles[key];
            if (list == null) continue;
            if (list.RemoveAll(p => string.Equals(NormalizePath(p), normalized, StringComparison.OrdinalIgnoreCase)) > 0)
                changed = true;
        }

        foreach (var metaKey in _metaTags.Keys.ToList())
        {
            if (string.Equals(NormalizePath(metaKey), normalized, StringComparison.OrdinalIgnoreCase)
                && _metaTags.Remove(metaKey))
                changed = true;
        }

        if (File.Exists(normalized))
        {
            try
            {
                File.Delete(normalized);
                changed = true;
            }
            catch (Exception ex)
            {
                _log?.Warning($"[Mixwell] 删除缓存封面失败 ({normalized})：{ex.Message}");
            }
        }

        RemoveFromLru(normalized);
        return changed;
    }

    private void TryDeleteCacheFile(string path)
    {
        if (!IsCacheFile(path)) return;
        try { if (File.Exists(path)) File.Delete(path); }
        catch (Exception ex) { _log?.Debug($"[Mixwell] 清理未绑定缩略图失败：{ex.Message}"); }
    }

    private void RemoveFromLru(string path)
    {
        lock (_lruLock)
        {
            if (!_lruMap.TryGetValue(path, out var node)) return;
            _lruMap.Remove(path);
            _lruList.Remove(node);
        }
    }

    /// <summary>供后台提取与写回时判断：来源是否在 HiddenPreviewPaths 中（路径规范化、大小写不敏感）。</summary>
    public bool IsHiddenSource(string sourcePath)
    {
        if (string.IsNullOrWhiteSpace(sourcePath)) return false;
        lock (_configLock)
        {
            return IsHiddenSourceLocked(sourcePath);
        }
    }

    private bool IsHiddenSourceLocked(string sourcePath)
    {
        if (_config.HiddenPreviewPaths == null || _config.HiddenPreviewPaths.Count == 0) return false;
        var normalized = NormalizePath(sourcePath);
        return _config.HiddenPreviewPaths.Any(p => !string.IsNullOrWhiteSpace(p) && string.Equals(NormalizePath(p), normalized, StringComparison.OrdinalIgnoreCase));
    }

    private bool IsListedPreviewLocked(string normalizedPath)
    {
        foreach (var list in _config.ModPreviewFiles.Values)
        {
            if (list == null) continue;
            if (list.Any(p => string.Equals(NormalizePath(p), normalizedPath, StringComparison.OrdinalIgnoreCase))) return true;
        }
        return false;
    }

    private List<string> GetOrCreatePreviewListLocked(string modDir)
    {
        if (!_config.ModPreviewFiles.TryGetValue(modDir, out var list) || list == null)
        {
            list = new List<string>();
            _config.ModPreviewFiles[modDir] = list;
        }
        return list;
    }

    private string? ReadMetaTokenLocked(string imagePath, string tokenName)
    {
        if (string.IsNullOrWhiteSpace(imagePath)) return null;
        string? meta = null;
        if (!_metaTags.TryGetValue(imagePath, out meta))
        {
            var normalized = NormalizePath(imagePath);
            foreach (var kv in _metaTags)
            {
                if (string.Equals(NormalizePath(kv.Key), normalized, StringComparison.OrdinalIgnoreCase)) { meta = kv.Value; break; }
            }
        }
        if (string.IsNullOrWhiteSpace(meta)) return null;
        foreach (var part in meta.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var eq = part.IndexOf('=');
            if (eq <= 0) continue;
            if (!part.AsSpan(0, eq).Trim().Equals(tokenName.AsSpan(), StringComparison.OrdinalIgnoreCase)) continue;
            return part[(eq + 1)..].Trim();
        }
        return null;
    }

    private bool LoadAndMigrateMetaIndexLocked()
    {
        _metaTags.Clear();
        try
        {
            if (File.Exists(_metaIndexPath))
            {
                var json = File.ReadAllText(_metaIndexPath, Encoding.UTF8);
                var loaded = Newtonsoft.Json.JsonConvert.DeserializeObject<Dictionary<string, string>>(json);
                if (loaded != null)
                {
                    foreach (var kv in loaded)
                    {
                        if (!string.IsNullOrWhiteSpace(kv.Key) && !string.IsNullOrWhiteSpace(kv.Value))
                            _metaTags[kv.Key] = kv.Value;
                    }
                }
            }
        }
        catch (Exception ex)
        {
            _log?.Warning(ex, "[Mixwell] 读取缩略图元数据索引 thumbnails/index.json 失败，将自动重建。");
        }

        bool migrated = false;
        if (_config.PreviewMetaTags is { Count: > 0 })
        {
            foreach (var kv in _config.PreviewMetaTags)
            {
                if (!string.IsNullOrWhiteSpace(kv.Key) && !string.IsNullOrWhiteSpace(kv.Value) && !_metaTags.ContainsKey(kv.Key))
                    _metaTags[kv.Key] = kv.Value;
            }
            _config.PreviewMetaTags.Clear();
            migrated = true;
            _log?.Information($"[Mixwell] 已将 {_metaTags.Count} 条缩略图元数据拆分迁移至 thumbnails/index.json，减小 Mixwell.json 体积。");
        }

        // 启动时顺手清理已不存在磁盘文件的孤立元数据记录
        foreach (var key in _metaTags.Keys.ToList())
        {
            if (!File.Exists(key))
                _metaTags.Remove(key);
        }

        return migrated;
    }

    private void SaveMetaIndexLocked()
    {
        try
        {
            Directory.CreateDirectory(_thumbDir);
            var tmpPath = _metaIndexPath + ".tmp";
            var json = Newtonsoft.Json.JsonConvert.SerializeObject(_metaTags, Newtonsoft.Json.Formatting.Indented);
            File.WriteAllText(tmpPath, json, Encoding.UTF8);
            File.Move(tmpPath, _metaIndexPath, overwrite: true);
        }
        catch (Exception ex)
        {
            _log?.Debug($"[Mixwell] 写入缩略图索引 thumbnails/index.json 失败：{ex.Message}");
        }
    }

    private static string? ExtractOrigin(string? meta)
    {
        if (string.IsNullOrWhiteSpace(meta)) return null;
        foreach (var part in meta.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var eq = part.IndexOf('=');
            if (eq <= 0) continue;
            if (part.AsSpan(0, eq).Trim().Equals("origin".AsSpan(), StringComparison.OrdinalIgnoreCase))
                return part[(eq + 1)..].Trim();
        }
        return null;
    }

    private void NormalizeConfigLocked()
    {
        _config.ModPreviewFiles ??= new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        _config.PreviewMetaTags ??= new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var existingHidden = _config.HiddenPreviewPaths;
        var normalizedHidden = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (existingHidden != null)
            foreach (var p in existingHidden)
                if (!string.IsNullOrWhiteSpace(p)) normalizedHidden.Add(NormalizePath(p));
        _config.HiddenPreviewPaths = normalizedHidden;

        // 清理早期误把贴图（如法线 _n / UV / 材质子目录贴图）当作 embedded 预览缓存的条目，没有真实预览时恢复空白
        var removedCount = 0;
        foreach (var kv in _config.ModPreviewFiles)
        {
            var modDir = kv.Key;
            var list = kv.Value;
            if (list == null || list.Count == 0) continue;
            for (int i = list.Count - 1; i >= 0; i--)
            {
                var p = list[i];
                var sourceKind = ReadMetaTokenLocked(p, "source");
                if (!string.Equals(sourceKind, "embedded", StringComparison.OrdinalIgnoreCase)) continue;
                var origin = ReadMetaTokenLocked(p, "origin");
                if (!string.IsNullOrWhiteSpace(origin) && !ModIndexService.IsLikelyPreviewSourcePath(origin, modDir))
                {
                    list.RemoveAt(i);
                    _metaTags.Remove(p);
                    TryDeleteCacheFile(p);
                    removedCount++;
                }
            }
        }
        if (removedCount > 0)
            _log?.Information($"[Mixwell] 已自动清理 {removedCount} 张误抓的贴图缓存，恢复空白封面。");
    }

    /// <summary>
    /// 后台清理早期 ModAtlas 遗留的（无 PreviewMetaTags 来源标记的）法线贴图缩略图：
    /// 仅针对非 capture/clipboard 的 1:1 方形图且法线蓝紫像素占比 >= 25% 的条目，绝不误删玩家手动截屏。
    /// </summary>
    private void CleanupLegacyNormalMapThumbnailsAsync()
    {
        List<(string ModDir, string Path)> candidates;
        lock (_configLock)
        {
            candidates = new List<(string, string)>();
            foreach (var kv in _config.ModPreviewFiles)
            {
                if (kv.Value == null) continue;
                foreach (var p in kv.Value)
                {
                    if (string.IsNullOrWhiteSpace(p) || !File.Exists(p)) continue;
                    var source = ReadMetaTokenLocked(p, "source");
                    if (string.Equals(source, "capture", StringComparison.OrdinalIgnoreCase)
                        || string.Equals(source, "clipboard", StringComparison.OrdinalIgnoreCase))
                        continue;
                    candidates.Add((kv.Key, p));
                }
            }
        }
        if (candidates.Count == 0) return;

        Task.Run(() =>
        {
            var toRemove = new List<(string ModDir, string Path)>();
            foreach (var item in candidates)
            {
                try
                {
                    if (LooksLikeSquareNormalMap(item.Path))
                        toRemove.Add(item);
                }
                catch
                {
                    // 忽略单个损坏图片
                }
            }
            if (toRemove.Count == 0) return;

            int removed = 0;
            lock (_configLock)
            {
                foreach (var (modDir, path) in toRemove)
                {
                    if (_config.ModPreviewFiles.TryGetValue(modDir, out var list) && list != null)
                    {
                        if (list.RemoveAll(x => string.Equals(x, path, StringComparison.OrdinalIgnoreCase)) > 0)
                            removed++;
                    }
                    _metaTags.Remove(path);
                    TryDeleteCacheFile(path);
                }
                if (removed > 0) SaveMetaIndexLocked();
            }
            if (removed > 0)
            {
                ClearMemoryCache();
                PersistConfig();
                _log?.Information($"[Mixwell] 已自动清理 {removed} 张旧版遗留的法线贴图缩略图。");
            }
        });
    }

    private static bool LooksLikeSquareNormalMap(string filePath)
    {
        using var img = SharpImage.Load<SixLabors.ImageSharp.PixelFormats.Rgba32>(filePath);
        if (img.Width < 32 || img.Height < 32 || img.Width != img.Height) return false;
        int stepX = Math.Max(1, img.Width / 20);
        int stepY = Math.Max(1, img.Height / 20);
        int total = 0;
        int normalPixels = 0;
        for (int y = 0; y < img.Height; y += stepY)
        {
            for (int x = 0; x < img.Width; x += stepX)
            {
                var px = img[x, y];
                total++;
                if (px.B >= 170 && px.B > px.R + 18 && px.B > px.G + 10)
                    normalPixels++;
            }
        }
        return total > 0 && (double)normalPixels / total >= 0.25;
    }

    private void PersistConfig()
    {
        Interlocked.Increment(ref _revision);
        try { _saveConfig?.Invoke(); }
        catch (Exception ex) { _log?.Debug($"[Mixwell] 保存封面配置失败：{ex.Message}"); }
    }

    public static string NormalizePath(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return string.Empty;
        try { return Path.GetFullPath(path.Trim()); }
        catch { return path.Trim(); }
    }

    private bool IsCacheFile(string path)
    {
        var normalized = NormalizePath(path);
        return normalized.Length > 0
            && normalized.StartsWith(_thumbDirPrefix, StringComparison.OrdinalIgnoreCase);
    }

    private static string ComputeShortHash(string input)
    {
        var bytes = SHA256.HashData(Encoding.UTF8.GetBytes(input));
        return Convert.ToHexString(bytes)[..12].ToLowerInvariant();
    }

    public void ClearMemoryCache()
    {
        lock (_lruLock)
        {
            _lruList.Clear();
            _lruMap.Clear();
        }
        Interlocked.Increment(ref _revision);
    }

    public void Dispose()
    {
        ClearMemoryCache();
    }

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    private static extern bool IsIconic(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern void keybd_event(byte bVk, byte bScan, uint dwFlags, UIntPtr dwExtraInfo);

    [DllImport("user32.dll")]
    private static extern bool GetWindowRect(IntPtr hWnd, out RECT lpRect);

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }
}
