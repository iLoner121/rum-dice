using System.IO.Compression;
using System.Reflection;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using QQBot.Net.Rest;
using RumDice.Core;
using RumDice.Core.Startup;
using RumDice.Framework;
using Xunit;
using Headers = System.Collections.Generic.IEnumerable<System.Collections.Generic.KeyValuePair<string,System.Collections.Generic.IEnumerable<string>>>;

namespace RumDice.Tests;

public sealed class OfficialBotTests {
    private const string Group = "B2C3D4E5F6A1B2C3D4E5F6A1B2C3D4E5";
    private const string Member = "A1B2C3D4E5F6A1B2C3D4E5F6A1B2C3D4";
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(15);

    private static string Frame(int seq, string id, string type = "GROUP_AT_MESSAGE_CREATE", int messageType = 0) {
        bool direct = type == "C2C_MESSAGE_CREATE";
        var author = new Dictionary<string, object> {
            ["id"] = Member, ["username"] = "test", ["bot"] = false, [direct ? "user_openid" : "member_openid"] = Member
        };
        var data = new Dictionary<string, object> {
            ["author"] = author, ["content"] = $"echo {id}", ["id"] = id, ["message_type"] = messageType,
            ["timestamp"] = DateTimeOffset.UtcNow.ToString("O")
        };
        // 与实机双字段样本一致，直接交给 SDK。
        if (!direct) data["group_id"] = data["group_openid"] = Group;
        return JsonSerializer.Serialize(new { op = 0, s = seq, t = type, d = data });
    }

    [Fact]
    public async Task OfficialSdkRoutesEchoResumesAndKeepsSeparatePassiveSources() {
        using var temp = new TemporaryDirectory();
        var variable = "RUMDICE_FIXTURE_" + Guid.NewGuid().ToString("N");
        var env = RuntimeEnv.Create(temp.Root, new AppSetting {
            ServerConfig = new() { QQbot = true, QQAppId = "123456789", QQAppSecretEnv = variable }
        });
        var socket = new FakeSocket();
        var rest = new FakeRest();
        var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var log = InterfaceStub.Create<IRumLogger>((_, args) => {
            if (args?[1] as string == "Online") ready.TrySetResult();
            return null;
        });
        var qq = new QQClientConnector(env, log) {
            Config = new() { WebSocketProvider = () => socket, RestClientProvider = _ => rest }
        };
        using var host = Startup.BuildHost(new LaunchConfiguration("fixture", env), temp.Root, services => {
            services.RemoveAll<IPlatformClient>();
            services.AddSingleton<IPlatformClient>(qq);
            services.AddSingleton(log);
        });
        var receiver = host.Services.GetRequiredService<PostReceiver>();
        var sender = host.Services.GetRequiredService<MessageSender>();
        host.Services.GetRequiredService<ReplyTextStore>().Load();
        var posts = new List<Post>();
        Environment.SetEnvironmentVariable(variable, "fixture");
        try {
            await qq.StartAsync(posts.Add);
            await socket.Identify.Task.WaitAsync(Timeout);
            await socket.Push("""{"op":0,"s":1,"t":"READY","d":{"version":1,"session_id":"42f2c782-3398-4a66-bd47-0cb84079fe32","user":{"id":"12345","username":"bot","bot":true},"shard":[0,1]}}""");
            await ready.Task.WaitAsync(Timeout);
            await socket.Push(Frame(2, "G"));
            await socket.Push(Frame(3, "G"));
            await socket.Push(Frame(4, "ignored").Replace("echo ignored", "   "));
            var group = Assert.IsType<Message>(Assert.Single(posts));
            Assert.Equal(Group, group.Target.Address);
            Assert.Equal(Member, group.Sender.Id);
            Assert.Equal("12345", group.Connection.AccountId);
            Assert.Equal(TimeSpan.Zero, group.Timestamp.Offset);
            await receiver.DispatchAsync(group);
            await sender.DrainOnceAsync(false);
            Assert.Equal("G", Assert.Single(rest.Sent).Text);

            ready = new(TaskCreationOptions.RunContinuationsAsynchronously);
            await socket.Push("""{"op":7,"d":null}""");
            await socket.Resume.Task.WaitAsync(Timeout);
            await socket.Push("""{"op":0,"s":5,"t":"RESUMED","d":{}}""");
            await ready.Task.WaitAsync(Timeout);
            await socket.PushCompressed(Frame(6, "D", "C2C_MESSAGE_CREATE"));
            await socket.PushCompressed(Frame(7, "G2"));
            Assert.Equal(3, posts.Count);
            var direct = Assert.IsType<Message>(posts[1]);
            Assert.Equal("private", direct.Target.EndpointType);
            await receiver.DispatchAsync(direct);
            await sender.SendMessageAsync("second", group);
            await sender.DrainOnceAsync(false);
            Assert.Equal(["G", "D", "G"], rest.Sent.Select(x => x.Id));
            Assert.Equal($"v2/groups/{Group}/messages", rest.Sent[0].Path);
            Assert.Equal($"v2/users/{Member}/messages", rest.Sent[1].Path);
            Assert.NotEqual(rest.Sent[0].Sequence, rest.Sent[2].Sequence);
            var reply = new Reply("ok") { Target = group.Target }.Bind(group);
            var targetMismatch = await qq.SendAsync(reply with { Target = direct.Target });
            Assert.Equal(SendStatusType.Rejected, targetMismatch.Status);
            var missing = await qq.SendAsync(new Reply("no origin") { Target = group.Target });
            Assert.Equal(SendStatusType.Rejected, missing.Status);
            Assert.Contains("QQ 需要同会话的原始消息", missing.Reason);
            foreach (var id in new[] { group.Id, "another" }) {
                var quote = await qq.SendAsync(reply with { QuoteId = id });
                Assert.Equal(SendStatusType.Rejected, quote.Status);
                Assert.Contains("QQ 无法引用指定消息", quote.Reason);
            }
            var control = await qq.SendAsync(reply with { Text = "<@secret>" });
            Assert.Equal(SendStatusType.Rejected, control.Status);
            Assert.Contains("QQ 文本含控制标记", control.Reason);
            Assert.DoesNotContain("secret", control.Reason);
            Assert.Equal(3, rest.Sent.Count);
            // 拒绝的载荷不占用被动回复额度。
            for (int i = 0; i < 3; i++) {
                var ok = await qq.SendAsync(reply);
                Assert.Equal(SendStatusType.Sent, ok.Status);
                Assert.Equal("out", ok.MessageId);
            }
            var exhausted = await qq.SendAsync(reply);
            Assert.Equal(SendStatusType.Rejected, exhausted.Status);
            Assert.Contains("过期或额度不足", exhausted.Reason);
            Assert.Equal(6, rest.Sent.Count);
        } finally {
            Environment.SetEnvironmentVariable(variable, null);
            await qq.StopAsync(default).WaitAsync(Timeout);
        }
        Assert.True(socket.Disposed);
    }

