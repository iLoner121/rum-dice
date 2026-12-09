namespace RumDice.Framework;

public enum RuntimeEnvError {
    None = 0,
    InvalidRootDir = 1,
    InvalidRepositoryRoot = 2,
    InvalidLogDir = 3
}

/// <summary>
/// 不可变的只读运行环境上下文：统一聚合启动配置 <see cref="AppSetting"/> 与一次性校验后的运行时路径布局。
/// </summary>
public sealed class RuntimeEnv {
    private static readonly string[] LogSegments = ["Log"];

    public AppSetting Setting { get; }
    public string RootDir { get; }
    public string DataDir { get; }
    public string LogDir { get; }
    public string RepositoryRootRelative { get; }
    public string? ConfigPath { get; }

    internal string[] RepositoryRootSegments { get; }

    private RuntimeEnv(
        AppSetting setting,
        string rootDir,
        string dataDir,
        string logDir,
        string repositoryRootRelative,
        string[] repositoryRootSegments,
        string? configPath) {
        Setting = setting;
        RootDir = rootDir;
        DataDir = dataDir;
        LogDir = logDir;
        RepositoryRootRelative = repositoryRootRelative;
        RepositoryRootSegments = repositoryRootSegments;
        ConfigPath = configPath;
    }

    public static bool TryCreate(
        string rootDir,
        AppSetting? setting,
        out RuntimeEnv? env,
        out RuntimeEnvError error,
        string? configPath = null) {
        env = null;

        if (string.IsNullOrWhiteSpace(rootDir)) {
            error = RuntimeEnvError.InvalidRootDir;
            return false;
        }

        string fullRootDir;
        try {
            fullRootDir = Path.GetFullPath(rootDir);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException) {
            error = RuntimeEnvError.InvalidRootDir;
            return false;
        }

        var effectiveSetting = setting ?? new AppSetting();
        string repositoryRoot = effectiveSetting.FileConfig?.RepositoryRoot ?? string.Empty;

        if (!StoragePathGuard.TryNormalizeRelativeDirectory(
                repositoryRoot,
                allowEmpty: false,
                allowTrailingSlash: false,
                out string[] repoSegments,
                out string normalizedRepo) ||
            !StoragePathGuard.TryResolveContainedPath(
                fullRootDir,
                repoSegments,
                checkFinalSegmentSymlink: true,
                out string dataDir)) {
            error = RuntimeEnvError.InvalidRepositoryRoot;
            return false;
        }

        if (!StoragePathGuard.TryResolveContainedPath(
                fullRootDir,
                LogSegments,
                checkFinalSegmentSymlink: true,
                out string logDir)) {
            error = RuntimeEnvError.InvalidLogDir;
            return false;
        }

        env = new RuntimeEnv(
            effectiveSetting,
            fullRootDir,
            dataDir,
            logDir,
            normalizedRepo,
            repoSegments,
            configPath);
        error = RuntimeEnvError.None;
        return true;
    }

    public static RuntimeEnv Create(
        string rootDir,
        AppSetting? setting = null,
        string? configPath = null) {
        if (TryCreate(rootDir, setting, out var env, out var error, configPath) && env is not null)
            return env;

        throw error switch {
            RuntimeEnvError.InvalidRootDir => new ArgumentException(
                "Instance root directory cannot be empty or invalid.",
                nameof(rootDir)),
            RuntimeEnvError.InvalidRepositoryRoot => new ArgumentException(
                "FileConfig.RepositoryRoot must be a non-empty relative directory path using '/' within the instance directory and cannot traverse symbolic links.",
                nameof(setting)),
            RuntimeEnvError.InvalidLogDir => new ArgumentException(
                "Log directory within the instance directory cannot be a symbolic link.",
                nameof(rootDir)),
            _ => new ArgumentException("Invalid runtime environment configuration.")
        };
    }
}
