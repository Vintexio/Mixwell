using System;
using System.IO;
using Dalamud.Plugin;
using Dalamud.Plugin.Services;
using Newtonsoft.Json;

namespace ModAtlas;

/// <summary>
/// 旧 ModAtlas → Mixwell 的无感迁移（InternalName 改为 Mixwell 后，Dalamud 会改用全新的配置路径）。
/// 必须在 Plugin 构造函数里、调用 _pi.GetPluginConfig() 之前执行；任何失败都只记日志，不阻塞插件启动。
/// 旧文件/旧目录只读取、不删除，作为用户的回退备份。
/// </summary>
public static class MixwellMigration
{
    private const string LegacyConfigFileName = "ModAtlas.json";
    private const string LegacyDataDirectoryName = "ModAtlas";

    /// <summary>
    /// 迁移旧配置与旧数据目录。newConfigPath 对应 <see cref="IDalamudPluginInterface.ConfigFile"/>，
    /// dataDir 对应 <see cref="IDalamudPluginInterface.GetPluginConfigDirectory"/>（本插件为 ...\pluginConfigs\Mixwell）。
    /// </summary>
    public static void Run(IDalamudPluginInterface pi, IPluginLog log)
    {
        try
        {
            var dataDir = pi.GetPluginConfigDirectory();
            if (string.IsNullOrWhiteSpace(dataDir))
                return;

            var configRoot = Path.GetDirectoryName(dataDir.TrimEnd('\\', '/'));
            if (string.IsNullOrEmpty(configRoot))
                return;

            // 1) 配置文件迁移：只有新 Mixwell.json 尚不存在、旧 ModAtlas.json 存在时才迁移。
            if (!pi.ConfigFile.Exists)
            {
                var legacyConfigPath = Path.Combine(configRoot, LegacyConfigFileName);
                if (File.Exists(legacyConfigPath))
                {
                    TryMigrateConfigFile(
                        legacyConfigPath,
                        pi.SavePluginConfig,
                        message => log.Information(message),
                        (ex, message) => log.Warning(ex, message));
                }
            }

            // 2) 缓存与封面目录迁移：只补齐新目录里没有的文件，已存在的新文件一律不覆盖。
            var oldDataDir = Path.Combine(configRoot, LegacyDataDirectoryName);
            if (Directory.Exists(oldDataDir))
            {
                TryMigrateDataDirectory(
                    oldDataDir,
                    dataDir,
                    message => log.Information(message),
                    (ex, message) => log.Warning(ex, message));
            }
        }
        catch (Exception ex)
        {
            // 日志服务本身异常时也不能阻断启动。
            try { log.Warning(ex, "[Mixwell] 检查旧 ModAtlas 数据时出错，已跳过迁移并继续启动。"); } catch { }
        }
    }

    /// <summary>
    /// 把旧 ModAtlas.json 读成 Configuration 并交给回调保存。
    /// Replace：避免 JSON.NET 把旧文件里的集合追加到默认初始化器上（重复项）。
    /// TypeNameHandling.None：旧文件根对象带有 "$type": "ModAtlas.Configuration, ModAtlas"，
    /// 改名后该程序集类型已无法解析；None 会直接忽略这些元数据，按目标类型反序列化。
    /// </summary>
    internal static bool TryMigrateConfigFile(
        string legacyConfigPath,
        Action<Configuration> save,
        Action<string> info,
        Action<Exception, string> warn)
    {
        try
        {
            var settings = new JsonSerializerSettings
            {
                ObjectCreationHandling = ObjectCreationHandling.Replace,
                TypeNameHandling = TypeNameHandling.None,
            };
            var migrated = JsonConvert.DeserializeObject<Configuration>(
                File.ReadAllText(legacyConfigPath), settings);
            if (migrated == null)
            {
                SafeWarn(warn, new InvalidDataException("旧配置内容为空或无法识别。"),
                    $"[Mixwell] 旧 ModAtlas 配置为空或无法识别，已跳过迁移：{legacyConfigPath}");
                return false;
            }

            save(migrated);
            SafeInfo(info, "[Mixwell] 已自动迁移旧 ModAtlas 配置。");
            return true;
        }
        catch (Exception ex)
        {
            SafeWarn(warn, ex, $"[Mixwell] 自动迁移旧 ModAtlas 配置失败，已跳过并继续启动：{legacyConfigPath}");
            return false;
        }
    }

