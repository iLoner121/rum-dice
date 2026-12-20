namespace RumDice.Framework;

/// <summary>
/// 系统文档的位置
/// </summary>
public class FileConfig {
    /// <summary>
    /// 储存器根目录（相对于实例目录的纯 '/' 相对路径）
    /// </summary>
    public string RepositoryRoot { get; set; } = "File";  // 数据根目录
    /// <summary>
    /// 系统回复词表格
    /// </summary>
    public string ReturnWordTable { get; set; } = "System/Text/ReturnWordTable.json";
    public string ReturnWordBackup { get; set; } = "System/Text/ReturnWordBackup.json";
    public string DefaultRes { get; set; } = "System/Text/DefaultRes.json";
}
