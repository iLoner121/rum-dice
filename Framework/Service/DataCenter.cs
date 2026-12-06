using System.Collections.Concurrent;
using System.Reflection;
using System.Text;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace RumDice.Framework;

public class DataCenter
{
    private sealed record SnapshotEntry(
        string RelativePath,
        string FullPath,
        string? FileType,
        JObject Document);

    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);
    private static readonly JsonSerializerSettings SerializerSettings = new()
    {
        DateParseHandling = DateParseHandling.None
    };
    private static readonly JsonLoadSettings LoadSettings = new()
    {
        DuplicatePropertyNameHandling = DuplicatePropertyNameHandling.Error
    };
    private static readonly char[] InvalidSegmentChars = Path.GetInvalidFileNameChars();
    private static readonly ConcurrentDictionary<Type, string?> DeclaredFileTypes = new();

    public static DataCenter? Instance { get; private set; }

    private readonly IRumLogger _logger;
    private readonly object _writeLock = new();
    private readonly ConcurrentDictionary<string, SnapshotEntry> _snapshots = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, DataFileIssue> _issuesByPath = new(StringComparer.Ordinal);
    private string? _root;

    public AppSetting AppSetting { get; private set; } = new();

    public DataCenter(IRumLogger logger)
    {
        ArgumentNullException.ThrowIfNull(logger);
        _logger = logger;
        Instance = this;
    }

    public void Initialize(AppSetting appSetting, string rootDirectory)
    {
        ArgumentNullException.ThrowIfNull(appSetting);
        ArgumentNullException.ThrowIfNull(rootDirectory);

        string resolvedRoot = ConfiguredDirectory.Resolve(rootDirectory, appSetting.FileConfig.RepositoryRoot);
        lock (_writeLock)
        {
            AppSetting = appSetting;
            _root = resolvedRoot;
            _snapshots.Clear();
            _issuesByPath.Clear();
        }
    }

    public ValueTask ScanAll()
    {
        lock (_writeLock)
        {
            _snapshots.Clear();
            _issuesByPath.Clear();

            if (_root is null)
            {
                _logger.Warn("DataCenter", "未初始化数据根目录，跳过扫描");
                return ValueTask.CompletedTask;
            }

            if (!Directory.Exists(_root))
            {
                // 启动扫描只读取已有资源，不自动创建缺失目录。
                return ValueTask.CompletedTask;
            }

            string[] files;
            try
            {
                files = Directory.GetFiles(_root, "*.json", SearchOption.AllDirectories);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or DirectoryNotFoundException)
            {
                _logger.Error(ex, $"扫描数据目录失败：{_root}");
                return ValueTask.CompletedTask;
            }

            var candidates = new List<(string RelativePath, string FullPath)>(files.Length);
            foreach (string fullPath in files)
            {
                string fileName = Path.GetFileName(fullPath);
                if (fileName.StartsWith(".rumdice-", StringComparison.Ordinal))
                    continue;

                string relativePath = Path.GetRelativePath(_root, fullPath).Replace('\\', '/');
                candidates.Add((relativePath, fullPath));
            }

            candidates.Sort((a, b) => StringComparer.Ordinal.Compare(a.RelativePath, b.RelativePath));

            foreach (var (relativePath, fullPath) in candidates)
            {
                LoadIntoSnapshot(relativePath, fullPath);
            }

            _logger.Debug("DataCenter", $"本地 JSON 快照扫描完成：已加载 {_snapshots.Count} 份，异常 {_issuesByPath.Count} 份");
            return ValueTask.CompletedTask;
        }
    }

    public T? ReadFile<T>(string path) =>
        TryReadFile<T>(path, out var value) ? value : default;

    public bool TryReadFile<T>(string path, out T? value)
    {
        value = default;

        if (IsForbiddenTargetType(typeof(T)))
        {
            _logger.Warn("DataCenter", $"禁止将内部 JSON 节点类型 {typeof(T).Name} 作为读取目标：{path}");
            return false;
        }

        if (!TryNormalizeFilePath(path, out string relativePath, out _))
        {
            _logger.Warn("DataCenter", $"非法的文件路径：{path}");
            return false;
        }

        if (!_snapshots.TryGetValue(relativePath, out var entry))
        {
            if (_issuesByPath.TryGetValue(relativePath, out var issue))
            {
                _logger.Warn("DataCenter", $"文件在扫描阶段加载失败（{issue.Kind}）：{issue.RelativePath} ({issue.FullPath}) - {issue.Message}");
            }
            else
            {
                _logger.Warn("DataCenter", $"当前快照中不存在目标文件：{relativePath}");
            }
            return false;
        }

        return TryDeserialize(entry, out value);
    }

    public List<T> ReadFilesByType<T>()
    {
        var results = new List<T>();
        if (IsForbiddenTargetType(typeof(T)))
        {
            _logger.Warn("DataCenter", $"禁止将内部 JSON 节点类型 {typeof(T).Name} 作为批量读取目标");
            return results;
        }

        string? declaredType = ResolveDeclaredFileType(typeof(T));
        if (declaredType is null)
        {
            _logger.Warn("DataCenter", $"类型 {typeof(T).Name} 未声明 [DataFileType]，无法按 fileType 批量读取");
            return results;
        }

        var matched = _snapshots.Values
            .Where(e => string.Equals(e.FileType, declaredType, StringComparison.Ordinal))
            .OrderBy(e => e.RelativePath, StringComparer.Ordinal);

        foreach (var entry in matched)
        {
            if (TryDeserialize<T>(entry, out var item) && item is not null)
                results.Add(item);
        }

        return results;
    }

    public List<T> ReadFilesInDirectory<T>(string directoryPath)
    {
        var results = new List<T>();
        if (IsForbiddenTargetType(typeof(T)))
        {
            _logger.Warn("DataCenter", $"禁止将内部 JSON 节点类型 {typeof(T).Name} 作为目录读取目标");
            return results;
        }

        if (!TryNormalizeDirectoryPrefix(directoryPath, out string prefix))
        {
            _logger.Warn("DataCenter", $"非法的目录路径：{directoryPath}");
            return results;
        }

        var matched = _snapshots.Values
            .Where(e => prefix.Length == 0 || e.RelativePath.StartsWith(prefix, StringComparison.Ordinal))
            .OrderBy(e => e.RelativePath, StringComparer.Ordinal);

        foreach (var entry in matched)
        {
            if (TryDeserialize<T>(entry, out var item) && item is not null)
                results.Add(item);
        }

        return results;
    }

    public List<string> GetFilePaths(string? directoryPath = null)
    {
        if (directoryPath is null)
            return _snapshots.Keys.OrderBy(k => k, StringComparer.Ordinal).ToList();

        if (!TryNormalizeDirectoryPrefix(directoryPath, out string prefix))
        {
            _logger.Warn("DataCenter", $"非法的目录路径：{directoryPath}");
            return new List<string>();
        }

        return _snapshots.Keys
            .Where(k => prefix.Length == 0 || k.StartsWith(prefix, StringComparison.Ordinal))
            .OrderBy(k => k, StringComparer.Ordinal)
            .ToList();
    }

    public bool TryCreateFile<T>(string path, T value, out CreateFileStatus status)
    {
        string? root = _root;
        if (root is null || !TryNormalizeFilePath(path, out string relativePath, out string[] segments))
        {
            _logger.Warn("DataCenter", $"创建文件失败（路径非法或未初始化）：{path}");
            status = CreateFileStatus.InvalidPath;
            return false;
        }

        if (!TryResolvePhysicalPath(root, segments, out string fullPath))
        {
            _logger.Warn("DataCenter", $"创建文件失败（路径超出数据根目录）：{path}");
            status = CreateFileStatus.InvalidPath;
            return false;
        }

        if (value is null || IsForbiddenTargetType(typeof(T)))
        {
            _logger.Warn("DataCenter", $"创建文件失败（内容为空或禁止的目标类型）：{relativePath}");
            status = CreateFileStatus.InvalidContent;
            return false;
        }

        string? declaredFileType = ResolveDeclaredFileType(typeof(T));
        JObject document;
        byte[] utf8Bytes;
        try
        {
            var serializer = JsonSerializer.Create(SerializerSettings);
            var token = JToken.FromObject(value, serializer);
            if (token is not JObject jObj)
            {
                _logger.Warn("DataCenter", $"创建文件失败（JSON 根节点必须为对象）：{relativePath}");
                status = CreateFileStatus.InvalidContent;
                return false;
            }

            if (declaredFileType is not null)
            {
                if (!jObj.ContainsKey("fileType"))
                {
                    jObj.AddFirst(new JProperty("fileType", declaredFileType));
                }
                else if (jObj["fileType"]?.Type != JTokenType.String ||
                         !string.Equals(jObj["fileType"]!.Value<string>(), declaredFileType, StringComparison.Ordinal))
                {
                    _logger.Warn("DataCenter", $"创建文件失败（内容 fileType 与类型声明 {declaredFileType} 不一致）：{relativePath}");
                    status = CreateFileStatus.InvalidContent;
                    return false;
                }
            }
            else if (jObj.ContainsKey("fileType"))
            {
                _logger.Warn("DataCenter", $"创建文件失败（未声明 [DataFileType] 的类型不能携带 fileType 字段）：{relativePath}");
                status = CreateFileStatus.InvalidContent;
                return false;
            }

            string jsonText = jObj.ToString(Formatting.Indented);
            utf8Bytes = Utf8NoBom.GetBytes(jsonText);

            using var textReader = new StringReader(jsonText);
            using var jsonReader = new JsonTextReader(textReader) { DateParseHandling = DateParseHandling.None };
            document = JObject.Load(jsonReader, LoadSettings);
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or ArgumentException)
        {
            _logger.Error(ex, $"创建文件序列化失败：{relativePath}");
            status = CreateFileStatus.InvalidContent;
            return false;
        }

        lock (_writeLock)
        {
            if (_root is null || !string.Equals(_root, root, StringComparison.Ordinal))
            {
                _logger.Warn("DataCenter", $"创建文件失败（数据根目录已变更）：{relativePath}");
                status = CreateFileStatus.InvalidPath;
                return false;
            }

            if (_snapshots.ContainsKey(relativePath) || File.Exists(fullPath) || Directory.Exists(fullPath))
            {
                _logger.Warn("DataCenter", $"目标文件已存在，拒绝覆盖：{relativePath} ({fullPath})");
                status = CreateFileStatus.AlreadyExists;
                return false;
            }

            string? parentDir = Path.GetDirectoryName(fullPath);
            if (string.IsNullOrEmpty(parentDir))
            {
                _logger.Warn("DataCenter", $"无法解析目标父目录：{relativePath}");
                status = CreateFileStatus.InvalidPath;
                return false;
            }

            string? tempPath = null;
            try
            {
                Directory.CreateDirectory(parentDir);
                tempPath = Path.Combine(parentDir, $".rumdice-{Guid.NewGuid():N}.tmp");

                using (var fs = new FileStream(tempPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    fs.Write(utf8Bytes, 0, utf8Bytes.Length);
                    fs.Flush(flushToDisk: true);
                }

                File.Move(tempPath, fullPath, overwrite: false);
                tempPath = null;

                _issuesByPath.TryRemove(relativePath, out _);
                _snapshots[relativePath] = new SnapshotEntry(relativePath, fullPath, declaredFileType, document);
                status = CreateFileStatus.Created;
                return true;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                status = (File.Exists(fullPath) || Directory.Exists(fullPath))
                    ? CreateFileStatus.AlreadyExists
                    : CreateFileStatus.IoError;
                _logger.Error(ex, $"创建文件失败（{status}）：{relativePath} ({fullPath})");
                return false;
            }
            finally
            {
                if (tempPath is not null)
                {
                    try
                    {
                        if (File.Exists(tempPath))
                            File.Delete(tempPath);
                    }
                    catch
                    {
                        // 尽力清理临时文件，不掩盖原始写入结果。
                    }
                }
            }
        }
    }

    public List<DataFileIssue> GetFileIssues() =>
        _issuesByPath.Values
            .OrderBy(i => i.RelativePath, StringComparer.Ordinal)
            .ToList();

    private void LoadIntoSnapshot(string relativePath, string fullPath)
    {
        try
        {
            using var stream = new FileStream(fullPath, FileMode.Open, FileAccess.Read, FileShare.Read);
            using var reader = new StreamReader(stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
            using var jsonReader = new JsonTextReader(reader) { DateParseHandling = DateParseHandling.None };

            if (!jsonReader.Read())
            {
                RecordIssue(relativePath, fullPath, DataFileIssueKind.InvalidJson, "JSON 文件为空");
                return;
            }

            if (jsonReader.TokenType != JsonToken.StartObject)
            {
                RecordIssue(relativePath, fullPath, DataFileIssueKind.InvalidRootType,
                    $"JSON 根节点必须为对象，实际为 {jsonReader.TokenType}");
                return;
            }

            var jObject = JObject.Load(jsonReader, LoadSettings);

            while (jsonReader.Read())
            {
                if (jsonReader.TokenType != JsonToken.Comment)
                {
                    RecordIssue(relativePath, fullPath, DataFileIssueKind.InvalidJson,
                        $"JSON 末尾存在多余内容（{jsonReader.TokenType}，行 {jsonReader.LineNumber}，列 {jsonReader.LinePosition}）");
                    return;
                }
            }

            string? fileType = null;
            if (jObject.TryGetValue("fileType", StringComparison.Ordinal, out var ftToken))
            {
                if (ftToken.Type != JTokenType.String || string.IsNullOrWhiteSpace(ftToken.Value<string>()))
                {
                    RecordIssue(relativePath, fullPath, DataFileIssueKind.InvalidMetadata,
                        $"fileType 必须为非空字符串，实际为 {ftToken.Type}");
                    return;
                }
                fileType = ftToken.Value<string>();
            }

            _snapshots[relativePath] = new SnapshotEntry(relativePath, fullPath, fileType, jObject);
        }
        catch (JsonReaderException ex)
        {
            RecordIssue(relativePath, fullPath, DataFileIssueKind.InvalidJson,
                $"JSON 语法错误（行 {ex.LineNumber}，列 {ex.LinePosition}）：{ex.Message}");
        }
        catch (JsonException ex)
        {
            RecordIssue(relativePath, fullPath, DataFileIssueKind.InvalidJson,
                $"JSON 解析失败：{ex.Message}");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            RecordIssue(relativePath, fullPath, DataFileIssueKind.IoError,
                $"读取文件失败：{ex.Message}");
        }
    }

    private void RecordIssue(string relativePath, string fullPath, DataFileIssueKind kind, string message)
    {
        var issue = new DataFileIssue(relativePath, fullPath, kind, message);
        _issuesByPath[relativePath] = issue;
        _logger.Warn("DataCenter", $"跳过异常 JSON 文件（{kind}）：{relativePath} ({fullPath}) - {message}");
    }

    private bool TryDeserialize<T>(SnapshotEntry entry, out T? value)
    {
        value = default;

        string? expectedFileType = ResolveDeclaredFileType(typeof(T));
        if (!string.Equals(entry.FileType, expectedFileType, StringComparison.Ordinal))
        {
            _logger.Warn("DataCenter",
                $"读取文件类型不匹配（{DataFileIssueKind.TypeMismatch}）：{entry.RelativePath} 声明为 {entry.FileType ?? "<none>"}，目标类型 {typeof(T).Name} 期望 {expectedFileType ?? "<none>"}");
            return false;
        }

        try
        {
            var serializer = JsonSerializer.Create(SerializerSettings);
            var converted = entry.Document.ToObject<T>(serializer);
            if (converted is null)
            {
                _logger.Warn("DataCenter",
                    $"反序列化结果为空（{DataFileIssueKind.DeserializationFailed}）：{entry.RelativePath} -> {typeof(T).Name}");
                return false;
            }

            value = converted;
            return true;
        }
        catch (Exception ex) when (ex is JsonException or InvalidCastException or FormatException or ArgumentException)
        {
            _logger.Warn(ex,
                $"反序列化文件失败（{DataFileIssueKind.DeserializationFailed}）：{entry.RelativePath} -> {typeof(T).Name}");
            return false;
        }
    }

    private static string? ResolveDeclaredFileType(Type type) =>
        DeclaredFileTypes.GetOrAdd(type, static t =>
        {
            var attr = t.GetCustomAttribute<DataFileTypeAttribute>(inherit: false);
            return attr is null ? null : (attr.Name ?? t.Name);
        });

    private static bool IsForbiddenTargetType(Type type) =>
        typeof(JToken).IsAssignableFrom(type);

    private static bool TryNormalizeFilePath(string? rawPath, out string relativePath, out string[] segments)
    {
        relativePath = string.Empty;
        segments = Array.Empty<string>();

        if (!TrySplitRelativeSegments(rawPath, allowEmpty: false, trimTrailingSeparator: false, out segments))
            return false;

        if (!segments[^1].EndsWith(".json", StringComparison.OrdinalIgnoreCase))
            segments[^1] += ".json";

        relativePath = string.Join('/', segments);
        return true;
    }

    private static bool TryNormalizeDirectoryPrefix(string? rawPath, out string prefix)
    {
        prefix = string.Empty;
        if (!TrySplitRelativeSegments(rawPath, allowEmpty: true, trimTrailingSeparator: true, out var segments))
            return false;

        prefix = segments.Length == 0 ? string.Empty : string.Join('/', segments) + "/";
        return true;
    }

    private static bool TrySplitRelativeSegments(
        string? rawPath,
        bool allowEmpty,
        bool trimTrailingSeparator,
        out string[] segments)
    {
        segments = Array.Empty<string>();
        if (rawPath is null)
            return false;

        if (rawPath.Length == 0)
            return allowEmpty;

        if (string.IsNullOrWhiteSpace(rawPath) || rawPath.IndexOf('\0') >= 0)
            return false;

        if (rawPath.StartsWith(@"\\", StringComparison.Ordinal) ||
            rawPath.StartsWith("//", StringComparison.Ordinal) ||
            rawPath.StartsWith('/') ||
            (rawPath.Length >= 2 && rawPath[1] == ':') ||
            Path.IsPathFullyQualified(rawPath))
        {
            return false;
        }

        // 兼容旧式单前导反斜杠（如 "\Deck\AllDeck.json"）。
        string normalized = rawPath.StartsWith('\\') ? rawPath[1..] : rawPath;
        normalized = normalized.Replace('\\', '/');

        if (trimTrailingSeparator && normalized.EndsWith('/'))
            normalized = normalized[..^1];

        if (normalized.Length == 0)
            return allowEmpty;

        string[] parts = normalized.Split('/');
        foreach (string part in parts)
        {
            if (part.Length == 0 ||
                part is "." or ".." ||
                part.IndexOfAny(InvalidSegmentChars) >= 0)
            {
                return false;
            }
        }

        segments = parts;
        return true;
    }

    private static bool TryResolvePhysicalPath(string root, string[] segments, out string fullPath)
    {
        fullPath = string.Empty;
        try
        {
            string fullRoot = Path.GetFullPath(root);
            string combined = fullRoot;
            foreach (string segment in segments)
                combined = Path.Combine(combined, segment);

            string resolved = Path.GetFullPath(combined);
            string rootPrefix = fullRoot.EndsWith(Path.DirectorySeparatorChar)
                ? fullRoot
                : fullRoot + Path.DirectorySeparatorChar;

            var comparison = OperatingSystem.IsWindows()
                ? StringComparison.OrdinalIgnoreCase
                : StringComparison.Ordinal;

            if (!resolved.StartsWith(rootPrefix, comparison))
                return false;

            fullPath = resolved;
            return true;
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return false;
        }
    }
}
