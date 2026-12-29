using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Game.Command;
using Dalamud.Interface.Windowing;
using Dalamud.Plugin;
using Dalamud.Plugin.Services;
using Glamourer.Api.Enums;
using ModAtlas.Core.Interfaces;
using ModAtlas.Modules.DynamicPriority;
using ModAtlas.Services;
using ModAtlas.UI;

namespace ModAtlas;

/// <summary>
/// 插件组合根（Composition Root）：保持极简装配，所有核心能力通过接口与可插拔模块解耦，便于后续无缝扩展。
/// </summary>
public sealed class Plugin : IDalamudPlugin
{
    public string Name => "Mixwell";

    private const string CmdMain = "/mixwell";
    private const string CmdShort = "/mix";
    private const string CmdDynamicPriority = "/pdp";

    private readonly IDalamudPluginInterface _pi;
    private readonly ICommandManager _commands;
    private readonly IFramework _framework;
    private readonly IChatGui _chatGui;
    private readonly WindowSystem _windowSystem = new("Mixwell");

    private readonly Configuration _config;
    private readonly IModSourceAdapter _modSource;
    private readonly IAppearanceAdapter _appearance;
    private readonly SimpleHeelsAdapter _simpleHeels;
    private readonly CustomizePlusAdapter _customizePlus;
    private readonly ModIndexService _indexService;
    private readonly PreviewCacheService _previewCache;
    private readonly GearsetSwitcherService _gearsetSwitcher;
    private readonly AutoCaptureService _autoCapture;
    private readonly PresetService _presetService;
    private readonly WardrobeSlotService _wardrobe;
    private readonly InboxWatcherService _inbox;
    private readonly SelfTestService _selfTest;
    private readonly DynamicPriorityService _dynamicPriorityService;
    private readonly DynamicPriorityModule _dynamicPriorityModule;
    private readonly List<IFeatureModule> _featureModules = new();

    private readonly MainWindow _mainWindow;
    private readonly InboxWindow _inboxWindow;
    private readonly SettingsWindow _settingsWindow;
    private readonly CaptureOverlayWindow _captureOverlayWindow;
    private readonly WardrobeV3Service _wardrobeV3;
    private readonly ModCoverCache _coverCache;
    private readonly MinimalWardrobeWindow _minimalWardrobeWindow;
    private string? _penumbraPreviewModDir;
    private Action? _pendingPenumbraAction;

    // 防抖配置落盘（避免滑条拖动或连续输入时每帧同步写盘导致 [HITCH]）
    private readonly object _saveConfigLock = new();
    private bool _configSavePending;
    private DateTime _configSaveDueUtc = DateTime.MaxValue;
    private const int ConfigSaveDebounceMs = 500;