    /// <summary>
    /// 把旧目录（mod_index_cache_v4.json、thumbnails/previews 等所有子目录与缓存文件）递归补齐到新目录。
    /// 返回本次实际拷贝的文件数；已有同名目标文件绝不覆盖。
    /// </summary>
    internal static int TryMigrateDataDirectory(
        string oldDataDir,
        string dataDir,
        Action<string> info,
        Action<Exception, string> warn)
    {
        var copiedFiles = 0;
        try
        {
            if (!Directory.Exists(oldDataDir))
                return 0;

            Directory.CreateDirectory(dataDir);
            CopyMissingEntries(oldDataDir, dataDir, ref copiedFiles, warn);
            if (copiedFiles > 0)
                SafeInfo(info, $"[Mixwell] 已自动迁移旧 ModAtlas 缓存与封面数据（补齐 {copiedFiles} 个文件）。");
        }
        catch (Exception ex)
        {
            SafeWarn(warn, ex, $"[Mixwell] 自动迁移旧 ModAtlas 数据目录未完全成功，已保留已完成部分并继续启动：{oldDataDir}");
        }
        return copiedFiles;
    }

    private static void CopyMissingEntries(
        string sourceDir,
        string targetDir,
        ref int copiedFiles,
        Action<Exception, string> warn)
    {
        string[] files;
        try
        {
            files = Directory.GetFiles(sourceDir);
        }
        catch (Exception ex)
        {
            SafeWarn(warn, ex, $"[Mixwell] 读取旧 ModAtlas 目录失败，已跳过：{sourceDir}");
            files = Array.Empty<string>();
        }

        foreach (var sourceFile in files)
        {
            var targetFile = Path.Combine(targetDir, Path.GetFileName(sourceFile));
            try
            {
                if (File.Exists(targetFile))
                    continue;
                File.Copy(sourceFile, targetFile, overwrite: false);
                copiedFiles++;
            }
            catch (IOException) when (File.Exists(targetFile))
            {
                // 目标文件已被新版本写入（或并发产生）：保留新文件。
            }
            catch (Exception ex)
            {
                SafeWarn(warn, ex, $"[Mixwell] 迁移旧 ModAtlas 文件失败，已跳过：{sourceFile}");
            }
        }

        string[] subDirs;
        try
        {
            subDirs = Directory.GetDirectories(sourceDir);
        }
        catch (Exception ex)
        {
            SafeWarn(warn, ex, $"[Mixwell] 读取旧 ModAtlas 子目录失败，已跳过：{sourceDir}");
            subDirs = Array.Empty<string>();
        }

        foreach (var sourceSubDir in subDirs)
        {
            try
            {
                // 不跟随符号链接/联接点，避免循环拷贝或越出旧目录范围。
                if ((File.GetAttributes(sourceSubDir) & FileAttributes.ReparsePoint) != 0)
                    continue;

                var targetSubDir = Path.Combine(targetDir, Path.GetFileName(sourceSubDir));
                if (!Directory.Exists(targetSubDir))
                    Directory.CreateDirectory(targetSubDir);
                CopyMissingEntries(sourceSubDir, targetSubDir, ref copiedFiles, warn);
            }
            catch (Exception ex)
            {
                SafeWarn(warn, ex, $"[Mixwell] 迁移旧 ModAtlas 子目录失败，已跳过：{sourceSubDir}");
            }
        }
    }

    private static void SafeInfo(Action<string> info, string message)
    {
        try { info(message); } catch { }
    }

    private static void SafeWarn(Action<Exception, string> warn, Exception ex, string message)
    {
        try { warn(ex, message); } catch { }
    }
}
