using System.Globalization;
using System.Runtime.CompilerServices;
using QQBot.WebSocket;
using RumDice.Framework;

namespace RumDice.Core;

internal sealed class QQClientConnector(RuntimeEnv env, IRumLogger logger) : PlatformSession(env, logger, ClassifyError) {
    private QQBotSocketClient? _client;
    private readonly ConditionalWeakTable<ReplyLink, PassiveReply> _sources = new();
    internal QQBotSocketConfig Config { get; init; } = new();
    public override Platform Platform => Platform.QQ;
    public override bool IsEnabled => Settings.QQbot;

    internal static (bool Fatal, string Description) ClassifyError(Exception? error) {
        var cause = error?.GetBaseException();
        bool fatal = cause is QQBot.Net.WebSocketClosedException { CloseCode: 4006 or 4014 } or
            QQBot.Net.HttpException {
                HttpCode: System.Net.HttpStatusCode.Unauthorized or System.Net.HttpStatusCode.Forbidden
            } || error?.Message is "Processing SelfUser failed" or "Processing Guilds failed";
        return (fatal, cause switch {
            QQBot.Net.WebSocketClosedException socket => $"QQ WebSocket {socket.CloseCode}",
            QQBot.Net.HttpException http => $"HTTP {(int)http.HttpCode} QQ {http.ErrorCode} {http.QQBotCode}",
            _ => DescribeCommon(cause)
        });
    }

    protected override async Task ConnectAsync(CancellationToken token) {
        var secret = Environment.GetEnvironmentVariable(Settings.QQAppSecretEnv);
        if (string.IsNullOrWhiteSpace(secret) || Placeholders.Contains(secret.Trim())) {
            Fail("ServerConfig.QQAppSecretEnv 缺少有效凭据");
            return;
        }
        Config.GatewayIntents = QQBot.GatewayIntents.GroupAndC2CEvent;
        Config.MessageSequenceGenerationParameters = QQBot.MessageSequenceGenerationParameters.AutoIncrement;
        Config.DefaultRetryMode = QQBot.RetryMode.AlwaysFail;
        var client = _client = new QQBotSocketClient(Config);
        client.Ready += () => Online(client.CurrentUser?.Id, true);
        client.Connected += () => Online(client.CurrentUser?.Id, false);
        client.Disconnected += Disconnected;
        client.Log += log => {
            if (!Shutdown.IsCancellationRequested && log.Exception is { } error)
                Logger.Warn(ConnectionId, $"SDK {ClassifyError(error).Description}");
            return Task.CompletedTask;
        };
        client.MessageReceived += ReceiveAsync;
        await client.LoginAsync(int.Parse(Settings.QQAppId, CultureInfo.InvariantCulture), QQBot.TokenType.AppSecret, secret)
            .WaitAsync(TimeSpan.FromSeconds(20), token);
        token.ThrowIfCancellationRequested();
        await client.StartAsync();
    }

    private Task ReceiveAsync(SocketUserMessage source) {
        // SDK 的群回调不区分全量和 @，部署时需选用仅 @ 模式。
        if (source.Source != QQBot.MessageSource.User || string.IsNullOrWhiteSpace(source.Content) ||
            source.Attachments.Count != 0 || source.Embeds.Count != 0 ||
            _client?.CurrentUser is not { } self || source.Channel is not (SocketGroupChannel or SocketUserChannel))
            return Task.CompletedTask;
        var group = source.Channel is SocketGroupChannel;
        var address = source.Channel.Id;
        var message = new Message(new Connection(ConnectionId, Platform, self.Id.ToString(CultureInfo.InvariantCulture)),
            source.Timestamp, source.Id, new Sender(source.Author.Id, null),
            ScopeChain.Single(new Scope(group ? ScopeType.Group : ScopeType.Direct, address)),
            source.Content, group ? "group" : "private", address);
        // 只有管线中仍存活的消息及其回复才能持有来源，重复投递不延长寿命。
        _sources.Add(message.Link, new PassiveReply(source, group ? 5 : 4));
        Publish(message, TimeSpan.FromHours(1), source.ReplyReference?.MessageId);
        return Task.CompletedTask;
    }

    protected override async Task SendCoreAsync(Reply reply, string account, CancellationToken token) {
        if (reply.Link is not { } origin || reply.Target != origin.Target ||
            origin.AccountId != account || !_sources.TryGetValue(origin, out var passive))
            throw new SendRejectedException("QQ 需要同会话的原始消息");
        if (reply.Text!.Contains("<@", StringComparison.Ordinal) || reply.Text.Contains("<qqbot-", StringComparison.OrdinalIgnoreCase))
            throw new SendRejectedException("QQ 文本含控制标记");
        await passive.SendAsync(reply, token);
    }

    private sealed class PassiveReply(SocketUserMessage source, int remaining) {
        private readonly SemaphoreSlim _gate = new(1, 1);

        internal async Task SendAsync(Reply reply, CancellationToken token) {
            if (reply.QuoteId != null && (reply.QuoteId != source.Id || source.ReplyReference == null))
                throw new SendRejectedException("QQ 无法引用指定消息");
            await _gate.WaitAsync(token);
            try {
                if (source.Timestamp <= DateTimeOffset.UtcNow.AddHours(-1) || remaining <= 0)
                    throw new SendRejectedException("QQ 被动回复已过期或额度不足");
                remaining--;
                var sent = await source.Channel.SendMessageAsync(reply.Text, passiveSource: source,
                    messageReference: reply.QuoteId == null ? null : source.ReplyReference,
                    options: new QQBot.RequestOptions {
                        RetryMode = QQBot.RetryMode.AlwaysFail, CancellationToken = token, Timeout = 10000
                    });
                if (string.IsNullOrWhiteSpace(sent?.Id)) throw new InvalidDataException("QQ 未返回消息 ID");
            } finally {
                _gate.Release();
            }
        }
    }

    protected override async Task CloseAsync() {
        if (_client is not { } client) return;
        _sources.Clear();
        try {
            await client.StopAsync();
            await client.LogoutAsync();
        } finally {
            client.Dispose();
        }
    }
}
