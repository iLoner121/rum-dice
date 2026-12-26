namespace RumDice.Framework;

public class ServerConfig {
    public bool QQbot { get; set; }
    public bool KOOKbot { get; set; }
    public string QQAppId { get; set; } = "";
    public string QQAppSecretEnv { get; set; } = "RUMDICE_QQ_APP_SECRET";
    public string KookTokenEnv { get; set; } = "";
    // 仅用于迁移旧实例，禁止和 KookTokenEnv 同时配置。
    public string KookToken { get; set; } = "";
}
