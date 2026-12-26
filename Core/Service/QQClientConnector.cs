using System.Globalization;
using System.Diagnostics.CodeAnalysis;
using EleCho.GoCqHttpSdk;
using EleCho.GoCqHttpSdk.Post;
using EleCho.GoCqHttpSdk.Message;
using RumDice.Framework;

namespace RumDice.Core {
    public sealed class QQClientConnector(RuntimeEnv env, IRumLogger logger) : IPlatformClient {
        private CqWsSession? _session;

        public Platform Platform => Platform.QQ;
        public string ConnectionId { get; init; } = Platform.QQ.ToConnectionKey();
        public bool IsEnabled => env.Setting.ServerConfig.QQbot;

        public ValueTask SendAsync(Reply reply, CancellationToken cancellationToken = default) {
            cancellationToken.ThrowIfCancellationRequested();
            var session = _session ?? throw new InvalidOperationException("QQ 客户端尚未启动");
            var (address, message) = BuildMessage(reply);
            if (reply.Target!.EndpointType == "group")
                session.SendGroupMessage(address, message);
            else
                session.SendPrivateMessage(address, message);
            return ValueTask.CompletedTask;
        }

        internal static (long Address, CqMessage Message) BuildMessage(Reply reply) {
            var target = reply.Target;
            if (target is null || target.Platform != Platform.QQ || target.EndpointType is not ("group" or "private") ||
                !long.TryParse(target.Address, NumberStyles.None, CultureInfo.InvariantCulture, out long address) ||
                address <= 0 || address.ToString(CultureInfo.InvariantCulture) != target.Address)
                throw new ArgumentException("无效的 QQ 发送目标", nameof(reply));

            var message = new CqMessage();
            if (reply.ReplyToId is { } replyToId) {
                if (!long.TryParse(replyToId, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var id) ||
                    id == 0 || id.ToString(CultureInfo.InvariantCulture) != replyToId)
                    throw new ArgumentException("无效的 QQ 消息标识", nameof(reply));
                message.Add(new CqReplyMsg(id));
            }
            ArgumentNullException.ThrowIfNull(reply.Text);
            message.Add(new CqTextMsg(reply.Text));
            return (address, message);
        }

        public async ValueTask StartAsync(Action<Post> onReceived, CancellationToken cancellationToken = default) {
            ArgumentNullException.ThrowIfNull(onReceived);
            cancellationToken.ThrowIfCancellationRequested();
            var server = env.Setting.ServerConfig;
            _session = new CqWsSession(new CqWsSessionOptions {
                BaseUri = new UriBuilder("ws", server.Location, server.Port).Uri
            });

            void Receive(CqPostContext context) => ReceivePost(context, ConnectionId, logger, onReceived);

            _session.UseGroupMessage((context, next) => { Receive(context); next(); });
            _session.UsePrivateMessage((context, next) => { Receive(context); next(); });
            await _session.StartAsync();
        }

        internal static void ReceivePost(CqPostContext context, string connectionId, IRumLogger logger,
            Action<Post> onReceived) {
            if (TryConvert(context, connectionId, logger, out var post))
                onReceived(post);
        }

        internal static bool TryConvert(CqPostContext? context, string connectionId, IRumLogger logger,
            [NotNullWhen(true)] out Message? post) {
            try {
                if (context is not CqMessagePostContext { Message: not null } message)
                    throw new ArgumentException("缺少 QQ 消息", nameof(context));

                string name;
                string address;
                string endpoint;
                ScopeType scopeType;
                switch (context) {
                    case CqGroupMessagePostContext { Sender: not null } group:
                        name = string.IsNullOrWhiteSpace(group.Sender.Card)
                            ? group.Sender.Nickname ?? string.Empty : group.Sender.Card;
                        address = PositiveId(group.GroupId);
                        endpoint = "group";
                        scopeType = ScopeType.Group;
                        break;

                    case CqPrivateMessagePostContext { Sender: not null } direct:
                        name = direct.Sender.Nickname ?? string.Empty;
                        address = PositiveId(direct.UserId);
                        endpoint = "private";
                        scopeType = ScopeType.Direct;
                        break;

                    default:
                        throw new ArgumentException("缺少 QQ 消息发送者", nameof(context));
                }

                var connection = new Connection(connectionId, Platform.QQ, PositiveId(context.SelfId));
                var sender = new Sender(PositiveId(message.UserId), name);
                var scope = ScopeChain.Single(new Scope(scopeType, address));
                var quote = message.Message.OfType<CqReplyMsg>().FirstOrDefault();
                post = new Message(connection, ToUtcTimestamp(message.Time), MessageId(message.MessageId),
                    sender, scope, message.Message.Text, endpoint, address) {
                    RawText = message.RawMessage ?? message.Message.Text,
                    ReplyTo = quote?.Id is long id ? new MessageReference(MessageId(id)) : null
                };
                return true;
            } catch (Exception ex) {
                post = null;
                logger.Warn(ex, $"QQ {context?.GetType().Name ?? "Post"} 转换失败");
                return false;
            }
        }

        private static string PositiveId(long value) => value > 0
            ? value.ToString(CultureInfo.InvariantCulture) : throw new ArgumentOutOfRangeException(nameof(value));

        // QQ 消息号允许负数。
        private static string MessageId(long value) => value != 0
            ? value.ToString(CultureInfo.InvariantCulture) : throw new ArgumentOutOfRangeException(nameof(value));

        // 当前 SDK 从 Unix 秒取出的 DateTime 虽标为 Unspecified，刻度已经是 UTC。
        private static DateTimeOffset ToUtcTimestamp(DateTime time) => time.Kind == DateTimeKind.Local
            ? new DateTimeOffset(time).ToUniversalTime()
            : new DateTimeOffset(time, TimeSpan.Zero);
    }
}
