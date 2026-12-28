# Mixwell 3.0 精简版完整开发与 UI 精修任务书（长期规范）

## 一、环境与硬约束（必读，严禁违反）
- **仓库路径**：`C:\Projects\Mixwell`
- **当前分支**：`feat/v3-minimal`（基于稳定版 `v0.2.9.3` commit `a546568` 切出；不要在 `main` 开发，不要未经允许推远端）
- **构建命令**：必须使用本机 .NET 10 SDK（系统 PATH 默认是 .NET 8，会报错）：
  - `"C:\Users\呱呱\.dotnet\dotnet.exe" build -c Release`
  - `"C:\Users\呱呱\.dotnet\dotnet.exe" test`
- **本地部署目录**：`C:\gla\Mixwell`（每阶段编译通过后复制产物到此目录供游戏内实测）
- **外部插件依赖（仅限 2 个）**：只联动 `Penumbra` 与 `Glamourer`（仓库内现有 `SimpleHeelsAdapter` / `CustomizePlusAdapter` 保持不动，不要耦合进 3.0 主流程）。
- **严禁触碰旧 UI**：绝对不要修改、重构或大段读取旧版 `Mixwell/UI/MainWindow*.cs`。3.0 新建独立极简窗口体系，旧窗口仅在设置里保留切换回退入口。
- **严禁动字体栈**：新 UI 直接使用 Dalamud 默认中文字体 + `UiBuilder.IconFont`，严禁自定义 `AddFontFromFileTTF` 或修改字体图集，杜绝中文乱码/字体崩坏。
- **明确不做的范围（禁止擅自加戏）**：
  - 不做“单 Mod 底层强拆 / 资源依赖闭包引擎”
  - 不做 Penumbra 内部右键菜单注入
  - 不做本地 AI 识图 / 以图搜衣
  - 不做后台独立人台棚拍 / 透明背景渲染 / 自动裁切 4 部位封面
  - 不做发型自由拆件（前发/后发拆分）
  - 不做角色卡导入导出分享

---

## 二、核心设计原则
1. **默认空衣橱，用户掌控收录**：
   - `ModIndexService` 仍在后台快速增量扫描 Penumbra 目录，但衣橱前台默认为空，只显示 `WardrobeIncludedDirs` 里的 Mod。
   - 首次打开衣橱居中显示 `+ 从 Penumbra 收录`；`移出衣橱` 只是从名单移除（可 `Ctrl+Z` 撤回），绝不删除 Penumbra 原文件。
   - Penumbra 有新安装的 Mod 时，仅在顶栏 `⋯` 按钮右上角显示柔和青色提示点，不自动塞进衣橱。
2. **双层临时优先级试穿 + 跨页自由混搭**：
   - **底层（临时优先级 `500`）= 跨种族角色卡**
   - **表层（临时优先级 `600+` 递增）= 服装混搭层**
3. **三大安全门**：
   - 按 `角色名@服务器` 隔离快照 + 还原前 Glamourer 外部修改检测
   - 修原版头饰/装备回退 Bug + 默认锁死发型
   - 头部/发型默认开启 `☑ 仅看当前种族可用` + 后端拦截不适配穿戴

---

## 三、UI 强制 4 文件解耦架构
1. **`Mixwell/UI/Theme.cs`**：纯视觉常量层（深蓝灰 `#141D26` / 卡片 `#1B2733` / Hover `#223140` / 细边框 `#2A3B4C` / Hover 边框 `#3D556E` / 青蓝 `#55CBE8` / 主字 `#E6EEF5` / 次字 `#8FA3B8`，4/8px 栅格，`HexToU32` ABGR 转换，`ImGuiHelpers.GlobalScale` DPI 缩放）。
2. **`Mixwell/UI/ModCoverCache.cs`**：非阻塞异步纹理缓存（`ITextureProvider.GetFromFile`，每帧最多 3 个新加载请求，LRU 200 张上限，`Invalidate(path)` 抓拍后即时刷新）。
3. **`Mixwell/UI/ModCardWidget.cs`**：纯 `ImDrawList` 自绘组件库（零业务耦合）：`DrawModCard`（5 层精绘、`DeltaTime * 12f` Lerp hover、3:4 `AddImageRounded(RoundCornersTop)` + `CalcCoverUv(0.25f)` 偏顶取景、暗色胶囊底衬角标、`TruncateWithEllipsis` 中文像素截断、`SetNextItemAllowOverlap` 防穿透）、`DrawCategoryTab`、`DrawEquippedPill`、`DrawToast`。
4. **`Mixwell/UI/MinimalWardrobeWindow.cs`**：主窗口状态与布局调度（调用 `WardrobeV3Service`、`ModCoverCache`、`ModCardWidget`，使用 `ImGuiListClipper` 按行虚拟化）。

---

## 四、后期双 AI 视觉精修铁律（单文件投喂法）
- 调审美时**绝不把 `MinimalWardrobeWindow.cs` 或整个仓库喂给 AI**，只投喂 `Theme.cs` + `ModCardWidget.cs`。
- 截图发给视觉模型挑出最影响高级感的 3 个具体排版/对比度/对齐/留白问题，再严格仅改 `Theme.cs` 和 `ModCardWidget.cs`，保持业务逻辑、方法签名、字体栈、`HexToU32`、`GlobalScale`、`Lerp`、`SetNextItemAllowOverlap` 完整无损。
