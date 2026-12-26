# Mixwell · FF14 国服卫月（Dalamud CN）时尚衣橱与混搭插件

> Mixwell（原名 ModAtlas）——把大库索引、整套穿搭与试穿出图放进游戏里的时尚衣橱与混搭工作台。

面向超大型 Penumbra Mod 库（如 1,800+ Mod / 数百 GB）设计的游戏内衣橱与混搭插件：大库极速索引、Lumina 中文装备自动分类、冲突独占启用，并深度联动 **Penumbra IPC**、**Glamourer IPC**、**SimpleHeels** 与 **Customize+**（整套试穿 / 染色 / 批量自动生成封面、三级高跟、体型联动，以及收件箱防呆导入）。

## 核心架构（可扩展、不写死）

所有外部依赖与功能模块均通过 `Core/Interfaces/Interfaces.cs` 解耦（代码命名空间与工程名保留 `ModAtlas`，仅为避免无谓的大范围改动）：

- `IModSourceAdapter` → 默认实现 `PenumbraAdapter`（升级 API 或更换底层引擎只需修改该文件）
- `IAppearanceAdapter` → 默认实现 `GlamourerAdapter`（未启用 Glamourer 时自动优雅降级）
- `IModClassifier` → 可插拔分类管线，默认串联 `LuminaPathClassifier`（国服中文装备名反查）+ `KeywordRuleClassifier`（自定义关键词规则），后续可直接追加 AI 分类器
- `IFeatureModule` → 主窗口页签扩展槽位，第二阶段「外观预设快照」、第三阶段「按职业/场景自动切换」直接注册即可挂载，无需改写主窗口代码

## 卫月（Dalamud CN）测试插件加载步骤

1. 在游戏内输入 `/xlsettings` 打开卫月设置。
2. 切换到 **实验性（Experimental）** 标签页。
3. 在 **测试插件目录（Dev Plugin Locations）** 中添加编译输出目录：
   `C:\Projects\Mixwell\Mixwell\bin\Release\net10.0-windows`
4. 保存并打开 `/xlplugins` → **测试插件（Dev Plugins）** → 启用 **Mixwell**。
5. 游戏内输入 `/mixwell` 或 `/mix` 打开主面板（旧的 `/modatlas`、`/ma` 不再注册；自动提权仍为 `/pdp`）。

> 首次以 Mixwell 启动时，会自动把旧 `ModAtlas` 配置、索引缓存与 `previews` / 缩略图等数据补齐迁移到 `Mixwell` 的配置目录；已有新文件不会被覆盖，旧数据保留不删，单文件失败只记日志不阻塞启动。

## 本地编译与部署

运行项目根目录下的 `build.ps1` 即可自动编译 `Release` 版本，并部署到 `C:\gla\Mixwell\`：

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File C:\Projects\Mixwell\build.ps1
```

部署产物为 `C:\gla\Mixwell\Mixwell.dll`、`C:\gla\Mixwell\Mixwell.json`、插件图标 `C:\gla\Mixwell\images\icon.png`（512×512 PNG，柔雾蔷薇版）及运行时依赖；`images\icon.png` 由工程文件复制到构建输出目录，部署脚本以 `-Recurse` 连同子目录一起复制，并校验 DLL、清单与图标三件产物均已落地。脚本还会先清理输出目录与目标目录中残留的旧 `ModAtlas.dll` / `ModAtlas.json` / `ModAtlas.pdb` / `ModAtlas.deps.json` 产物。
