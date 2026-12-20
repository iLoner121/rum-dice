namespace RumDice.Framework;

public enum Platform {
    None = 0,
    QQ = 1,
    Kook = 2
}

internal static class PlatformExtensions {
    internal static string ToConnectionKey(this Platform platform) => platform switch {
        Platform.QQ => "qq",
        Platform.Kook => "kook",
        _ => string.Empty
    };
}
