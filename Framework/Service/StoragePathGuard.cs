using System.Text;

namespace RumDice.Framework;

internal static class StoragePathGuard
{
    private const int MaxLogInputLength = 256;

    private static readonly char[] OsInvalidFileNameChars = Path.GetInvalidFileNameChars();

    private static readonly HashSet<string> ReservedDeviceNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "CON", "PRN", "AUX", "NUL",
        "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
        "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9"
    };

    public static bool TryNormalizeRelativeDirectory(
        string? raw,
        bool allowEmpty,
        bool allowTrailingSlash,
        out string[] segments,
        out string normalized)
    {
        segments = Array.Empty<string>();
        normalized = string.Empty;

        if (raw is null)
            return false;

        if (raw.Length == 0)
            return allowEmpty;

        if (string.IsNullOrWhiteSpace(raw))
            return false;

        foreach (char c in raw)
        {
            if (IsControlChar(c) || c == '\\' || c == ':')
                return false;
        }

        if (raw.StartsWith('/') || Path.IsPathFullyQualified(raw) || Path.IsPathRooted(raw))
            return false;

        string candidate = raw;
        if (candidate.EndsWith('/'))
        {
            if (!allowTrailingSlash)
                return false;

            candidate = candidate[..^1];
            if (candidate.Length == 0 || candidate.EndsWith('/'))
                return false;
        }

        string[] parts = candidate.Split('/');
        foreach (string part in parts)
        {
            if (!IsValidSegment(part))
                return false;
        }

        segments = parts;
        normalized = string.Join('/', parts);
        return true;
    }

    public static bool TryNormalizeRelativeFilePath(
        string? raw,
        out string[] segments,
        out string relativePath)
    {
        segments = Array.Empty<string>();
        relativePath = string.Empty;

        if (!TryNormalizeRelativeDirectory(raw, allowEmpty: false, allowTrailingSlash: false, out segments, out _))
            return false;

        if (!segments[^1].EndsWith(".json", StringComparison.OrdinalIgnoreCase))
        {
            string withExtension = segments[^1] + ".json";
            if (!IsValidSegment(withExtension))
            {
                segments = Array.Empty<string>();
                return false;
            }
            segments[^1] = withExtension;
        }

        relativePath = string.Join('/', segments);
        return true;
    }

    public static bool IsValidSegment(string? segment)
    {
        if (string.IsNullOrEmpty(segment))
            return false;

        if (segment is "." or "..")
            return false;

        if (segment[^1] is ' ' or '.')
            return false;

        foreach (char c in segment)
        {
            if (IsControlChar(c) ||
                c is '<' or '>' or ':' or '"' or '/' or '\\' or '|' or '?' or '*')
            {
                return false;
            }
        }

        if (segment.IndexOfAny(OsInvalidFileNameChars) >= 0)
            return false;

        int dotIndex = segment.IndexOf('.');
        string baseName = dotIndex >= 0 ? segment[..dotIndex] : segment;
        if (ReservedDeviceNames.Contains(baseName))
            return false;

        return true;
    }

    public static bool IsReparsePointOrSymlink(string path)
    {
        try
        {
            var fileInfo = new FileInfo(path);
            if (fileInfo.LinkTarget is not null)
                return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException)
        {
            return true;
        }

        try
        {
            if (File.Exists(path) || Directory.Exists(path))
            {
                var attributes = File.GetAttributes(path);
                if ((attributes & FileAttributes.ReparsePoint) != 0)
                    return true;
            }
        }
        catch (FileNotFoundException)
        {
            return false;
        }
        catch (DirectoryNotFoundException)
        {
            return false;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException)
        {
            return true;
        }

        return false;
    }

    public static bool TryResolveContainedPath(
        string baseDirectory,
        string[] segments,
        bool checkFinalSegmentSymlink,
        out string fullPath)
    {
        fullPath = string.Empty;
        if (string.IsNullOrWhiteSpace(baseDirectory) || segments.Length == 0)
            return false;

        try
        {
            string fullBase = Path.GetFullPath(baseDirectory);
            string basePrefix = fullBase.EndsWith(Path.DirectorySeparatorChar)
                ? fullBase
                : fullBase + Path.DirectorySeparatorChar;

            var comparison = OperatingSystem.IsWindows()
                ? StringComparison.OrdinalIgnoreCase
                : StringComparison.Ordinal;

            string current = fullBase;
            bool stillExistingOnDisk = Directory.Exists(fullBase);

            for (int i = 0; i < segments.Length; i++)
            {
                string segment = segments[i];
                if (!IsValidSegment(segment))
                    return false;

                current = Path.Combine(current, segment);
                string resolvedStep = Path.GetFullPath(current);
                if (!resolvedStep.StartsWith(basePrefix, comparison))
                    return false;

                if (stillExistingOnDisk)
                {
                    bool isFinal = i == segments.Length - 1;
                    if (!isFinal || checkFinalSegmentSymlink)
                    {
                        if (IsReparsePointOrSymlink(resolvedStep))
                            return false;
                    }

                    if (!isFinal && !Directory.Exists(resolvedStep))
                        stillExistingOnDisk = false;
                }
            }

            string finalResolved = Path.GetFullPath(current);
            if (!finalResolved.StartsWith(basePrefix, comparison))
                return false;

            fullPath = finalResolved;
            return true;
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return false;
        }
    }

    public static string SanitizeForLog(string? raw)
    {
        if (raw is null)
            return "<null>";

        var sb = new StringBuilder(Math.Min(raw.Length, MaxLogInputLength));
        int written = 0;
        bool truncated = false;

        foreach (char c in raw)
        {
            if (written >= MaxLogInputLength)
            {
                truncated = true;
                break;
            }

            switch (c)
            {
                case '\r':
                    sb.Append("\\r");
                    break;
                case '\n':
                    sb.Append("\\n");
                    break;
                case '\t':
                    sb.Append("\\t");
                    break;
                default:
                    if (IsControlChar(c))
                        sb.Append($"\\u{(int)c:X4}");
                    else
                        sb.Append(c);
                    break;
            }

            written++;
        }

        if (truncated)
            sb.Append("...(truncated)");

        return sb.ToString();
    }

    private static bool IsControlChar(char c) => c <= 0x1F || c == 0x7F;
}
