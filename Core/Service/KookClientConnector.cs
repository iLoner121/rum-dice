using System.Globalization;
using System.Threading.Channels;
using System.Diagnostics.CodeAnalysis;
using Kook;
using Kook.WebSocket;
using RumDice.Framework;

namespace RumDice.Core {
    internal sealed class KookClientConnector(RuntimeEnv env, IRumLogger logger) : PlatformSession(env, logger, ClassifyError) {
        private KookSocketClient? _client;
        private readonly Channel<(SocketMessage Message, IUser Author)> _missingChat =
            Channel.CreateBounded<(SocketMessage, IUser)>(256);
        private Task? _lookup;
        internal KookSocketConfig Config { get; init; } = new() {
            DefaultRetryMode = RetryMode.AlwaysFail,
            AlwaysDownloadUsers = false,
            AlwaysDownloadVoiceStates = false,
            AlwaysDownloadBoostSubscriptions = false,
            MessageCacheSize = 100
        };
        public override Platform Platform => Platform.Kook;
        public override bool IsEnabled => Settings.KOOKbot;

        internal static (bool Fatal, string Description) ClassifyError(Exception? error) {
            var cause = error?.GetBaseException();
            bool fatal = cause is Kook.Net.HttpException {
                HttpCode: System.Net.HttpStatusCode.Unauthorized or System.Net.HttpStatusCode.Forbidden
            } or Kook.Net.HttpException {
                KookCode: KookErrorCode.InvalidAuthenticationToken or KookErrorCode.TokenVerificationFailed or KookErrorCode.TokenExpired
            } || error?.Message is "Processing SelfUser failed" or "Processing Guilds failed";
            return (fatal, cause switch {
                Kook.Net.WebSocketClosedException socket => $"KOOK WebSocket {socket.CloseCode}",
                Kook.Net.RateLimitedException => "KOOK 请求触发限流",
                Kook.Net.HttpException http => $"HTTP {(int)http.HttpCode} KOOK {http.KookCode}",
                _ => DescribeCommon(cause)
            });
        }

        internal static SendResult ClassifyHttpSendException(Kook.Net.HttpException http, bool dispatched) {
            string summary = $"HTTP {(int)http.HttpCode} KOOK {http.KookCode}";
            if (http.HttpCode == System.Net.HttpStatusCode.TooManyRequests ||
                http.KookCode == KookErrorCode.RequestFriendTooFast || (int?)http.KookCode == 429)
                return SendResult.RateLimited(summary);
            if ((int)http.HttpCode >= 500)
                return dispatched ? SendResult.Unknown($"{summary}，结果未知") : SendResult.TransientFailure(summary);
            if ((int)http.HttpCode is >= 400 and < 500 ||
                (http.KookCode is { } code && code != KookErrorCode.Success))
                return SendResult.Rejected(summary);
            return dispatched ? SendResult.Unknown($"{summary}，结果未知") : SendResult.TransientFailure(summary);
        }

        protected override SendResult ClassifySendException(Exception error, bool dispatched) {
            var cause = error.GetBaseException();
            return cause switch {
                Kook.Net.RateLimitedException => SendResult.RateLimited("KOOK 请求触发限流"),
                Kook.Net.WebSocketClosedException socket => dispatched
                    ? SendResult.Unknown($"KOOK WebSocket {socket.CloseCode}，结果未知")
                    : SendResult.Disconnected($"KOOK WebSocket {socket.CloseCode}"),
                Kook.WebSocket.GatewayReconnectException => dispatched
                    ? SendResult.Unknown("KOOK 连接重连中，结果未知")
                    : SendResult.Disconnected("KOOK 连接重连中"),
                Kook.Net.HttpException http => ClassifyHttpSendException(http, dispatched),
                _ => ClassifyCommonSendException(cause, dispatched)
            };
        }

