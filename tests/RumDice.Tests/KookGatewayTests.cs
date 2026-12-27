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
            await client.SendAsync(new Reply("literal (met)all(met)") { Target = message.Target });
            var request = Assert.Single(gateway.Requests);
            Assert.Equal(9, request.GetProperty("type").GetInt32());
            Assert.Equal("42", request.GetProperty("target_id").ToString());
            Assert.DoesNotContain("(met)all(met)", request.GetProperty("content").GetString());
            await gateway.MessageAsync(3, true);
            var group = Assert.IsType<Message>(received[1]);
            Assert.Equal("channel", group.Target.EndpointType);
            Assert.Equal("88", group.Target.Address);
            await host.Services.GetRequiredService<PostReceiver>().DispatchAsync(group);
            await host.Services.GetRequiredService<MessageSender>().DrainOnceAsync(false);
            Assert.Equal("88", gateway.Requests[1].GetProperty("target_id").ToString());
            Assert.Equal("KOOK", gateway.Requests[1].GetProperty("content").GetString());
            // A channel outside the startup cache must be resolved, never silently skipped.
            await client.SendAsync(new Reply("uncached") { Target = new Target(Platform.Kook, "kook", "channel", "89") });
            Assert.Equal("89", gateway.Requests[2].GetProperty("target_id").ToString());
            await client.SendAsync(new Reply("hidden") { Target = group.SenderDirectTarget });
            Assert.Equal("42", gateway.Requests[3].GetProperty("target_id").ToString());
            Assert.Equal("direct-message/create", gateway.LastSendEndpoint);
            // The stub always resolves to user 42. A different recipient must never receive that DM.
            var mismatch = new Target(Platform.Kook, "kook", "user", "43");
            var recipient = await Assert.ThrowsAsync<InvalidOperationException>(() =>
                client.SendAsync(new Reply("private") { Target = mismatch }).AsTask());
            Assert.Contains("KOOK 私信收件人不匹配", recipient.Message);
            var invalid = await Assert.ThrowsAsync<InvalidOperationException>(() =>
                client.SendAsync(new Reply("text") { Target = group.Target, QuoteId = "secret" }).AsTask());
            Assert.Contains("无效的 KOOK 引用消息标识", invalid.Message);
            Assert.DoesNotContain("secret", invalid.Message);
            var unsupported = await Assert.ThrowsAsync<InvalidOperationException>(() =>
                client.SendAsync(new Reply("text") { Target = new Target(Platform.Kook, "kook", "group", "88") }).AsTask());
            Assert.Contains("无效的 KOOK 发送目标", unsupported.Message);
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

    private sealed class Gateway : IRestClient, Kook.Net.WebSockets.IWebSocketClient {
        internal static readonly Guid Chat = Guid.NewGuid();
        private readonly Guid _message = Guid.NewGuid();
        internal readonly List<JsonElement> Requests = [];
        internal string? LastSendEndpoint;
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
                    roles = Array.Empty<int>(), channels = new[] { new {
                        id = "88", name = "channel", guild_id = "77", type = 1,
                        permission_overwrites = Array.Empty<object>(), permission_users = Array.Empty<object>()
                    } }
                } }, meta = new { page = 1, page_total = 1, page_size = 50, total = 0 } },
                "user-chat/create" => new { code = Chat.ToString("N"),
                    target_info = new { id = "42", username = "A", identify_num = "1234", avatar = "", bot = false } },
                "channel/view" => new { id = "89", name = "uncached", guild_id = "77", type = 1,
                    permission_overwrites = Array.Empty<object>(), permission_users = Array.Empty<object>() },
                "user/offline" => new { },
                "direct-message/create" or "message/create" => new { msg_id = Guid.NewGuid(), msg_timestamp = 1700000000000L },
                _ => throw new NotSupportedException(endpoint)
            };
            var bytes = JsonSerializer.SerializeToUtf8Bytes(new { code = 0, message = "ok", data });
            return Task.FromResult((RestResponse)Activator.CreateInstance(typeof(RestResponse), BindingFlags.Instance | BindingFlags.NonPublic, null,
                [System.Net.HttpStatusCode.OK, new Dictionary<string, string>(), new MemoryStream(bytes),
                    new System.Net.Http.Headers.MediaTypeHeaderValue("application/json")], null)!);
        }
    }
}