    [Fact]
    public void ReplyLinkIsScopedAndDoesNotMutateTemplates() {
        var source = TestMessages.Group();
        var origin = source.Link;
        var template = new Reply("one") { QuoteId = "q" };
        var reply = template.Bind(source);
        Assert.Null(template.Link);
        Assert.Null(typeof(Reply).GetProperty("Link"));
        Assert.Null(typeof(Reply).GetMethod("Bind"));
        Assert.Same(origin, reply.Link);
        Assert.Same(origin, reply.Rendered("first", true).Link);
        Assert.Equal("q", reply.Rendered("first", true).QuoteId);
        var another = TestMessages.Group();
        Assert.Same(another.Link, reply.Bind(another).Link);
        Assert.NotSame(origin, another.Link);
        Assert.Same(origin, reply.Rendered("two", false).Link);
        Assert.Null(reply.Rendered("two", false).QuoteId);
        Assert.Null(reply.Bind(null).Link);
        Assert.Null((reply with { Target = TestMessages.Direct().Target }).Bind(source).Link);
    }

    [Fact]
    public async Task CredentialsAreReadOnlyAtPlatformStartup() {
        using var temp = new TemporaryDirectory();
        var path = Path.Combine(temp.Root, "AppSetting.json");
        File.WriteAllText(path, """{"ServerConfig":{"QQbot":true,"KOOKbot":false,"Location":"127.0.0.1","Port":8080}}""");
        Assert.Contains("QQAppId", Assert.Throws<InvalidDataException>(() => LaunchConfiguration.Load(path, true)).Message);
        File.WriteAllText(path, """{"ServerConfig":{"QQbot":true,"KOOKbot":false,"QQAppId":"12345","QQAppSecretEnv":"RUMDICE_TEST_ABSENT_QQ_TOKEN"}}""");
        LaunchConfiguration.Load(path, false);
        var config = LaunchConfiguration.Load(path, true);
        var warnings = new List<string>();
        var log = InterfaceStub.Create<IRumLogger>((method, args) => {
            if (method.Name == "Warn") warnings.Add((string)args![1]!);
            return null;
        });
        using var output = new StringWriter();
        Assert.Equal(1, await Startup.ProbeAsync([new QQClientConnector(config.Env, log)], output));
        Assert.Contains(warnings, w => w.Contains("QQAppSecretEnv"));
        Assert.Contains("qq failed", output.ToString());
        File.WriteAllText(path, """{"ServerConfig":{"QQbot":false,"KOOKbot":true,"KookToken":"marker","KookTokenEnv":"TOKEN"}}""");
        Assert.DoesNotContain("marker", Assert.Throws<InvalidDataException>(() => LaunchConfiguration.Load(path, true)).Message);
    }