    public Plugin(
        IDalamudPluginInterface pluginInterface,
        ICommandManager commandManager,
        IDataManager dataManager,
        ITextureProvider textureProvider,
        IFramework framework,
        IPluginLog pluginLog,
        IChatGui chatGui,
        IObjectTable objectTable,
        ICondition condition,
        ITargetManager targetManager)
    {
        _pi = pluginInterface;
        _commands = commandManager;
        _framework = framework;
        _chatGui = chatGui;

        // 必须在 GetPluginConfig() 之前执行：InternalName 改为 Mixwell 后 Dalamud 会读取全新的
        // pluginConfigs\Mixwell.json 与 pluginConfigs\Mixwell\，先把旧 ModAtlas 配置与缓存/封面无感迁移过来。
        MixwellMigration.Run(_pi, pluginLog);

        var loadedConfig = _pi.GetPluginConfig() as Configuration;
        bool isFreshConfig = loadedConfig == null;
        _config = loadedConfig ?? new Configuration();
        _config.InboxWatchPaths ??= new List<string>();
        if (isFreshConfig && _config.InboxWatchPaths.Count == 0)
        {
            var downloads = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");
            if (!string.IsNullOrWhiteSpace(downloads))
                _config.InboxWatchPaths.Add(downloads);
        }
        else if (_config.InboxWatchPaths.Count > 1)
        {
            var deduped = _config.InboxWatchPaths
                .Where(p => !string.IsNullOrWhiteSpace(p))
                .Select(p => p.Trim())
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
            if (deduped.Count != _config.InboxWatchPaths.Count)
            {
                _config.InboxWatchPaths = deduped;
                _pi.SavePluginConfig(_config);
            }
        }
        _config.DynamicPriority ??= new DynamicPriorityConfig();
        _config.DynamicPriority.Normalize();
        var dataDir = _pi.GetPluginConfigDirectory();

        // 首次加载且旧独立插件配置存在时，自动把其完整设置迁移到 Mixwell 的 DynamicPriority 节点。
        DynamicPriorityMigration.TryMigrateLegacy(_config, pluginLog, SaveConfig);

        // 1. 外部插件 IPC 适配层（解耦版本差异）
        _modSource = new PenumbraAdapter(_pi, pluginLog);
        _appearance = new GlamourerAdapter(_pi, pluginLog);
        _simpleHeels = new SimpleHeelsAdapter(_pi, pluginLog);
        _customizePlus = new CustomizePlusAdapter(_pi, pluginLog);

        // 2. 可插拔分类器管线（未来可直接追加 AI 分类器）
        var luminaCatalog = new LuminaCatalogService(dataManager, pluginLog);
        var classifiers = new IModClassifier[]
        {
            new LuminaPathClassifier(luminaCatalog),
            new KeywordRuleClassifier(_config)
        };

        // 3. 核心业务服务
        _indexService = new ModIndexService(_config, _modSource, classifiers, pluginLog, dataDir);
        _previewCache = new PreviewCacheService(_config, textureProvider, pluginLog, dataDir, SaveConfig);
        _gearsetSwitcher = new GearsetSwitcherService(objectTable, condition, pluginLog);
        _autoCapture = new AutoCaptureService(_config, _modSource, _appearance, _indexService, _previewCache, pluginLog, SaveConfig, _gearsetSwitcher, objectTable);
        // objectTable 是切职业自动换装（600ms 防抖）的必需依赖，必须作为第 9 个参数传入。
        _presetService = new PresetService(_config, _modSource, _appearance, _indexService, _previewCache, _autoCapture, pluginLog, SaveConfig, objectTable, _simpleHeels, _gearsetSwitcher);
        _wardrobe = new WardrobeSlotService(_config, _modSource, _appearance, _indexService, _autoCapture, pluginLog, SaveConfig, _presetService, objectTable, _simpleHeels, _customizePlus);
        _presetService.AttachWardrobe(_wardrobe);
        // 切职业自动换装成功后，叠加该职业单独绑定的武器（散件临时层）。
        _presetService.AfterAutoPresetApplied = jobId => _wardrobe.ApplyBoundWeaponForJob(jobId, out _);
        _inbox = new InboxWatcherService(_config, _modSource, _indexService, _previewCache, pluginLog, dataDir);
        _selfTest = new SelfTestService(_modSource, _appearance, _indexService, _previewCache, pluginLog, dataDir);

        // 4. 自动提权：原 PenumbraDynamicPriority 的完整服务，作为一个内置功能模块接入。
        //    整套换装/试穿/拍图临时改写 Penumbra 时自动让路，避免把 Mixwell 的临时优先级冲乱。
        _dynamicPriorityService = new DynamicPriorityService(
            _pi,
            _config.DynamicPriority,
            pluginLog,
            _chatGui,
            _framework,
            SaveConfig,
            () => _autoCapture.IsRunning || _presetService.IsApplying || _wardrobe.IsApplying,
            dir => _indexService.IsBaseBodyModDir(dir));
        _dynamicPriorityModule = new DynamicPriorityModule(_config.DynamicPriority, _dynamicPriorityService);
        _featureModules.Add(_dynamicPriorityModule);

        // 其余可扩展功能模块（阶段二「外观预设」、阶段三「自动切换」后续直接注册到 _featureModules）。

        // 5. UI 窗口装配
        _inboxWindow = new InboxWindow(_inbox);
        _settingsWindow = new SettingsWindow(
            _config,
            _indexService,
            _inbox,
            _previewCache,
            _selfTest,
            SaveConfig,
            _modSource,
            _autoCapture,
            _presetService,
            _dynamicPriorityModule,
            onResetWindowGeometry: ResetMainWindowGeometryFromSettings,
            onExportDiagnosticLog: () => DiagnosticLogExporter.Export(
                dataDir,
                _config,
                _indexService,
                _modSource,
                _appearance,
                objectTable,
                _simpleHeels,
                _customizePlus,
                _presetService,
                _wardrobe),
            scheduleSaveConfig: ScheduleSaveConfig,
            onOpenGuideTour: OpenGuideTourFromSettings);
        _mainWindow = new MainWindow(
            _config,
            _modSource,
            _appearance,
            _indexService,
            _previewCache,
            _autoCapture,
            _inbox,
            _selfTest,
            _featureModules,
            () => _inboxWindow.IsOpen = true,
            () => _settingsWindow.IsOpen = true,
            SaveConfig,
            _presetService,
            _wardrobe,
            _gearsetSwitcher,
            objectTable,
            targetManager,
            pluginLog,
            _simpleHeels,
            _customizePlus,
            _pi.AssemblyLocation.DirectoryName,
            scheduleSaveConfig: ScheduleSaveConfig);

        _captureOverlayWindow = new CaptureOverlayWindow(_config, _autoCapture);
        _wardrobeV3 = new WardrobeV3Service(dataDir);
        _coverCache = new ModCoverCache(textureProvider);
        var penumbraConfigDir = System.IO.Path.Combine(
            System.IO.Path.GetDirectoryName(_pi.ConfigDirectory.FullName) ?? string.Empty,
            "Penumbra");
        _minimalWardrobeWindow = new MinimalWardrobeWindow(
            _config,
            _indexService,
            _previewCache,
            _coverCache,
            _wardrobe,
            _autoCapture,
            _presetService,
            _appearance,
            objectTable,
            _wardrobeV3,
            SaveConfig,
            () => _mainWindow.IsOpen = true,
            _modSource as PenumbraAdapter,
            penumbraConfigDir,
            () =>
            {
                try { commandManager.ProcessCommand("/glamourer"); }
                catch { }
            });

        _windowSystem.AddWindow(_mainWindow);
        _windowSystem.AddWindow(_inboxWindow);
        _windowSystem.AddWindow(_settingsWindow);
        _windowSystem.AddWindow(_captureOverlayWindow);
        _windowSystem.AddWindow(_minimalWardrobeWindow);

        if (_modSource is PenumbraAdapter penAdapter)
        {
            penAdapter.SubscribePostEnabledDraw(DrawPenumbraQuickIncludeButton);
            penAdapter.SubscribeModSettingChanged((colId, modDir) =>
            {
                _wardrobe.SyncTemporaryModFromCollectionSettings(colId, modDir);
                _wardrobe.RecordActiveCharacterModChange(colId, modDir);
                var active = _config.Presets?.FirstOrDefault(p => string.Equals(p.Id, _presetService.ActivePresetId, StringComparison.OrdinalIgnoreCase));
                var activeMod = active?.EnabledMods?.Any(m => string.Equals(m.ModDir, modDir, StringComparison.OrdinalIgnoreCase)) == true;
                var entry = _indexService.GetAllEntriesSnapshot().FirstOrDefault(m => string.Equals(m.DirectoryName, modDir, StringComparison.OrdinalIgnoreCase));
                if (_presetService.ActivePresetId != null && (activeMod || entry?.IsBaseBodyMod != true) && !_presetService.IsApplying && !_wardrobe.IsApplying && !_wardrobe.IsPenumbraTryOnActive)
                    _presetService.MarkActivePresetTweaked();
            });
        }
        if (_appearance is GlamourerAdapter glamourerAdapter) glamourerAdapter.SubscribePlayerStateChangedWithType((actorAddr, changeType) =>
        {
            if (objectTable.LocalPlayer is not { } lp || actorAddr != lp.Address || _presetService.IsApplying || _presetService.IsGlaOutfitImportPreviewing || _wardrobe.IsApplying || _wardrobe.IsPenumbraTryOnActive || _wardrobe.IsGlaImportPreviewing) return;
            var job = lp.ClassJob.RowId;
            if (changeType is StateChangeType.Design or StateChangeType.Reset or StateChangeType.Reapply)
                _presetService.OnGlamourerAutomationStateChanged(job);
            else if (changeType is StateChangeType.Customize or StateChangeType.EntireCustomize)
                _wardrobe.MarkActiveCharacterTweaked();
            else
                _presetService.MarkActivePresetTweaked();
        });

        _pi.UiBuilder.Draw += _windowSystem.Draw;
        _pi.UiBuilder.OpenMainUi += ToggleMainWindow;
        _pi.UiBuilder.OpenConfigUi += OpenSettingsWindow;
        // 允许在拍照模式（GPose）中正常打开和显示插件界面
        _pi.UiBuilder.DisableGposeUiHide = true;
        _framework.Update += OnFrameworkUpdate;

        _commands.AddHandler(CmdMain, new CommandInfo(OnCommand) { HelpMessage = "打开/关闭 Mixwell 模组图库" });
        _commands.AddHandler(CmdShort, new CommandInfo(OnCommand) { HelpMessage = "打开/关闭 Mixwell 模组图库（简写）" });
        _commands.AddHandler(CmdDynamicPriority, new CommandInfo(OnDynamicPriorityCommand)
        {
            HelpMessage = "打开 Mixwell 的自动提权设置；/pdp on|off|compact 控制自动排序",
        });

        // 后台增量扫描 Mod 目录，不阻塞游戏启动
        _indexService.StartBackgroundScan(forceFullRescan: false);
    }

