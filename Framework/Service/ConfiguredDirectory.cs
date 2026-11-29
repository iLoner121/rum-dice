namespace RumDice.Framework;

internal static class ConfiguredDirectory
{
    public static string Resolve(string root, string value)
    {
        if (Path.IsPathFullyQualified(value))
            return Path.GetFullPath(value);
        if (value.StartsWith(@"\\") || value.StartsWith("//") ||
            (value.Length >= 2 && value[1] == ':'))
            throw new ArgumentException("Use a fully qualified path supported by the current operating system.");

        // A single leading backslash marks an old path relative to the instance.
        var relativePath = value.TrimStart('\\', '/').Replace('\\', Path.DirectorySeparatorChar);
        return Path.GetFullPath(Path.Combine(root, relativePath));
    }
}
