using System;
using System.IO;

namespace AdManagerPro.Core.Configuration;

/// <summary>
/// 全局唯一的 SQLite 数据库路径解析。
/// 桌面端与 Windows 服务必须打开同一个文件，否则审计日志、审批单、自动化任务互不可见。
/// </summary>
public static class DbPaths
{
    /// <summary>文件名。</summary>
    public const string DbFileName = "admanager.db";

    /// <summary>环境变量覆盖：设置后以它为准（部署到自定义目录或测试用）。</summary>
    public const string EnvVarName = "ADMANAGERPRO_DB";

    private const string FolderName = "AdManagerPro";

    /// <summary>新版本统一使用的公共数据目录：%ProgramData%\AdManagerPro\admanager.db。</summary>
    public static string DefaultDbPath()
    {
        var overridden = Environment.GetEnvironmentVariable(EnvVarName);
        if (!string.IsNullOrWhiteSpace(overridden))
        {
            return Path.GetFullPath(overridden.Trim());
        }

        var root = Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);
        if (string.IsNullOrWhiteSpace(root))
        {
            root = AppContext.BaseDirectory;
        }

        return Path.Combine(Path.Combine(root, FolderName), DbFileName);
    }

    /// <summary>旧版本路径：程序目录下的 admanager.db（仅用于数据迁移）。</summary>
    public static string LegacyDbPath()
    {
        return Path.Combine(AppContext.BaseDirectory, DbFileName);
    }

    /// <summary>
    /// 解析实际使用的数据库路径，并在首次启动时把程序目录下的旧库迁移过来。
    /// 目录创建或迁移失败时退回旧路径，绝不因为路径问题让程序起不来。
    /// </summary>
    public static string Resolve()
    {
        var target = DefaultDbPath();
        var legacy = LegacyDbPath();

        if (string.Equals(Path.GetFullPath(target), Path.GetFullPath(legacy), StringComparison.OrdinalIgnoreCase))
        {
            return target;
        }

        try
        {
            var dir = Path.GetDirectoryName(target);
            if (!string.IsNullOrEmpty(dir))
            {
                Directory.CreateDirectory(dir);
            }

            if (!File.Exists(target) && File.Exists(legacy))
            {
                MigrateLegacy(legacy, target);
            }

            return target;
        }
        catch (Exception ex)
        {
            Serilog.Log.Warning(ex, "无法使用公共数据目录 {Target}，退回程序目录 {Legacy}", target, legacy);
            return legacy;
        }
    }

    /// <summary>
    /// 旧库搬迁：SQLite 需要连 -wal / -shm 一起搬，否则最近提交的事务会丢。
    /// </summary>
    private static void MigrateLegacy(string legacy, string target)
    {
        File.Copy(legacy, target, false);

        foreach (var suffix in new[] { "-wal", "-shm" })
        {
            var from = legacy + suffix;
            if (File.Exists(from))
            {
                File.Copy(from, target + suffix, false);
            }
        }

        Serilog.Log.Information("已将旧数据库迁移到公共数据目录：{Legacy} -> {Target}", legacy, target);
    }
}
