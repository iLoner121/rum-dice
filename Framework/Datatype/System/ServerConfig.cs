namespace RumDice.Framework;

public class ServerConfig {
    /// <summary>
    /// 是否启动qq机器人
    /// </summary>
    public bool QQbot { get; set; } = true;
    /// <summary>
    /// 是否启动KOOK机器人
    /// </summary>
    public bool KOOKbot { get; set; } = true;
    /// <summary>
    /// gocqhttp监听地址
    /// </summary>
    public string Location { get; set; } = "127.0.0.1";
    /// <summary>
    /// gocqhttp监听接口
    /// </summary>
    public ushort Port { get; set; } = 8080;
    /// <summary>
    /// kook机器人token
    /// </summary>
    public string KookToken { get; set; } = "";
}
