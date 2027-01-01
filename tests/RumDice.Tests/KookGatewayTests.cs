using System.Reflection;
using System.Text.Json;
using Kook.Net.Rest;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using RumDice.Core;
using RumDice.Core.Startup;
using RumDice.Framework;
using Xunit;
using Headers = System.Collections.Generic.IEnumerable<System.Collections.Generic.KeyValuePair<string,System.Collections.Generic.IEnumerable<string>>>;

namespace RumDice.Tests;

public sealed class KookGatewayTests {
    [Fact]
    public async Task KookRoutesChannelAndPrivateRepliesAndEscapesMentions() {
        using var temp = new TemporaryDirectory();
        var env = RuntimeEnv.Create(temp.Root, new AppSetting {
            ServerConfig = new() { KOOKbot = true, KookToken = "fixture" }
        });
        var gateway = new Gateway();
        var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var logger = InterfaceStub.Create<IRumLogger>((_, args) => {
            if (args?[1] as string == "Online") ready.TrySetResult();
            return null;
        });
        var client = new KookClientConnector(env, logger) {
            Config = new() { RestClientProvider = _ => gateway, WebSocketProvider = () => gateway }
        };
        using var host = Startup.BuildHost(new LaunchConfiguration("fixture", env), temp.Root, services => {
            services.RemoveAll<IPlatformClient>();
            services.AddSingleton<IPlatformClient>(client);
            services.AddSingleton(logger);
        });
        host.Services.GetRequiredService<ReplyTextStore>().Load();
        var received = new List<Post>();
        try {
            var resolved = new TaskCompletionSource<Message>(TaskCreationOptions.RunContinuationsAsynchronously);
            await client.StartAsync(post => {
                if (post is Message { Text: "missing" } message) resolved.TrySetResult(message);
                else received.Add(post);
            });
            await ready.Task.WaitAsync(TimeSpan.FromSeconds(4));
            await gateway.MessageAsync(1);
            await gateway.MessageAsync(2);
            var message = Assert.IsType<Message>(Assert.Single(received));
            Assert.Equal("echo KOOK", message.Text);
            Assert.Equal("42", message.Sender.Id);
            Assert.Equal("dm-chat", message.Target.EndpointType);
            Assert.Equal(Gateway.Chat.ToString(), message.Target.Address);
            var firstSent = await client.SendAsync(new Reply("literal (met)all(met)") { Target = message.Target });
            Assert.Equal(SendStatusType.Sent, firstSent.Status);
            Assert.True(Guid.TryParseExact(firstSent.MessageId, "D", out var sentGuid) && sentGuid != Guid.Empty);
            var request = Assert.Single(gateway.Requests);
            Assert.Equal(9, request.GetProperty("type").GetInt32());
            Assert.Equal("42", request.GetProperty("target_id").ToString());
            Assert.DoesNotContain("(met)all(met)", request.GetProperty("content").GetString());
            await gateway.MessageAsync(3, true);
            var group = Assert.IsType<Message>(received[1]);
            Assert.Equal("channel", group.Target.EndpointType);
            Assert.Equal("88", group.Target.Address);
            await host.Services.GetRequiredService<PostReceiver>().DispatchAsync(group);
            var drained = await host.Services.GetRequiredService<MessageSender>().DrainOnceAsync(false);
            Assert.Equal(SendStatusType.Sent, Assert.Single(drained).Status);
            Assert.Equal("88", gateway.Requests[1].GetProperty("target_id").ToString());
            Assert.Equal("KOOK", gateway.Requests[1].GetProperty("content").GetString());
            // A channel outside the startup cache must be resolved, never silently skipped.
            var uncached = await client.SendAsync(new Reply("uncached") { Target = new Target(Platform.Kook, "kook", "channel", "89") });
            Assert.Equal(SendStatusType.Sent, uncached.Status);
            Assert.Equal("89", gateway.Requests[2].GetProperty("target_id").ToString());
            var hidden = await client.SendAsync(new Reply("hidden") { Target = group.SenderDirectTarget });
            Assert.Equal(SendStatusType.Sent, hidden.Status);
            Assert.Equal("42", gateway.Requests[3].GetProperty("target_id").ToString());
            Assert.Equal("direct-message/create", gateway.LastSendEndpoint);
            // The stub always resolves to user 42. A different recipient must never receive that DM.
            var mismatch = new Target(Platform.Kook, "kook", "user", "43");
            var recipient = await client.SendAsync(new Reply("private") { Target = mismatch });
            Assert.Equal(SendStatusType.Rejected, recipient.Status);
            Assert.Contains("KOOK 私信收件人不匹配", recipient.Reason);
            var invalid = await client.SendAsync(new Reply("text") { Target = group.Target, QuoteId = "secret" });
            Assert.Equal(SendStatusType.Rejected, invalid.Status);
            Assert.Contains("无效的 KOOK 引用消息标识", invalid.Reason);
            Assert.DoesNotContain("secret", invalid.Reason);
            var unsupported = await client.SendAsync(new Reply("text") { Target = new Target(Platform.Kook, "kook", "group", "88") });
            Assert.Equal(SendStatusType.Rejected, unsupported.Status);
            Assert.Contains("无效的 KOOK 发送目标", unsupported.Reason);
            Assert.Equal(4, gateway.Requests.Count);
            await gateway.WithoutChatAsync();
            var recovered = await resolved.Task.WaitAsync(TimeSpan.FromSeconds(3));
            Assert.Equal(Gateway.Chat.ToString(), recovered.Target.Address);
        } finally {
            await client.StopAsync(default).WaitAsync(TimeSpan.FromSeconds(5));
        }
    }