    [Theory]
    [InlineData("ABC-DEF")]
    [InlineData("ENV\n")]
    [InlineData("1BAD")]
    public void OfflineCheckValidatesEnvironmentVariableNames(string name) {
        using var temp = new TemporaryDirectory();
        var path = Path.Combine(temp.Root, "AppSetting.json");
        File.WriteAllText(path, JsonSerializer.Serialize(new { ServerConfig = new {
            QQbot = false, KOOKbot = true, KookTokenEnv = name
        }}));
        var error = Assert.Throws<InvalidDataException>(() => LaunchConfiguration.Load(path, false));
        Assert.Contains("KookTokenEnv", error.Message);
    }

    [Fact]
    public async Task OfficialSdkClassifiesRateLimitsRejectionsPayloadsAndUnknownOutcomes() {
        using var temp = new TemporaryDirectory();
        var variable = "RUMDICE_FIXTURE_" + Guid.NewGuid().ToString("N");
        var env = RuntimeEnv.Create(temp.Root, new AppSetting {
            ServerConfig = new() { QQbot = true, QQAppId = "123456789", QQAppSecretEnv = variable }
        });
        var socket = new FakeSocket();
        var rest = new FakeRest();
        var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var warnings = new List<string>();
        var log = InterfaceStub.Create<IRumLogger>((method, args) => {
            if (args?[1] as string == "Online") ready.TrySetResult();
            if (method.Name == "Warn" && args?[1] is string w) warnings.Add(w);
            return null;
        });
        var qq = new QQClientConnector(env, log) {
            SendTimeout = TimeSpan.FromMilliseconds(100),
            Config = new() { WebSocketProvider = () => socket, RestClientProvider = _ => rest }
        };
        var posts = new List<Post>();
        Environment.SetEnvironmentVariable(variable, "fixture");
        try {
            var offline = await qq.SendAsync(new Reply("before-ready") {
                Target = new Target(Platform.QQ, "qq", "group", Group)
            });
            Assert.Equal(SendStatusType.Disconnected, offline.Status);

            await qq.StartAsync(posts.Add);
            await socket.Identify.Task.WaitAsync(Timeout);
            await socket.Push("""{"op":0,"s":1,"t":"READY","d":{"version":1,"session_id":"42f2c782-3398-4a66-bd47-0cb84079fe32","user":{"id":"12345","username":"bot","bot":true},"shard":[0,1]}}""");
            await ready.Task.WaitAsync(Timeout);

            await socket.Push(Frame(2, "M1"));
            await socket.Push(Frame(3, "M2"));
            var first = Assert.IsType<Message>(posts[0]);
            var second = Assert.IsType<Message>(posts[1]);
            var baseReply = new Reply("ok").Bind(first);

            // 空白、非法端点、扩展控制标记与 SDK 特性载荷均在发信前拒绝且不消耗被动额度。
            Assert.Equal(SendStatusType.Rejected, (await qq.SendAsync(baseReply with { Text = "   " })).Status);
            var badEndpoint = await qq.SendAsync(new Reply("hi") {
                Target = new Target(Platform.QQ, "qq", "channel", Group)
            });
            Assert.Equal(SendStatusType.Rejected, badEndpoint.Status);
            Assert.Contains("无效的 QQ 发送目标", badEndpoint.Reason);

            foreach (var tag in new[] { "hi @everyone", "go <#12345>", "<QQBOT-cmd>" }) {
                var blocked = await qq.SendAsync(baseReply with { Text = tag });
                Assert.Equal(SendStatusType.Rejected, blocked.Status);
                Assert.Contains("QQ 文本含控制标记", blocked.Reason);
            }

            var withSdkFeature = baseReply with { Text = "card" };
            withSdkFeature.SetFeature(new QQBot.EmbedBuilder().WithTitle("secret-card").Build());
            var sdkRejected = await qq.SendAsync(withSdkFeature);
            Assert.Equal(SendStatusType.Rejected, sdkRejected.Status);
            Assert.Contains("扩展载荷未开放", sdkRejected.Reason);
            Assert.Equal(0, rest.PostAttempts);

            // 普通非 SDK 元数据特性与字面 [CQ:...] 文本按纯文本原样发送（消耗 M1 第 1/5 次额度）。
            var literalCq = baseReply with { Text = "[CQ:image,file=test.png]" };
            literalCq.SetFeature("trace-meta");
            var sentLiteral = await qq.SendAsync(literalCq);
            Assert.Equal(SendStatusType.Sent, sentLiteral.Status);
            Assert.Equal("out", sentLiteral.MessageId);
            Assert.Equal("[CQ:image,file=test.png]", Assert.Single(rest.Sent).Text);

            // 远端 400 与 HTTP 200 业务错误码均返回脱敏 Rejected（消耗 M1 第 2、3/5 次额度）。
            rest.NextSendOverride = _ => FakeRest.RespondStatus(System.Net.HttpStatusCode.BadRequest,
                """{"code":304016,"err_code":40034106,"message":"secret-reject"}""");
            var bad400 = await qq.SendAsync(baseReply);
            Assert.Equal(SendStatusType.Rejected, bad400.Status);
            Assert.DoesNotContain("secret-reject", bad400.Reason);

            rest.NextSendOverride = _ => FakeRest.RespondStatus(System.Net.HttpStatusCode.OK,
                """{"code":50006,"message":"secret-empty"}""");
            var biz200 = await qq.SendAsync(baseReply);
            Assert.Equal(SendStatusType.Rejected, biz200.Status);
            Assert.DoesNotContain("secret-empty", biz200.Reason);

            // 使用 M2 验证发信 POST 期的 503、空消息 ID 与超时均归为 Unknown。
            var secondReply = new Reply("m2").Bind(second);
            rest.NextSendOverride = _ => FakeRest.RespondStatus(System.Net.HttpStatusCode.ServiceUnavailable,
                """{"message":"upstream down"}""");
            Assert.Equal(SendStatusType.Unknown, (await qq.SendAsync(secondReply)).Status);

            rest.NextSendOverride = _ => FakeRest.RespondStatus(System.Net.HttpStatusCode.OK,
                """{"id":"","timestamp":"2026-12-27T00:00:00+08:00"}""");
            var emptyId = await qq.SendAsync(secondReply);
            Assert.Equal(SendStatusType.Unknown, emptyId.Status);
            Assert.Contains("未返回消息 ID", emptyId.Reason);

            rest.NextSendOverride = async token => {
                await Task.Delay(TimeSpan.FromSeconds(5), token);
                return await FakeRest.RespondStatus(System.Net.HttpStatusCode.OK, """{"id":"late"}""");
            };
            var timedOut = await qq.SendAsync(secondReply);
            Assert.Equal(SendStatusType.Unknown, timedOut.Status);

            // M1 消耗第 4/5 次正常发送后，剩余最后 1 次额度用于验证 HTTP 429 单次即停（禁止 SDK 桶内紧循环重试）。
            rest.NextSendOverride = null;
            Assert.Equal(SendStatusType.Sent, (await qq.SendAsync(baseReply)).Status);

            int before429 = rest.PostAttempts;
            rest.NextSendOverride = async _ => {
                await Task.Yield();
                return await FakeRest.RespondStatus(System.Net.HttpStatusCode.TooManyRequests,
                    """{"code":20028,"message":"secret-rate-limit"}""");
            };
            var throttled = await qq.SendAsync(baseReply);
            Assert.Equal(SendStatusType.RateLimited, throttled.Status);
            Assert.InRange(rest.PostAttempts - before429, 1, 5);

            // M1 的 5 次额度至此刚好用尽，验证前面所有本地载荷拒发确实未扣减额度。
            rest.NextSendOverride = null;
            var quotaOut = await qq.SendAsync(baseReply);
            Assert.Equal(SendStatusType.Rejected, quotaOut.Status);
            Assert.Contains("过期或额度不足", quotaOut.Reason);
            Assert.DoesNotContain(warnings, w => w.Contains("secret-"));
        } finally {
            Environment.SetEnvironmentVariable(variable, null);
            await qq.StopAsync(default).WaitAsync(Timeout);
        }
    }