    private void OnFrameworkUpdate(IFramework framework)
    {
        var pendingPenumbraAction = _pendingPenumbraAction;
        _pendingPenumbraAction = null;
        if (pendingPenumbraAction != null)
        {
            try { pendingPenumbraAction(); }
            catch (Exception ex) { _chatGui.PrintError($"[Mixwell] Penumbra 试穿失败：{ex.Message}"); }
        }
        FlushPendingConfigSave(force: false);
        _autoCapture.Tick();
        _presetService.Tick();
        _wardrobe.Tick();
        _mainWindow.TickWardrobe();
    }

    private void OnCommand(string command, string args)
    {
        if (args.Trim().Equals("test", System.StringComparison.OrdinalIgnoreCase))
        {
            _selfTest.RunAll();
            return;
        }
        ToggleMainWindow();
    }

    private void ToggleMainWindow()
    {
        _minimalWardrobeWindow.IsOpen = !_minimalWardrobeWindow.IsOpen;
        if (_minimalWardrobeWindow.IsOpen)
            _indexService.RefreshLivePenumbraStatesAndConflicts();
    }

    private void OpenSettingsWindow() => _settingsWindow.IsOpen = true;

    /// <summary>在 Penumbra 模组详情页启用框下方挂载极轻按钮：随手收录或移出 Mixwell 衣橱。</summary>
    private void DrawPenumbraQuickIncludeButton(string modDirectory)
    {
        if (string.IsNullOrWhiteSpace(modDirectory)) return;
        try
        {
            bool wasIncluded = _wardrobeV3.State.WardrobeIncludedDirs.Contains(modDirectory);
            ImGui.SameLine(0, 8f);
            if (wasIncluded)
            {
                ImGui.PushStyleColor(ImGuiCol.Button, new Vector4(0.22f, 0.20f, 0.16f, 0.90f));
                ImGui.PushStyleColor(ImGuiCol.ButtonHovered, new Vector4(0.32f, 0.28f, 0.22f, 0.95f));
                ImGui.PushStyleColor(ImGuiCol.Text, Theme.ColGold);
            }
            else
            {
                ImGui.PushStyleColor(ImGuiCol.Button, new Vector4(0.18f, 0.18f, 0.22f, 0.90f));
                ImGui.PushStyleColor(ImGuiCol.ButtonHovered, new Vector4(0.28f, 0.26f, 0.30f, 0.95f));
                ImGui.PushStyleColor(ImGuiCol.Text, Theme.ColText);
            }
            if (ImGui.SmallButton(wasIncluded ? "✓ 已在 Mixwell 衣橱##mixwell_pen_inc" : "+ 收录到 Mixwell##mixwell_pen_inc"))
            {
                if (wasIncluded)
                {
                    _wardrobeV3.Mutate(s => s.WardrobeIncludedDirs.Remove(modDirectory));
                }
                else
                {
                    _wardrobeV3.Mutate(s =>
                    {
                        s.WardrobeIncludedDirs.Add(modDirectory);
                        s.HiddenModDirs.Remove(modDirectory);
                        s.ArchivedModDirs.Remove(modDirectory);
                    });
                }
            }
            ImGui.PopStyleColor(3);
            if (ImGui.IsItemHovered())
            {
                ImGui.BeginTooltip();
                ImGui.TextUnformatted(wasIncluded ? "点击从 Mixwell 衣橱移出（不删 Penumbra 文件）" : "将此 Mod 收录到 Mixwell 衣橱");
                ImGui.EndTooltip();
            }

            var mod = _indexService.FindByDir(modDirectory) ?? _indexService.GetAllEntriesSnapshot().FirstOrDefault(entry => string.Equals(entry.DirectoryName, modDirectory, StringComparison.OrdinalIgnoreCase));
            bool wasPreviewing = string.Equals(_penumbraPreviewModDir, modDirectory, StringComparison.OrdinalIgnoreCase);
            if (mod != null && ModIndexService.IsGlamourerWearable(mod) && !ModIndexService.IsPureWeaponMod(mod))
            {
                ImGui.SameLine(0, 6f);
                if (wasPreviewing)
                {
                    ImGui.PushStyleColor(ImGuiCol.Button, Theme.ColGold);
                    ImGui.PushStyleColor(ImGuiCol.ButtonHovered, Theme.ColCyan);
                    ImGui.PushStyleColor(ImGuiCol.Text, Theme.ColDarkText);
                }
                else
                {
                    ImGui.PushStyleColor(ImGuiCol.Button, new Vector4(0.16f, 0.16f, 0.19f, 0.90f));
                    ImGui.PushStyleColor(ImGuiCol.ButtonHovered, new Vector4(0.24f, 0.23f, 0.27f, 0.95f));
                    ImGui.PushStyleColor(ImGuiCol.Text, Theme.ColText);
                }

                if (ImGui.SmallButton(wasPreviewing ? "试穿中##mixwell_pen_try" : "试穿##mixwell_pen_try"))
                {
                    if (wasPreviewing)
                    {
                        _pendingPenumbraAction = () =>
                        {
                            _wardrobe.RestorePenumbraUnlockedTryOn(out _);
                            _penumbraPreviewModDir = null;
                        };
                        _penumbraPreviewModDir = null;
                    }
                    else
                    {
                        var scope = mod.HairIds != null && mod.HairIds.Count > 0 && (mod.VanillaItems == null || mod.VanillaItems.Count == 0)
                            ? WardrobeApplyScope.Hair
                            : WardrobeApplyScope.OutfitSet;
                        _pendingPenumbraAction = () =>
                        {
                            if (_wardrobe.TryOnUnlockedFromPenumbra(mod, scope, out var fb))
                                _penumbraPreviewModDir = modDirectory;
                            else if (!string.IsNullOrWhiteSpace(fb))
                                _chatGui.PrintError($"[Mixwell] {fb}");
                        };
                    }
                }
                ImGui.PopStyleColor(3);
                if (ImGui.IsItemHovered())
                {
                    ImGui.BeginTooltip();
                    ImGui.TextUnformatted(wasPreviewing ? "点击还原试穿前的穿搭" : "临时试穿到角色身上看效果（不改 Penumbra 启用状态）");
                    ImGui.EndTooltip();
                }
            }

            if (!string.IsNullOrWhiteSpace(_penumbraPreviewModDir) && !string.Equals(_penumbraPreviewModDir, modDirectory, StringComparison.OrdinalIgnoreCase))
            {
                ImGui.SameLine(0, 6f);
                if (ImGui.SmallButton("还原##mixwell_pen_restore"))
                {
                    _pendingPenumbraAction = () =>
                    {
                        _wardrobe.RestorePenumbraUnlockedTryOn(out _);
                        _penumbraPreviewModDir = null;
                    };
                    _penumbraPreviewModDir = null;
                }
                if (ImGui.IsItemHovered())
                {
                    ImGui.BeginTooltip();
                    ImGui.TextUnformatted("还原开始试穿前的穿搭");
                    ImGui.EndTooltip();
                }
            }
        }
        catch
        {
        }
    }

