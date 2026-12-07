using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using RumDice.Framework;

namespace RumDice.Core.Startup;

internal sealed record LaunchConfiguration(string ConfigPath, AppSetting Settings)
{
    public string RootDirectory => Path.GetDirectoryName(ConfigPath)!;

    public static LaunchConfiguration Load(string path, bool run)
    {
        JObject json;
        using (var reader = new StreamReader(path))
        using (var parser = new JsonTextReader(reader) { DateParseHandling = DateParseHandling.None })
        {
            json = JObject.Load(parser, new JsonLoadSettings
            {
                DuplicatePropertyNameHandling = DuplicatePropertyNameHandling.Error
            });
            if (parser.Read())
                throw new InvalidDataException("Expected a single JSON object.");
        }

        RejectAmbiguousFields(json, "configuration");
        var server = ReadSection(json, "ServerConfig");
        ValidateTypes(server, "ServerConfig", JTokenType.Boolean, "QQbot", "KOOKbot");
        ValidateTypes(server, "ServerConfig", JTokenType.String, "Location", "KookToken");
        ValidateTypes(server, "ServerConfig", JTokenType.Integer, "Port");
        var user = ReadSection(json, "UserConfig");
        ValidateTypes(user, "UserConfig", JTokenType.Boolean, "IsListen", "IsUsingPlugin", "IsLocked");
        ValidateTypes(user, "UserConfig", JTokenType.Integer,
            "MaxThreadCount", "RecvWakeDuration", "SendWakeDuration", "MinDuration", "MaxDuration");
        var logging = ReadSection(json, "LoggerConfig");
        ValidateTypes(logging, "LoggerConfig", JTokenType.Boolean, "ShowDetail", "OutputDetail");
        ValidateLogLevel(logging, "Level");
        ValidateLogLevel(logging, "OutputLevel");
        var files = ReadSection(json, "FileConfig");
        ValidateTypes(files, "FileConfig", JTokenType.String,
            "RepositoryRoot", "ReturnWordTable", "ReturnWordBackup", "DefaultRes");

        var settings = json.ToObject<AppSetting>()!;
        ValidateRange(settings.UserConfig);
        string instanceRoot = Path.GetDirectoryName(path)!;
        ValidateRepositoryRoot(instanceRoot, settings.FileConfig.RepositoryRoot);
        ValidateFixedLogDirectory(instanceRoot);
        ValidateDataFilePath("FileConfig.ReturnWordTable", settings.FileConfig.ReturnWordTable);
        ValidateDataFilePath("FileConfig.ReturnWordBackup", settings.FileConfig.ReturnWordBackup);
        ValidateDataFilePath("FileConfig.DefaultRes", settings.FileConfig.DefaultRes);

        if (run && (server?.GetValue("QQbot", StringComparison.OrdinalIgnoreCase) is null ||
                    server.GetValue("KOOKbot", StringComparison.OrdinalIgnoreCase) is null))
            throw new InvalidDataException("ServerConfig.QQbot and ServerConfig.KOOKbot must be explicit booleans in run mode.");

        var platforms = settings.ServerConfig;
        if (run && !platforms.QQbot && !platforms.KOOKbot)
            throw new InvalidDataException("Enable a platform in ServerConfig or use check mode.");

        if (run ? platforms.QQbot : server?.GetValue("QQbot", StringComparison.OrdinalIgnoreCase)?.Value<bool>() == true)
        {
            if (Uri.CheckHostName(platforms.Location) == UriHostNameType.Unknown)
                throw new InvalidDataException("ServerConfig.Location must be a hostname or IP address.");
            if (platforms.Port == 0)
                throw new InvalidDataException("ServerConfig.Port must be between 1 and 65535.");
        }

        if (run && platforms.KOOKbot &&
            (string.IsNullOrWhiteSpace(platforms.KookToken) ||
             new[] { "xxx", "token", "your_token", "your-token", "replace-me" }
                 .Contains(platforms.KookToken.Trim(), StringComparer.OrdinalIgnoreCase)))
            throw new InvalidDataException("ServerConfig.KookToken must contain a real KOOK bot credential.");

        return new LaunchConfiguration(path, settings);
    }