        protected override async Task ConnectAsync(CancellationToken cancellationToken) {
            var token = Settings.KookTokenEnv.Length == 0 ? Settings.KookToken
                : Environment.GetEnvironmentVariable(Settings.KookTokenEnv);
            if (string.IsNullOrWhiteSpace(token) || Placeholders.Contains(token.Trim())) {
                Fail(Settings.KookTokenEnv.Length == 0
                    ? "ServerConfig.KookToken 缺少有效凭据" : "ServerConfig.KookTokenEnv 缺少有效凭据");
                return;
            }
            if (Settings.KookTokenEnv.Length == 0)
                Logger.Warn(ConnectionId, "请将旧 KookToken 迁移到 KookTokenEnv");
            var client = _client = new KookSocketClient(Config);
            client.Ready += () => Online(client.CurrentUser?.Id, true);
            client.Connected += () => Online(client.CurrentUser?.Id, false);
            client.Disconnected += Disconnected;
            client.Log += log => {
                if (!Shutdown.IsCancellationRequested && log.Exception is { } error)
                    Logger.Warn(ConnectionId, $"SDK {ClassifyError(error).Description}");
                return Task.CompletedTask;
            };
            client.MessageReceived += (message, author, channel) => ReceiveAsync(message, author, channel);
            client.DirectMessageReceived += (message, author, channel) => ReceiveAsync(message, author, channel);
            await client.LoginAsync(TokenType.Bot, token).WaitAsync(TimeSpan.FromSeconds(20), cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            _lookup = ResolveChatsAsync();
            await client.StartAsync();
        }

        private Task ReceiveAsync(SocketMessage message, IUser author, IMessageChannel channel) {
            if (message.Type is not (MessageType.Text or MessageType.KMarkdown) || author.IsSystemUser ||
                author.Id == _client?.CurrentUser?.Id || message.MentionedEveryone || message.MentionedHere)
                return Task.CompletedTask;
            if (channel is IDMChannel dm && (dm.ChatCode == Guid.Empty || dm.Recipient.Id != author.Id)) {
                if (author.IsBot == false && !_missingChat.Writer.TryWrite((message, author)))
                    Logger.Warn(ConnectionId, "私信会话查询队列已满");
            } else {
                Accept(message, author, channel);
            }
            return Task.CompletedTask;
        }

        // 补查不能阻塞 SDK 心跳。缺少会话码时不能将作者 ID 当成 ChatCode。
        private async Task ResolveChatsAsync() {
            try {
                await foreach (var (message, author) in _missingChat.Reader.ReadAllAsync(Shutdown)) {
                    try {
                        var dm = await ExecuteRestAsync(opts => author.CreateDMChannelAsync(opts), 10000, Shutdown)
                            .WaitAsync(TimeSpan.FromSeconds(10), Shutdown);
                        if (dm.Recipient.Id != author.Id || dm.ChatCode == Guid.Empty)
                            throw new InvalidDataException();
                        Accept(message, author, dm);
                    } catch (Exception ex) when (!Shutdown.IsCancellationRequested) {
                        var description = ex is SendRateLimitedException throttled ? throttled.Message : ClassifyError(ex).Description;
                        Logger.Warn(ConnectionId, $"私信会话解析失败 {description}");
                    }
                }
            } catch (OperationCanceledException) when (Shutdown.IsCancellationRequested) { }
        }

        private void Accept(SocketMessage message, IUser author, IMessageChannel channel) {
            if (!TryConvert(message, author, channel, _client?.CurrentUser?.Id, ConnectionId, Logger, out var post)) return;
            Publish(post, TimeSpan.FromMinutes(10));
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
                    SenderDirectTarget = channel is IGuildChannel ? new Target(connection.Platform, connection.Id, "user", sender.Id) : null,
                    ReplyTo = (message as IUserMessage)?.Quote?.QuotedMessageId is Guid quoted && quoted != Guid.Empty
                        ? new Framework.MessageReference(quoted.ToString("D")) : null
                };
                return true;
            } catch (Exception ex) {
                logger.Warn("KOOK", $"KOOK 消息转换失败 {ClassifyError(ex).Description}");
                return false;
            }
        }

        internal static Kook.MessageReference? BuildQuote(Reply reply) {
            if (reply.QuoteId is not { } quoteId)
                return null;
            if (quoteId.Length != 36 || !Guid.TryParseExact(quoteId, "D", out var id) || id == Guid.Empty)
                throw new SendRejectedException("无效的 KOOK 引用消息标识");
            return new Kook.MessageReference(id);
        }

        private static bool TryParseAddress(string address, out ulong id) =>
            ulong.TryParse(address, NumberStyles.None, CultureInfo.InvariantCulture, out id) && id != 0 &&
            id.ToString(CultureInfo.InvariantCulture) == address;

        private static bool IsKookSdkType(Type type) =>
            type.Namespace is "Kook" || type.Namespace?.StartsWith("Kook.", StringComparison.Ordinal) == true;

