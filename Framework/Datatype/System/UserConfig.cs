namespace RumDice.Framework;

public class UserConfig {
    /// <summary>
    /// 是否接收信息
    /// </summary>
    public bool IsListen { get; set; } = true;
    /// <summary>
    /// 是否使用插件
    /// </summary>
    public bool IsUsingPlugin { get; set; } = true;
    /// <summary>
    /// 是否被锁定（能否添加好友）
    /// </summary>
    public bool IsLocked { get; set; } = true;
    /// <summary>
    /// 发送信息的最大时间间隔
    /// </summary>
    public int MaxDuration { get; set; } = 400;
    /// <summary>
    /// 发送信息的最小时间间隔
    /// </summary>
    public int MinDuration { get; set; } = 200;
    /// <summary>
    /// 接收队列的检查器唤醒时间间隔
    /// </summary>
    public int RecvWakeDuration { get; set; } = 1000;
    /// <summary>
    /// 发信队列的检查器唤醒时间间隔
    /// </summary>
    public int SendWakeDuration { get; set; } = 1000;
    /// <summary>
    /// 同时处理的上报数量上限，同一会话串行执行
    /// </summary>
    public int MaxThreadCount { get; set; } = 16;
}