    [Fact]
    public async Task ProbeSeparatesPlatformFailuresWithoutSendingMessages() {
        using var temp = new TemporaryDirectory();
        var env = RuntimeEnv.Create(temp.Root, new AppSetting {
            ServerConfig = new() { KOOKbot = true, KookToken = "fixture", QQbot = true }
        });
        var log = InterfaceStub.Create<IRumLogger>((_, _) => null);
        var gateway = new Gateway();
        var kook = new KookClientConnector(env, log) {
            Config = new() { RestClientProvider = _ => gateway, WebSocketProvider = () => gateway }
        };
        using var output = new StringWriter();
        int status = await Startup.ProbeAsync([new QQClientConnector(env, log), kook], output);
        Assert.Equal(1, status);
        Assert.Contains("qq failed", output.ToString());
        Assert.Contains("kook ready", output.ToString());
        Assert.DoesNotContain("fixture", output.ToString());
        Assert.Empty(gateway.Requests);
    }

    [Fact]
    public async Task KookClassifiesCacheMissesRateLimitsPayloadsAndPhaseTimeouts() {
        using var temp = new TemporaryDirectory();
        var env = RuntimeEnv.Create(temp.Root, new AppSetting {
            ServerConfig = new() { KOOKbot = true, KookToken = "fixture" }
        });
        var gateway = new Gateway();
        var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var warnings = new List<string>();
        var logger = InterfaceStub.Create<IRumLogger>((method, args) => {
            if (args?[1] as string == "Online") ready.TrySetResult();
            if (method.Name == "Warn" && args?[1] is string w) warnings.Add(w);
            return null;
        });
        var client = new KookClientConnector(env, logger) {
            SendTimeout = TimeSpan.FromMilliseconds(100),
            Config = new() { RestClientProvider = _ => gateway, WebSocketProvider = () => gateway }
        };
        var channelTarget = new Target(Platform.Kook, "kook", "channel", "88");
        try {
            // 未就绪离线阶段返回 Disconnected。
            var offline = await client.SendAsync(new Reply("offline") { Target = channelTarget });
            Assert.Equal(SendStatusType.Disconnected, offline.Status);

            await client.StartAsync(_ => { });
            await ready.Task.WaitAsync(TimeSpan.FromSeconds(4));

            // 空白文本、挂载 Kook SDK 特性与缓存中的非文字频道（分组频道 90）均直接返回 Rejected。
            Assert.Equal(SendStatusType.Rejected, (await client.SendAsync(new Reply(" \t ") { Target = channelTarget })).Status);

            var cardReply = new Reply("with-card") { Target = channelTarget };
            cardReply.SetFeature<Kook.ICard>(new Kook.CardBuilder().Build());
            var cardRejected = await client.SendAsync(cardReply);
            Assert.Equal(SendStatusType.Rejected, cardRejected.Status);
            Assert.Contains("卡片及 SDK 扩展载荷未开放", cardRejected.Reason);

            int channelViewsBefore = gateway.ChannelViewCalls;
            var categoryRejected = await client.SendAsync(new Reply("category") {
                Target = new Target(Platform.Kook, "kook", "channel", "90")
            });
            Assert.Equal(SendStatusType.Rejected, categoryRejected.Status);
            Assert.Contains("不是文字频道", categoryRejected.Reason);
            Assert.Equal(channelViewsBefore, gateway.ChannelViewCalls);

            // 普通非 SDK 特性放行，[CQ:...] 按字面转义发送。
            var literalCq = new Reply("[CQ:at,qq=all]") { Target = channelTarget };
            literalCq.SetFeature("app-trace");
            var sentCq = await client.SendAsync(literalCq);
            Assert.Equal(SendStatusType.Sent, sentCq.Status);
            Assert.Equal(@"\[CQ:at,qq=all\]", Assert.Single(gateway.Requests).GetProperty("content").GetString());

            // 缓存未命中且远端返回 HTTP 200 业务拒绝（40000 / 40300）返回脱敏 Rejected。
            gateway.CustomHandler = (endpoint, _) => endpoint.StartsWith("channel/view")
                ? Gateway.Respond(System.Net.HttpStatusCode.OK, new { code = 40000, message = "secret-not-found" })
                : null;
            var missingChannel = await client.SendAsync(new Reply("hi") {
                Target = new Target(Platform.Kook, "kook", "channel", "404")
            });
            Assert.Equal(SendStatusType.Rejected, missingChannel.Status);
            Assert.DoesNotContain("secret-not-found", missingChannel.Reason);

            gateway.CustomHandler = (endpoint, _) => endpoint.StartsWith("channel/view")
                ? Gateway.Respond(System.Net.HttpStatusCode.OK, new { code = 40300, message = "secret-no-perm" })
                : null;
            var forbiddenChannel = await client.SendAsync(new Reply("hi") {
                Target = new Target(Platform.Kook, "kook", "channel", "403")
            });
            Assert.Equal(SendStatusType.Rejected, forbiddenChannel.Status);
            Assert.Contains("MissingPermissions", forbiddenChannel.Reason);

            // 两阶段区分：补查期超时/503 为确定未发出的 TransientFailure；发信 POST 期超时/空 ID 为 Unknown。
            gateway.CustomHandler = (endpoint, token) => endpoint.StartsWith("channel/view")
                ? DelayHang(token) : null;
            var lookupTimeout = await client.SendAsync(new Reply("hi") {
                Target = new Target(Platform.Kook, "kook", "channel", "504")
            });
            Assert.Equal(SendStatusType.TransientFailure, lookupTimeout.Status);

            gateway.CustomHandler = (endpoint, _) => endpoint.StartsWith("channel/view")
                ? Gateway.Respond(System.Net.HttpStatusCode.ServiceUnavailable, new { code = 503, message = "down" }) : null;
            var lookup503 = await client.SendAsync(new Reply("hi") {
                Target = new Target(Platform.Kook, "kook", "channel", "503")
            });
            Assert.Equal(SendStatusType.TransientFailure, lookup503.Status);

            gateway.CustomHandler = (endpoint, token) => endpoint == "message/create"
                ? DelayHang(token) : null;
            var sendTimeout = await client.SendAsync(new Reply("hi") { Target = channelTarget });
            Assert.Equal(SendStatusType.Unknown, sendTimeout.Status);

            gateway.CustomHandler = (endpoint, _) => endpoint == "message/create"
                ? Gateway.Respond(System.Net.HttpStatusCode.OK, new { code = 0, message = "ok", data = new { msg_id = Guid.Empty, msg_timestamp = 1700000000000L } })
                : null;
            var emptyId = await client.SendAsync(new Reply("hi") { Target = channelTarget });
            Assert.Equal(SendStatusType.Unknown, emptyId.Status);

            // 发信 POST 已经在途时由调用方取消：抛出 OperationCanceledException 并记录“发送中取消，结果未知”告警。
            var enteredPost = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            gateway.CustomHandler = (endpoint, token) => {
                if (endpoint != "message/create") return null;
                enteredPost.TrySetResult();
                return DelayHang(token);
            };
            using var callerCts = new CancellationTokenSource();
            var pendingSend = client.SendAsync(new Reply("in-flight") { Target = channelTarget }, callerCts.Token).AsTask();
            await enteredPost.Task.WaitAsync(TimeSpan.FromSeconds(2));
            callerCts.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => pendingSend);
            Assert.Contains(warnings, w => w.Contains("发送中取消，结果未知"));

            // 带标准 X-Rate-Limit-* 头的 HTTP 429 精确单次即停（Calls == 1）并带回 RetryAfter；桶冷却期内再次请求预限流零发网即返。
            int attempts = 0;
            gateway.CustomHandler = (endpoint, _) => {
                if (!endpoint.StartsWith("channel/view")) return null;
                Interlocked.Increment(ref attempts);
                return Gateway.Respond(System.Net.HttpStatusCode.TooManyRequests, new { code = 429, message = "rate" },
                    new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) {
                        ["X-Rate-Limit-Limit"] = "5",
                        ["X-Rate-Limit-Remaining"] = "0",
                        ["X-Rate-Limit-Reset"] = "5",
                        ["X-Rate-Limit-Bucket"] = "channel-view"
                    });
            };
            var lookup429 = await client.SendAsync(new Reply("hi") {
                Target = new Target(Platform.Kook, "kook", "channel", "429")
            });
            Assert.Equal(SendStatusType.RateLimited, lookup429.Status);
            Assert.Equal(1, attempts);