        private static async Task<T> ExecuteRestAsync<T>(Func<RequestOptions, Task<T>> action, int timeoutMs, CancellationToken token) {
            using var requestCts = CancellationTokenSource.CreateLinkedTokenSource(token);
            bool rateLimited = false;
            TimeSpan? retryAfter = null;
            var options = new RequestOptions {
                CancellationToken = requestCts.Token,
                Timeout = timeoutMs,
                RetryMode = RetryMode.AlwaysFail,
                RatelimitCallback = info => {
                    Volatile.Write(ref rateLimited, true);
                    if (info.ResetAfter is { } wait && wait > TimeSpan.Zero)
                        retryAfter = wait;
                    requestCts.Cancel();
                    return Task.CompletedTask;
                }
            };
            try {
                return await action(options);
            } catch (Kook.Net.RateLimitedException) {
                throw new SendRateLimitedException("KOOK 请求触发限流", retryAfter);
            } catch (Exception ex) when (ex is TimeoutException or OperationCanceledException &&
                                         !token.IsCancellationRequested && Volatile.Read(ref rateLimited)) {
                throw new SendRateLimitedException("KOOK 请求触发限流", retryAfter);
            }
        }

        protected override async Task<SendResult> SendCoreAsync(Reply reply, string account, Action markDispatching, CancellationToken token) {
            if (reply.HasFeature(IsKookSdkType))
                return SendResult.Rejected("KOOK 卡片及 SDK 扩展载荷未开放");
            var quote = BuildQuote(reply);
            if (_client is not { } client)
                return SendResult.Disconnected("平台未就绪");
            int timeoutMs = RequestTimeoutMs;
            var target = reply.Target!;
            IMessageChannel? channel;
            switch (target.EndpointType) {
                case "channel" when TryParseAddress(target.Address, out var id):
                    var cached = client.GetChannel(id);
                    if (cached is ITextChannel cachedText) {
                        channel = cachedText;
                    } else if (cached is not null) {
                        return SendResult.Rejected("KOOK 目标不是文字频道");
                    } else {
                        var fetched = await ExecuteRestAsync(opts => client.Rest.GetChannelAsync(id, opts), timeoutMs, token);
                        if (fetched is null)
                            return SendResult.Rejected("KOOK 会话不存在或无访问权限");
                        if (fetched is not ITextChannel fetchedText)
                            return SendResult.Rejected("KOOK 目标不是文字频道");
                        channel = fetchedText;
                    }
                    break;
                case "dm-chat" when Guid.TryParseExact(target.Address, "D", out var code) && code != Guid.Empty:
                    channel = client.GetDMChannel(code) as IDMChannel
                        ?? await ExecuteRestAsync(opts => client.Rest.GetDMChannelAsync(code, opts), timeoutMs, token);
                    break;
                case "user" when TryParseAddress(target.Address, out var userId):
                    channel = await ResolveUserAsync(client, userId, timeoutMs, token);
                    break;
                default:
                    return SendResult.Rejected("无效的 KOOK 发送目标");
            }
            if (channel == null)
                return SendResult.Rejected("KOOK 会话不存在或无访问权限");
            if (target.EndpointType == "user" && (channel is not IDMChannel direct ||
                direct.ChatCode == Guid.Empty ||
                direct.Recipient?.Id.ToString(CultureInfo.InvariantCulture) != target.Address))
                return SendResult.Rejected("KOOK 私信收件人不匹配");
            if (channel is IDMChannel dm && target.EndpointType == "dm-chat" &&
                (!dm.ChatCode.ToString("D").Equals(target.Address, StringComparison.OrdinalIgnoreCase) ||
                 (reply.Link is { } origin && dm.Recipient?.Id.ToString(CultureInfo.InvariantCulture) != origin.SenderId)))
                return SendResult.Rejected("KOOK 会话不匹配");

            markDispatching();
            var sent = await ExecuteRestAsync(
                opts => channel.SendTextAsync(Escape(reply.Text!), quote: quote, options: opts), timeoutMs, token);
            return sent.Id == Guid.Empty
                ? SendResult.Unknown("KOOK 未返回消息 ID")
                : SendResult.Sent(sent.Id.ToString("D"));
        }

        private static async Task<IDMChannel?> ResolveUserAsync(KookSocketClient client, ulong id, int timeoutMs, CancellationToken token) {
            var user = client.GetUser(id) as IUser
                ?? await ExecuteRestAsync(opts => client.Rest.GetUserAsync(id, opts), timeoutMs, token);
            return user == null ? null : await ExecuteRestAsync(opts => user.CreateDMChannelAsync(opts), timeoutMs, token);
        }

        internal static string Escape(string text) =>
            System.Text.RegularExpressions.Regex.Replace(text, @"[\\`*~\[\]()_>|]", @"\$0");

        protected override async Task CloseAsync() {
            if (_client is not { } client) return;
            try {
                _missingChat.Writer.TryComplete();
                if (_lookup != null) await _lookup;
                await client.StopAsync();
                await client.LogoutAsync();
            } finally {
                client.Dispose();
            }
        }
    }
}