    private static JObject? ReadSection(JObject json, string name)
    {
        var value = json.GetValue(name, StringComparison.OrdinalIgnoreCase);
        if (value is null)
            return null;
        if (value is not JObject section)
            throw new InvalidDataException($"{name} must be a JSON object.");

        RejectAmbiguousFields(section, name);
        return section;
    }

    private static void RejectAmbiguousFields(JObject section, string sectionName)
    {
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (section.Properties().Any(property => !names.Add(property.Name)))
            throw new InvalidDataException($"{sectionName} has duplicate fields with different casing.");
    }

    private static void ValidateTypes(JObject? section, string sectionName, JTokenType type, params string[] fields)
    {
        foreach (var field in fields)
        {
            var value = section?.GetValue(field, StringComparison.OrdinalIgnoreCase);
            if (value is not null && value.Type != type)
                throw new InvalidDataException($"{sectionName}.{field} must be {type}.");
            if (type == JTokenType.Integer && value is not null && !int.TryParse(value.ToString(), out _))
                throw new InvalidDataException($"{sectionName}.{field} is outside the supported integer range.");
            if (field == "Port" && value is not null && !ushort.TryParse(value.ToString(), out _))
                throw new InvalidDataException("ServerConfig.Port must be between 0 and 65535.");
        }
    }

    private static void ValidateLogLevel(JObject? section, string field)
    {
        var value = section?.GetValue(field, StringComparison.OrdinalIgnoreCase);
        if (value is not null &&
            (value.Type is not (JTokenType.Integer or JTokenType.String) ||
             !Enum.TryParse<LogLevel>(value.ToString(), true, out var level) || !Enum.IsDefined(level)))
            throw new InvalidDataException($"LoggerConfig.{field} must specify a supported log level.");
    }

    private static void ValidateRange(UserConfig user)
    {
        if (user.MaxThreadCount < 1 || user.MaxThreadCount > int.MaxValue - 10)
            throw new InvalidDataException("UserConfig.MaxThreadCount is outside the supported range.");
        if (user.RecvWakeDuration <= 0)
            throw new InvalidDataException("UserConfig.RecvWakeDuration must be positive.");
        if (user.SendWakeDuration <= 0)
            throw new InvalidDataException("UserConfig.SendWakeDuration must be positive.");
        if (user.MinDuration < 0 || user.MinDuration > user.MaxDuration || user.MaxDuration == int.MaxValue)
            throw new InvalidDataException("UserConfig.MinDuration and MaxDuration must be nonnegative and ordered, with MaxDuration below Int32.MaxValue.");
    }

    private static void ValidateRepositoryRoot(string instanceRoot, string value)
    {
        if (!StoragePathGuard.TryNormalizeRelativeDirectory(
                value, allowEmpty: false, allowTrailingSlash: false, out string[] segments, out _) ||
            !StoragePathGuard.TryResolveContainedPath(
                instanceRoot, segments, checkFinalSegmentSymlink: true, out _))
        {
            throw new InvalidDataException(
                "FileConfig.RepositoryRoot must be a non-empty relative directory path using '/' within the instance directory and cannot traverse symbolic links.");
        }
    }

    private static void ValidateFixedLogDirectory(string instanceRoot)
    {
        if (!StoragePathGuard.TryResolveContainedPath(
                instanceRoot, ["Log"], checkFinalSegmentSymlink: true, out _))
        {
            throw new InvalidDataException(
                "Log directory within the instance directory cannot be a symbolic link.");
        }
    }

    private static void ValidateDataFilePath(string field, string value)
    {
        if (!StoragePathGuard.TryNormalizeRelativeFilePath(value, out _, out _))
        {
            throw new InvalidDataException(
                $"{field} must be a relative JSON file path using '/' within FileConfig.RepositoryRoot.");
        }
    }
}