    /// <summary>保留原独立插件的 /pdp 命令语义：on/off/compact 直接生效，其余参数打开并切到自动提权页。</summary>
    private void OnDynamicPriorityCommand(string command, string args)
    {
        var trimmed = args.Trim();
        if (string.Equals(trimmed, "on", StringComparison.OrdinalIgnoreCase))
        {
            _config.DynamicPriority.Enabled = true;
            SaveConfig();
            _chatGui.Print("[动态排序] 已开启自动动态优先级排序。");
            return;
        }

        if (string.Equals(trimmed, "off", StringComparison.OrdinalIgnoreCase))
        {
            _config.DynamicPriority.Enabled = false;
            SaveConfig();
            _chatGui.Print("[动态排序] 已暂停自动动态优先级排序。");
            return;
        }

        if (string.Equals(trimmed, "compact", StringComparison.OrdinalIgnoreCase))
        {
            var count = _dynamicPriorityService.CompactCurrentCollectionPriorities();
            _chatGui.Print($"[动态排序] 已压缩重排当前集合的动态优先级（调整了 {count} 个 Mod）。");
            return;
        }

        _settingsWindow.OpenToDynamicPriorityTab();
    }

    private void SaveConfig()
    {
        lock (_saveConfigLock)
        {
            _configSavePending = false;
            _configSaveDueUtc = DateTime.MaxValue;
        }
        _indexService?.BumpRevision();
        _pi.SavePluginConfig(_config);
    }

