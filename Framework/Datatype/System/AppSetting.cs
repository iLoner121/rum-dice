namespace RumDice.Framework;

public class AppSetting {
    public ServerConfig ServerConfig { get; set; } = new();
    public UserConfig UserConfig { get; set; } = new();
    public LoggerConfig LoggerConfig { get; set; } = new();
    public FileConfig FileConfig { get; set; } = new();
}
