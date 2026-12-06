namespace RumDice.Framework;

/// <summary>
/// 单个异常文件的可定位诊断记录。
/// </summary>
public sealed record DataFileIssue(
    string RelativePath,
    string FullPath,
    DataFileIssueKind Kind,
    string Message);