    /// <summary>防抖保存配置：合并 500ms 内的连续滑条/输入修改，减少主线程同步写盘卡顿。</summary>
    private void ScheduleSaveConfig()
    {
        _indexService?.BumpRevision();
        lock (_saveConfigLock)
        {
            _configSavePending = true;
            _configSaveDueUtc = DateTime.UtcNow.AddMilliseconds(ConfigSaveDebounceMs);
        }
    }

    private void FlushPendingConfigSave(bool force)
    {
        bool shouldSave = false;
        lock (_saveConfigLock)
        {
            if (_configSavePending && (force || DateTime.UtcNow >= _configSaveDueUtc))
            {
                _configSavePending = false;
                _configSaveDueUtc = DateTime.MaxValue;
                shouldSave = true;
            }
        }
        if (shouldSave)
            _pi.SavePluginConfig(_config);
    }

    /// <summary>设置窗口「恢复默认窗口位置与大小」按钮的回调：转交主窗口处理（此时主窗口早已构造完成）。</summary>
    private void ResetMainWindowGeometryFromSettings()
    {
        _mainWindow.ResetWindowGeometryToDefault();
    }

    private void OpenGuideTourFromSettings()
    {
        _mainWindow.IsOpen = true;
        _mainWindow.OpenGuideTourFromSettings();
    }