    private sealed class FakeRest : IRestClient {
        internal readonly List<(string Path, string Id, int Sequence, string Text)> Sent = [];
        internal int PostAttempts;
        internal Func<CancellationToken, Task<RestResponse>>? NextSendOverride;
        public void Dispose() { }
        public void SetHeader(string key, string? value) { }
        public void SetCancellationToken(CancellationToken token) { }
        public Task<RestResponse> SendAsync(HttpMethod method, string endpoint, CancellationToken token, string? reason, Headers? headers) =>
            Respond(endpoint switch {
                "gateway" => """{"url":"wss://dummy.invalid/"}""",
                "users/@me" => """{"id":"12345","username":"bot","bot":true}""",
                _ when endpoint.StartsWith("users/@me/guilds") => "[]",
                _ => throw new NotSupportedException(endpoint)
            });

        public Task<RestResponse> SendAsync(HttpMethod method, string endpoint, IReadOnlyDictionary<string, object> parts,
            CancellationToken token, string? reason, Headers? headers) => throw new NotSupportedException();

        public Task<RestResponse> SendAsync(HttpMethod method, string endpoint, string json, CancellationToken token,
            string? reason, Headers? headers) {
            if (method == HttpMethod.Get) return SendAsync(method, endpoint, token, reason, headers);
            if (endpoint.Contains("getAppAccessToken")) return Respond("""{"access_token":"fake","expires_in":"7200"}""");
            Interlocked.Increment(ref PostAttempts);
            if (NextSendOverride is { } custom)
                return custom(token);
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            Sent.Add((endpoint, root.GetProperty("msg_id").GetString()!, root.GetProperty("msg_seq").GetInt32(),
                root.GetProperty("content").GetString()!));
            return Respond("""{"id":"out","timestamp":"2026-12-27T00:00:00+08:00"}""");
        }

