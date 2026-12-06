namespace RumDice.Framework;

/// <summary>
/// 本地 JSON 文件扫描或读取过程中可定位的问题类别。
/// </summary>
public enum DataFileIssueKind {
    IoError,
    InvalidJson,
    InvalidRootType,
    InvalidMetadata,
    TypeMismatch,
    DeserializationFailed,
    InvalidTargetType
}
