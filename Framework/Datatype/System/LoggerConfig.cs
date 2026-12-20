namespace RumDice.Framework;

public class LoggerConfig {
    /// <summary>
    /// 最低处理等级（低于此等级的log将不会被显示和处理）
    /// </summary>
    public LogLevel Level { get; set; } = LogLevel.Debug;
    /// <summary>
    /// 最低写入等级（低于此等级的log将不会被写入本地的log文件内；此等级不得低于Level）
    /// </summary>
    public LogLevel OutputLevel { get; set; } = LogLevel.Information;
    /// <summary>
    /// 是否在控制台显示log细节（设为false则只有一行输出，内容仅包括一条文字描述）
    /// </summary>
    public bool ShowDetail { get; set; } = false;
    /// <summary>
    /// 是否在本地记录log细节（设为false则只有一行输出，内容仅包括一条文字描述）（debug和info永久只能写入简单记录）
    /// </summary>
    public bool OutputDetail { get; set; } = true;
}
