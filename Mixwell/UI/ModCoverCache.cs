using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Dalamud.Interface.Textures;
using Dalamud.Interface.Textures.TextureWraps;
using Dalamud.Plugin.Services;

namespace ModAtlas.UI;

/// <summary>
/// Mixwell 3.0 非阻塞异步封面纹理缓存：
/// - 封装 Dalamud ITextureProvider.GetFromFile，严禁在 Draw 线程同步读盘解码；
/// - 每帧最多发起 3 个新加载请求（Frame Budget），防止快速滚动掉帧；
/// - 最多缓存 200 张，按最近访问帧号 LRU 淘汰长期不可见封面；
/// - 支持 Invalidate(path) 在抓拍覆盖封面后立即刷新。
/// </summary>
public sealed class ModCoverCache : IDisposable
{
    public const int MaxCachedTextures = 200;
    public const int MaxRequestsPerFrame = 3;

    private sealed class CacheEntry
    {
        public string Path = string.Empty;
        public ISharedImmediateTexture? Shared;
        public ulong LastUsedFrame;
        public bool FileMissing;
    }

    private readonly ITextureProvider _textureProvider;
    private readonly Dictionary<string, CacheEntry> _entries = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<uint, ISharedImmediateTexture> _gameIcons = new();
    private ulong _frameCounter;
    private int _requestsThisFrame;

    public ModCoverCache(ITextureProvider textureProvider)
    {
        _textureProvider = textureProvider;
    }

    /// <summary>
    /// 在每帧绘制开始时调用，重置单帧加载配额并推进帧计数。
    /// </summary>
    public void BeginFrame()
    {
        _frameCounter++;
        _requestsThisFrame = 0;

        if (_entries.Count > MaxCachedTextures)
            EvictLru();
    }

    /// <summary>
    /// 非阻塞获取封面纹理；未命中且超出本帧配额、或尚在后台解码中时返回 null。
    /// </summary>
    public IDalamudTextureWrap? TryGetTexture(string? filePath)
    {
        if (string.IsNullOrWhiteSpace(filePath)) return null;

        if (_entries.TryGetValue(filePath, out var existing))
        {
            existing.LastUsedFrame = _frameCounter;
            if (existing.FileMissing) return null;
            return existing.Shared?.GetWrapOrDefault();
        }

        if (_requestsThisFrame >= MaxRequestsPerFrame)
            return null;

        _requestsThisFrame++;
        if (!File.Exists(filePath))
        {
            _entries[filePath] = new CacheEntry
            {
                Path = filePath,
                LastUsedFrame = _frameCounter,
                FileMissing = true,
            };
            return null;
        }

        try
        {
            var shared = _textureProvider.GetFromFile(filePath);
            _entries[filePath] = new CacheEntry
            {
                Path = filePath,
                Shared = shared,
                LastUsedFrame = _frameCounter,
                FileMissing = false,
            };
            return shared.GetWrapOrDefault();
        }
        catch
        {
            _entries[filePath] = new CacheEntry
            {
                Path = filePath,
                LastUsedFrame = _frameCounter,
                FileMissing = true,
            };
            return null;
        }
    }

    public ISharedImmediateTexture? TryGetGameIcon(uint iconId)
    {
        if (iconId == 0) return null;
        if (_gameIcons.TryGetValue(iconId, out var cached)) return cached;
        try
        {
            var shared = _textureProvider.GetFromGameIcon(new GameIconLookup(iconId));
            _gameIcons[iconId] = shared;
            return shared;
        }
        catch { return null; }
    }

    /// <summary>
    /// 抓拍新封面覆盖磁盘后立刻失效缓存，下一帧重新异步加载。
    /// </summary>
    public void Invalidate(string? filePath)
    {
        if (string.IsNullOrWhiteSpace(filePath)) return;
        _entries.Remove(filePath);
    }

    /// <summary>
    /// 按前缀失效某 Mod 目录相关的全部封面缓存。
    /// </summary>
    public void InvalidateDirectoryPrefix(string? pathPrefix)
    {
        if (string.IsNullOrWhiteSpace(pathPrefix)) return;
        var keys = _entries.Keys.Where(k => k.StartsWith(pathPrefix, StringComparison.OrdinalIgnoreCase)).ToList();
        foreach (var k in keys) _entries.Remove(k);
    }

    private void EvictLru()
    {
        int toRemove = _entries.Count - MaxCachedTextures;
        if (toRemove <= 0) return;

        var victims = _entries.Values
            .OrderBy(e => e.LastUsedFrame)
            .Take(toRemove)
            .Select(e => e.Path)
            .ToList();

        foreach (var path in victims)
            _entries.Remove(path);
    }

    public void Dispose()
    {
        _entries.Clear();
        _gameIcons.Clear();
    }
}
