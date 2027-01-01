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
            QQBot.Net.RateLimitedException => "QQ 请求触发限流",
            QQBot.Net.HttpException http => $"HTTP {(int)http.HttpCode} QQ {http.ErrorCode} {http.QQBotCode}",
            _ => DescribeCommon(cause)
        });
    }

    internal static bool IsRateLimitCode(QQBot.QQBotErrorCode? code) => code is
        QQBot.QQBotErrorCode.ChannelHitWriteRateLimit or
        QQBot.QQBotErrorCode.MessageLimitExceeded or
        QQBot.QQBotErrorCode.SubChannelActiveMessageLimit or
        QQBot.QQBotErrorCode.ActiveMessagePushExceedsSubChannelLimit or
        QQBot.QQBotErrorCode.PrivateMessageActiveLimit or
        QQBot.QQBotErrorCode.PrivateMessageTotalLimit or
        QQBot.QQBotErrorCode.PostFrequencyLimitExceeded or
        QQBot.QQBotErrorCode.RateLimitFailed or
        QQBot.QQBotErrorCode.RateLimited or
        QQBot.QQBotErrorCode.EmojiReactionRateLimited or
        QQBot.QQBotErrorCode.SecurityHitMessageRateLimited or
        QQBot.QQBotErrorCode.TriggeredChannelRateLimit;

    internal static bool IsServerTransientCode(QQBot.QQBotErrorCode? code) => code is
        QQBot.QQBotErrorCode.RpcServiceCallFailed or
        QQBot.QQBotErrorCode.ChannelSystemError or
        QQBot.QQBotErrorCode.DownstreamCallFailed or
        QQBot.QQBotErrorCode.RpcCallFailed or
        QQBot.QQBotErrorCode.InternalServerError or
        QQBot.QQBotErrorCode.InternalSystemError;

    internal static SendResult ClassifyHttpSendException(QQBot.Net.HttpException http, bool dispatched) {
        string summary = $"HTTP {(int)http.HttpCode} QQ {http.ErrorCode} {http.QQBotCode}";
        if (http.HttpCode == System.Net.HttpStatusCode.TooManyRequests || IsRateLimitCode(http.QQBotCode))
            return SendResult.RateLimited(summary);
        if ((int)http.HttpCode >= 500 || IsServerTransientCode(http.QQBotCode))
            return dispatched ? SendResult.Unknown($"{summary}，结果未知") : SendResult.TransientFailure(summary);
        if ((int)http.HttpCode is >= 400 and < 500 || http.ErrorCode != null || http.QQBotCode != null)
            return SendResult.Rejected(summary);
        return dispatched ? SendResult.Unknown($"{summary}，结果未知") : SendResult.TransientFailure(summary);
    }

    protected override SendResult ClassifySendException(Exception error, bool dispatched) {
        var cause = error.GetBaseException();
        return cause switch {
            QQBot.Net.RateLimitedException => SendResult.RateLimited("QQ 请求触发限流"),
            QQBot.Net.WebSocketClosedException socket => dispatched
                ? SendResult.Unknown($"QQ WebSocket {socket.CloseCode}，结果未知")
                : SendResult.Disconnected($"QQ WebSocket {socket.CloseCode}"),
            QQBot.WebSocket.GatewayReconnectException => dispatched
                ? SendResult.Unknown("QQ 连接重连中，结果未知")
                : SendResult.Disconnected("QQ 连接重连中"),
            QQBot.Net.HttpException http => ClassifyHttpSendException(http, dispatched),
            _ => ClassifyCommonSendException(cause, dispatched)
        };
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

    private static bool IsQQSdkType(Type type) =>
        type.Namespace is "QQBot" || type.Namespace?.StartsWith("QQBot.", StringComparison.Ordinal) == true;

    private static bool ContainsControlTag(string text) =>
        text.Contains("<@", StringComparison.Ordinal) ||
        text.Contains("<#", StringComparison.Ordinal) ||
        text.Contains("<qqbot-", StringComparison.OrdinalIgnoreCase) ||
        text.Contains("@everyone", StringComparison.OrdinalIgnoreCase);

    protected override async Task<SendResult> SendCoreAsync(Reply reply, string account, Action markDispatching, CancellationToken token) {
        if (reply.HasFeature(IsQQSdkType))
            return SendResult.Rejected("QQ 富媒体及 SDK 扩展载荷未开放");
        var target = reply.Target!;
        if (target.EndpointType is not ("group" or "private") || string.IsNullOrWhiteSpace(target.Address))
            return SendResult.Rejected("无效的 QQ 发送目标");
        if (reply.Link is not { } origin || target != origin.Target ||
            origin.AccountId != account || !_sources.TryGetValue(origin, out var passive))
            return SendResult.Rejected("QQ 需要同会话的原始消息");
        if (ContainsControlTag(reply.Text!))
            return SendResult.Rejected("QQ 文本含控制标记");
        return await passive.SendAsync(reply, RequestTimeoutMs, markDispatching, token);
    }

    private sealed class PassiveReply(SocketUserMessage source, int remaining) {
        private readonly SemaphoreSlim _gate = new(1, 1);

        internal async Task<SendResult> SendAsync(Reply reply, int timeoutMs, Action markDispatching, CancellationToken token) {
            if (reply.QuoteId != null && (reply.QuoteId != source.Id || source.ReplyReference == null))
                return SendResult.Rejected("QQ 无法引用指定消息");
            await _gate.WaitAsync(token);
            try {
                if (source.Timestamp <= DateTimeOffset.UtcNow.AddHours(-1) || remaining <= 0)
                    return SendResult.Rejected("QQ 被动回复已过期或额度不足");
                remaining--;
                using var requestCts = CancellationTokenSource.CreateLinkedTokenSource(token);
                bool rateLimited = false;
                TimeSpan? retryAfter = null;
                var options = new QQBot.RequestOptions {
                    RetryMode = QQBot.RetryMode.AlwaysFail,
                    CancellationToken = requestCts.Token,
                    Timeout = timeoutMs,
                    RatelimitCallback = info => {
                        Volatile.Write(ref rateLimited, true);
                        if (info.ResetAfter is { } wait && wait > TimeSpan.Zero)
                            retryAfter = wait;
                        requestCts.Cancel();
                        return Task.CompletedTask;
                    }
                };
                markDispatching();
                QQBot.IUserMessage? sent;
                try {
                    sent = await source.Channel.SendMessageAsync(reply.Text, passiveSource: source,
                        messageReference: reply.QuoteId == null ? null : source.ReplyReference,
                        options: options);
                } catch (QQBot.Net.RateLimitedException) {
                    remaining++;
                    throw new SendRateLimitedException("QQ 请求触发限流", retryAfter);
                } catch (Exception ex) when (ex is TimeoutException or OperationCanceledException &&
                                             !token.IsCancellationRequested && Volatile.Read(ref rateLimited)) {
                    throw new SendRateLimitedException("QQ 请求触发限流", retryAfter);
                }
                return string.IsNullOrWhiteSpace(sent?.Id)
                    ? SendResult.Unknown("QQ 未返回消息 ID")
                    : SendResult.Sent(sent.Id);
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
