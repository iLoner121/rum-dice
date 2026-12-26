using System.Globalization;
using System.Diagnostics.CodeAnalysis;
using Kook;
using Kook.WebSocket;
using RumDice.Framework;

namespace RumDice.Core {
    public sealed class KookClientConnector(RuntimeEnv env, IRumLogger logger) : IPlatformClient {
        private KookSocketClient? _client;

        public Platform Platform => Platform.Kook;
        public string ConnectionId { get; init; } = Platform.Kook.ToConnectionKey();
        public bool IsEnabled => env.Setting.ServerConfig.KOOKbot;

        public async ValueTask StartAsync(Action<Post> onReceived, CancellationToken cancellationToken = default) {
            ArgumentNullException.ThrowIfNull(onReceived);
            cancellationToken.ThrowIfCancellationRequested();
            string token = env.Setting.ServerConfig.KookToken;
            _client = new KookSocketClient(new KookSocketConfig {
                AlwaysDownloadUsers = false,
                AlwaysDownloadVoiceStates = false,
                AlwaysDownloadBoostSubscriptions = false,
                MessageCacheSize = 100,
                LogLevel = LogSeverity.Debug
            });

            _client.Log += msg => {
                if (msg.Message is { } message)
                    logger.Info(msg.Source, string.IsNullOrEmpty(token)
                        ? message : message.Replace(token, "[REDACTED]", StringComparison.Ordinal));
                return Task.CompletedTask;
            };

            _client.MessageReceived += (message, author, channel) => {
                ReceiveMessage(message, author, channel, _client.CurrentUser?.Id, ConnectionId, logger, onReceived);
                return Task.CompletedTask;
            };
            _client.DirectMessageReceived += (message, author, channel) => {
                ReceiveMessage(message, author, channel, _client.CurrentUser?.Id, ConnectionId, logger, onReceived);
                return Task.CompletedTask;
            };

            _client.JoinedGuild += guild => {
                _client.StopAsync();
                _client.StartAsync();
                return Task.CompletedTask;
            };

            await _client.LoginAsync(TokenType.Bot, token);
            await _client.StartAsync();
        }

        internal static void ReceiveMessage(IMessage? message, IUser? author, IMessageChannel? channel,
            ulong? selfId, string connectionId, IRumLogger logger, Action<Post> onReceived) {
            if (TryConvert(message, author, channel, selfId, connectionId, logger, out var post))
                onReceived(post);
        }

        internal static bool TryConvert(IMessage? message, IUser? author, IMessageChannel? channel,
            ulong? selfId, string connectionId, IRumLogger logger,
            [NotNullWhen(true)] out Message? post) {
            post = null;
            try {
                var isBot = author?.IsBot;
                if (isBot == true)
                    return false;
                if (author is null || isBot is not false || author.Id == 0 || selfId is null or 0 ||
                    message is null || message.Id == Guid.Empty)
                    throw new ArgumentException("缺少有效的机器人、作者或消息标识");

                var connection = new Connection(connectionId, Platform.Kook, selfId.Value.ToString(CultureInfo.InvariantCulture));
                var nickname = (author as IGuildUser)?.Nickname;
                var name = string.IsNullOrWhiteSpace(nickname) ? author.Username : nickname;
                var sender = new Sender(author.Id.ToString(CultureInfo.InvariantCulture), name);
                ScopeChain chain;
                string endpoint;
                string address;
                switch (channel) {
                    case IGuildChannel guild when guild.Id != 0 && guild.GuildId != 0:
                        address = guild.Id.ToString(CultureInfo.InvariantCulture);
                        endpoint = "channel";
                        var current = new Scope(ScopeType.Channel, address);
                        var root = new Scope(ScopeType.Guild, guild.GuildId.ToString(CultureInfo.InvariantCulture));
                        if (guild is INestedChannel { CategoryId: ulong category } && category != 0) {
                            var parent = new Scope(ScopeType.Category, category.ToString(CultureInfo.InvariantCulture));
                            chain = ScopeChain.Create(current, parent, root);
                        } else {
                            chain = ScopeChain.Create(current, root);
                        }
                        break;

                    case IDMChannel dm when dm.ChatCode != Guid.Empty:
                        chain = ScopeChain.Single(new Scope(ScopeType.Direct, sender.Id));
                        endpoint = "dm-chat";
                        address = dm.ChatCode.ToString("D");
                        break;

                    default:
                        throw new ArgumentException("无效的频道或私信会话", nameof(channel));
                }

                var raw = message is SocketMessage socket ? socket.RawContent : message.Content;
                post = new Message(connection, message.Timestamp, message.Id.ToString("D"), sender, chain,
                    message.CleanContent ?? string.Empty, endpoint, address) {
                    RawText = raw ?? string.Empty,
                    ReplyTo = (message as IUserMessage)?.Quote?.QuotedMessageId is Guid quoted && quoted != Guid.Empty
                        ? new MessageReference(quoted.ToString("D")) : null
                };
                return true;
            } catch (Exception ex) {
                logger.Warn(ex, "KOOK 消息转换失败");
                return false;
            }
        }

        internal static Quote? BuildQuote(Reply reply) {
            if (reply.ReplyToId is not { } replyToId)
                return null;
            if (replyToId.Length != 36 || !Guid.TryParseExact(replyToId, "D", out var id) || id == Guid.Empty)
                throw new ArgumentException("无效的 KOOK 引用消息标识", nameof(reply));
            return new Quote(id);
        }

        private static bool TryParseAddress(string address, out ulong id) =>
            ulong.TryParse(address, NumberStyles.None, CultureInfo.InvariantCulture, out id) &&
            id.ToString(CultureInfo.InvariantCulture) == address;

        public async ValueTask SendAsync(Reply reply, CancellationToken cancellationToken = default) {
            cancellationToken.ThrowIfCancellationRequested();
            var client = _client ?? throw new InvalidOperationException("KOOK 客户端尚未启动");
            ArgumentNullException.ThrowIfNull(reply.Text);
            string text = $"`{reply.Text}`";
            var quote = BuildQuote(reply);
            var target = reply.Target;
            if (target?.Platform != Platform.Kook)
                throw new ArgumentException("需要 KOOK 发送目标", nameof(reply));

            switch (target.EndpointType) {
                case "channel" when TryParseAddress(target.Address, out var channelId) && channelId != 0:
                    if (client.GetChannel(channelId) is SocketTextChannel channel)
                        await channel.SendTextAsync(text, quote: quote);
                    break;
                case "dm-chat" when target.Address.Length == 36 &&
                    Guid.TryParseExact(target.Address, "D", out var chatCode) && chatCode != Guid.Empty:
                    if (client.GetDMChannel(chatCode) is { } dm)
                        await dm.SendTextAsync(text, quote: quote);
                    break;
                case "user" when TryParseAddress(target.Address, out var userId) && userId != 0:
                    if (client.GetUser(userId) is { } user)
                        await user.SendTextAsync(text, quote: quote);
                    break;
                default:
                    throw new ArgumentException("无效的 KOOK 发送目标", nameof(reply));
            }
        }
    }
}
