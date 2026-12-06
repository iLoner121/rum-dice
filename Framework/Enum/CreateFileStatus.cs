namespace RumDice.Framework;

/// <summary>
/// 显式创建新 JSON 文件的执行状态。
/// </summary>
public enum CreateFileStatus {
    /// <summary>
    /// 已原子落盘并加入当前内存快照。
    /// </summary>
    Created,

    /// <summary>
    /// 目标路径已存在（内存快照、磁盘文件或目录冲突），已保留原件与原快照。
    /// </summary>
    AlreadyExists,

    /// <summary>
    /// 仓库未初始化或路径格式非法。
    /// </summary>
    InvalidPath,

    /// <summary>
    /// 待写入内容为空、非 JSON 对象、禁止的节点类型或序列化失败。
    /// </summary>
    InvalidContent,

    /// <summary>
    /// 目录或磁盘写入与发布过程中发生 I/O 或权限错误。
    /// </summary>
    IoError
}