            var preemptive = await client.SendAsync(new Reply("hi") {
                Target = new Target(Platform.Kook, "kook", "channel", "429")
            });
            Assert.Equal(SendStatusType.RateLimited, preemptive.Status);
            Assert.Equal(1, attempts);

            attempts = 0;
            gateway.CustomHandler = (endpoint, _) => endpoint != "message/create" ? null : Yield429();
            Task<RestResponse> Yield429() => Task.Run(async () => {
                Interlocked.Increment(ref attempts);
                await Task.Yield();
                return await Gateway.Respond(System.Net.HttpStatusCode.TooManyRequests, new { code = 429, message = "rate" });
            });
            var send429 = await client.SendAsync(new Reply("hi") { Target = channelTarget });
            Assert.Equal(SendStatusType.RateLimited, send429.Status);
            Assert.InRange(attempts, 1, 5);
            Assert.DoesNotContain(warnings, w => w.Contains("secret-"));
        } finally {
            await client.StopAsync(default).WaitAsync(TimeSpan.FromSeconds(5));
        }

        static async Task<RestResponse> DelayHang(CancellationToken token) {
            await Task.Delay(TimeSpan.FromSeconds(5), token);
            return await Gateway.Respond(System.Net.HttpStatusCode.OK, new { code = 0, message = "ok", data = new { } });
        }
    }

    private sealed class Gateway : IRestClient, Kook.Net.WebSockets.IWebSocketClient {
        internal static readonly Guid Chat = Guid.NewGuid();
        private readonly Guid _message = Guid.NewGuid();
        internal readonly List<JsonElement> Requests = [];
        internal string? LastSendEndpoint;
        internal int ChannelViewCalls;
        internal Func<string, CancellationToken, Task<RestResponse>?>? CustomHandler;
        public event Func<byte[], int, int, Task>? BinaryMessage { add { } remove { } }
        public event Func<Exception, Task>? Closed { add { } remove { } }
        public event Func<string, Task>? TextMessage;
        public void SetHeader(string key, string? value) { }
        public void SetKeepAliveInterval(TimeSpan interval) { }
        public void SetCancellationToken(CancellationToken token) { }
        public void Dispose() { }
        public Task ConnectAsync(string url) => TextMessage!("""{"s":1,"d":{"code":0,"session_id":"42f2c782-3398-4a66-bd47-0cb84079fe32"}}""");
        public Task DisconnectAsync(int code) => Task.CompletedTask;
        public Task SendAsync(byte[] buffer, int offset, int count, bool text) => Task.CompletedTask;
        public Task WithoutChatAsync() => TextMessage!(JsonSerializer.Serialize(new {
            s = 0, sn = 4, d = new {
                channel_type = "PERSON", type = 1, target_id = "100", author_id = "42", content = "missing",
                msg_id = Guid.NewGuid(), msg_timestamp = 1700000000000L,
                extra = new { type = 1, author = new { id = "42", username = "A", identify_num = "1234", avatar = "", bot = false } }
            }
        }));
        public Task MessageAsync(int sn, bool group = false) => TextMessage!(JsonSerializer.Serialize(new {
            s = 0, sn, d = new {
                channel_type = group ? "GROUP" : "PERSON", type = 1, target_id = group ? "88" : "100", author_id = "42", content = "echo KOOK",
                msg_id = _message, msg_timestamp = 1700000000000L,
                extra = new { type = 1, guild_id = "77", code = Chat.ToString("N"), author = new { id = "42", username = "A", identify_num = "1234", avatar = "", bot = false, roles = Array.Empty<int>() } }
            }
        }));
        public Task<RestResponse> SendAsync(HttpMethod method, string endpoint, CancellationToken token, string? reason, Headers? headers) =>
            SendAsync(method, endpoint, "{}", token, reason, headers);
        public Task<RestResponse> SendAsync(HttpMethod method, string endpoint, IReadOnlyDictionary<string, object> parts,
            CancellationToken token, string? reason, Headers? headers) => throw new NotSupportedException();
        public Task<RestResponse> SendAsync(HttpMethod method, string endpoint, string json, CancellationToken token,
            string? reason, Headers? headers) {
            var path = endpoint.Split('?')[0];
            if (path == "channel/view")
                Interlocked.Increment(ref ChannelViewCalls);
            if (CustomHandler?.Invoke(endpoint, token) is { } custom)
                return custom;
            if (path is "direct-message/create" or "message/create") {
                LastSendEndpoint = path;
                Requests.Add(JsonSerializer.Deserialize<JsonElement>(json));
            }
            object data = path switch {
                "gateway/index" => new { url = "wss://dummy.invalid/?compress=0" },
                "user/view" => new { id = "42", username = "A", identify_num = "1234", avatar = "", bot = false },
                "user/me" => new { id = "100", username = "bot", identify_num = "1234", avatar = "", bot = true },
                "guild/list" => new { items = new[] { new {
                    id = "77", name = "guild", topic = "", icon = "", region = "test", user_id = "42",
                    roles = Array.Empty<int>(), channels = new object[] {
                        new {
                            id = "88", name = "channel", guild_id = "77", type = 1,
                            permission_overwrites = Array.Empty<object>(), permission_users = Array.Empty<object>()
                        },
                        new {
                            id = "90", name = "category", guild_id = "77", type = 0, is_category = true,
                            permission_overwrites = Array.Empty<object>(), permission_users = Array.Empty<object>()
                        }
                    }
                } }, meta = new { page = 1, page_total = 1, page_size = 50, total = 0 } },
                "user-chat/create" => new { code = Chat.ToString("N"),
                    target_info = new { id = "42", username = "A", identify_num = "1234", avatar = "", bot = false } },
                "channel/view" => new { id = "89", name = "uncached", guild_id = "77", type = 1,
                    permission_overwrites = Array.Empty<object>(), permission_users = Array.Empty<object>() },
                "user/offline" => new { },
                "direct-message/create" or "message/create" => new { msg_id = Guid.NewGuid(), msg_timestamp = 1700000000000L },
                _ => throw new NotSupportedException(endpoint)
            };
            return Respond(System.Net.HttpStatusCode.OK, new { code = 0, message = "ok", data });
        }

        internal static Task<RestResponse> Respond(System.Net.HttpStatusCode status, object payload,
            Dictionary<string, string>? headers = null) {
            var bytes = JsonSerializer.SerializeToUtf8Bytes(payload);
            return Task.FromResult((RestResponse)Activator.CreateInstance(typeof(RestResponse), BindingFlags.Instance | BindingFlags.NonPublic, null,
                [status, headers ?? new Dictionary<string, string>(), new MemoryStream(bytes),
                    new System.Net.Http.Headers.MediaTypeHeaderValue("application/json")], null)!);
        }
    }
}