        private static Task<RestResponse> Respond(string body) =>
            RespondStatus(System.Net.HttpStatusCode.OK, body);

        internal static Task<RestResponse> RespondStatus(System.Net.HttpStatusCode status, string body) =>
            Task.FromResult((RestResponse)Activator.CreateInstance(typeof(RestResponse), BindingFlags.Instance | BindingFlags.NonPublic, null,
                [status, new Dictionary<string,string>(), new MemoryStream(Encoding.UTF8.GetBytes(body)),
                    new System.Net.Http.Headers.MediaTypeHeaderValue("application/json")], null)!);
    }

    private sealed class FakeSocket : QQBot.Net.WebSockets.IWebSocketClient {
        public readonly TaskCompletionSource Resume = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public readonly TaskCompletionSource Identify = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public event Func<byte[], int, int, Task>? BinaryMessage;
        public event Func<Exception, Task>? Closed { add { } remove { } }
        public event Func<string, Task>? TextMessage;
        public bool Disposed { get; private set; }
        public void SetHeader(string key, string value) { }
        public void SetKeepAliveInterval(TimeSpan interval) { }
        public void SetCancellationToken(CancellationToken token) { }
        public void Dispose() => Disposed = true;
        public Task ConnectAsync(string url) => Push("""{"op":10,"d":{"heartbeat_interval":45000}}""");
        public Task DisconnectAsync(int code) => Task.CompletedTask;
        public Task SendAsync(byte[] buffer, int offset, int count, bool text) {
            using var data = JsonDocument.Parse(buffer.AsMemory(offset, count));
            int op = data.RootElement.GetProperty("op").GetInt32();
            if (op == 6) Resume.TrySetResult();
            if (op == 2) Identify.TrySetResult();
            return Task.CompletedTask;
        }
        public Task Push(string raw) => TextMessage!(raw);
        public Task PushCompressed(string raw) {
            using var bytes = new MemoryStream();
            using (var zip = new ZLibStream(bytes, CompressionLevel.Fastest, leaveOpen:true))
                zip.Write(Encoding.UTF8.GetBytes(raw));
            return BinaryMessage!(bytes.ToArray(), 0, (int)bytes.Length);
        }
    }
}