    public void Dispose()
    {
        // 先把主窗口尚未到防抖时间的拖拽/缩放以及待落盘的配置立即刷盘（此后窗口不再绘制，不会再有机会保存）。
        _mainWindow.FlushWindowGeometryOnUnload();
        FlushPendingConfigSave(force: true);

        _commands.RemoveHandler(CmdMain);
        _commands.RemoveHandler(CmdShort);
        _commands.RemoveHandler(CmdDynamicPriority);
        _framework.Update -= OnFrameworkUpdate;
        _pi.UiBuilder.Draw -= _windowSystem.Draw;
        _pi.UiBuilder.OpenMainUi -= ToggleMainWindow;
        _pi.UiBuilder.OpenConfigUi -= OpenSettingsWindow;

        _windowSystem.RemoveAllWindows();
        foreach (var m in _featureModules)
            m.Dispose();

        // 先停掉自动提权：取消框架 Update 与全部 Penumbra IPC 订阅，再释放它依赖的试穿/整套服务。
        _dynamicPriorityService.Dispose();
        _inbox.Dispose();
        _wardrobe.Dispose();
        _presetService.Dispose();
        _simpleHeels.Dispose();
        _customizePlus.Dispose();
        _autoCapture.Dispose();
        _gearsetSwitcher.Dispose();
        _coverCache.Dispose();
        _previewCache.Dispose();
        _indexService.Dispose();
        (_appearance as IDisposable)?.Dispose();
        _modSource.Dispose();
    }
}


