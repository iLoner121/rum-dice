using System.Reflection;
using System.Text.Json;
using EleCho.GoCqHttpSdk;
using EleCho.GoCqHttpSdk.Message;
using EleCho.GoCqHttpSdk.Post;
using Kook;
using RumDice.Core;
using RumDice.Framework;
using Xunit;

namespace RumDice.Tests;

public sealed class MessageModelAndConversionTests {
    private static readonly DateTimeOffset Instant = DateTimeOffset.FromUnixTimeSeconds(1700000000);
    private static readonly Guid Source = Guid.Parse("fbc73817-b391-4582-927d-2ea1ce0d02e5");
    private static readonly Guid Previous = Guid.Parse("bb340911-650e-4176-b99b-8cdd564ea235");
    private readonly List<string> _warnings = [];
    private readonly IRumLogger _logger;

    public MessageModelAndConversionTests() {
        _logger = InterfaceStub.Create<IRumLogger>((method, args) => {
            if (method.Name != "Warn")
                throw new InvalidOperationException(method.Name);
            _warnings.Add((string)args![1]!);
            return null;
        });
    }

    private static T RoundTrip<T>(T value) => JsonSerializer.Deserialize<T>(JsonSerializer.Serialize(value))!;

    [Theory]
    [InlineData("184467440737095516150000")]
    [InlineData("openid:Ab_C-/x")]
    [InlineData("000042")]
    public void RawIdsRemainLosslessAndContextQualifiesLocalValues(string id) {
        var account = new Connection("bot", Platform.QQ, id);
        var channel = new Scope(ScopeType.Channel, id);
        var sender = new Sender(id, "Alice");
        var target = new Target(Platform.Kook, "kook", "channel", id);
        Assert.Equal(account, RoundTrip(account));
        Assert.Equal(channel, RoundTrip(channel));
        Assert.Equal(sender, RoundTrip(sender));
        Assert.Equal(target, RoundTrip(target));
        Assert.Equal(id, RoundTrip(new MessageReference(id)).Id);
        Assert.NotEqual(channel, new Scope(ScopeType.Group, id));
        Assert.NotEqual((Platform.QQ, channel), (Platform.Kook, channel));
        Assert.NotEqual(account, new Connection("bot", Platform.Kook, id));
    }

    [Fact]
    public void ScopeLookupIsNearestFirstAndInvalidValuesAreRejected() {
        var inner = new Scope(ScopeType.Thread, "A");
        var outer = new Scope(ScopeType.Thread, "B");
        var guild = new Scope(ScopeType.Guild, "3");
        var chain = ScopeChain.Create(inner, outer, guild);
        Assert.Equal(inner, chain.Current);
        Assert.Equal(guild, chain.Root);
        Assert.Equal(inner, chain.Find(ScopeType.Thread));
        Assert.Null(chain.Find(ScopeType.Category));
        Assert.Equal(new[] { inner, outer, guild }, chain.ToArray());
        Assert.Equal(chain, ScopeChain.Create(inner, outer, guild));
        Assert.Throws<ArgumentException>(() => ScopeChain.Single(default));
        Assert.Throws<ArgumentException>(() => ScopeChain.Create());
        Assert.Throws<InvalidOperationException>(() => default(ScopeChain).Current);
        Assert.Throws<ArgumentException>(() => new Scope(ScopeType.Group, " "));
        Assert.Throws<ArgumentOutOfRangeException>(() => new Scope(ScopeType.None, "1"));
        Assert.Throws<ArgumentOutOfRangeException>(() => new Connection("a", Platform.None, "1"));
        Assert.Throws<ArgumentException>(() => new Connection("a", Platform.QQ, ""));
        var source = TestMessages.Group();
        Assert.Throws<ArgumentException>(() => new Message(source.Connection, Instant, "1", source.Sender,
            ScopeChain.Single(guild), "hi", "guild", "3"));
    }

    [Fact]
    public void FeaturesAreIndependentAcrossSegments() {
        var post = TestMessages.Group();
        Assert.Null(post.GetFeature<Sender>());
        post.SetFeature(post.Sender);
        Assert.True(post.TryGetFeature<Sender>(out var quote));
        var reply = TestMessages.ToGroup("one(split)two");
        reply.SetFeature(quote);
        using var f = new RoutingFixture();
        var parts = f.Processor.Split(reply.Text!, reply);
        parts[0].SetFeature(new Sender("2", "other"));
        Assert.Same(quote, parts[1].GetFeature<Sender>());
        Assert.Same(quote, reply.GetFeature<Sender>());
        Assert.NotSame(quote, parts[0].GetFeature<Sender>());
    }

    [Theory]
    [InlineData(0)]
    [InlineData(8)]
    [InlineData(-5)]
    public void TimestampPreservesUtcTicksSerializationAndOrder(int offset) {
        var source = TestMessages.Group();
        var instant = Instant.AddTicks(123);
        var local = instant.ToOffset(TimeSpan.FromHours(offset));
        var message = new Message(source.Connection, local, "id", source.Sender, source.ScopeChain, "hi", "group", "42");
        Assert.Equal(TimeSpan.Zero, message.Timestamp.Offset);
        Assert.Equal(instant, RoundTrip(message.Timestamp));
        Assert.True(message.Timestamp > Instant);
    }

    [Fact]
    public void QQInboundTimestampsPreserveTheSameInstant() {
        var context = Context<CqPrivateMessagePostContext>();
        context.UserId = 7;
        context.MessageId = 8;
        context.Sender = Sdk<CqMessageSender>();
        context.Message = new CqMessage("hello");
        foreach (var time in new[] { Instant.DateTime, Instant.UtcDateTime, Instant.LocalDateTime }) {
            context.Time = time;
            var message = ConvertQQ(context);
            Assert.Equal(TimeSpan.Zero, message.Timestamp.Offset);
            Assert.Equal(1700000000000, message.Timestamp.ToUnixTimeMilliseconds());
        }
    }

    // SDK 仅提供内部构造器。用真实上下文填入与反序列化后相同的属性，不创建会话。
    private static T Sdk<T>() where T : class => (T)Activator.CreateInstance(typeof(T), nonPublic: true)!;

    private static T Context<T>() where T : CqPostContext {
        var context = Sdk<T>();
        context.SelfId = 100;
        context.Time = Instant.DateTime;
        return context;
    }

    private Message ConvertQQ(CqPostContext context) {
        var received = new List<Post>();
        QQClientConnector.ReceivePost(context, "qq2", _logger, received.Add);
        Assert.Empty(_warnings);
        var item = Assert.IsType<Message>(Assert.Single(received));
        Assert.Equal(Instant, item.Timestamp);
        Assert.Equal(new Connection("qq2", Platform.QQ, "100"), item.Connection);
        return item;
    }

    [Fact]
    public void QQMessagesKeepSenderTextAndReferencesInBothDirections() {
        var group = Context<CqGroupMessagePostContext>();
        group.GroupId = 42;
        group.UserId = 7;
        group.MessageId = -12;
        group.Sender = Sdk<CqGroupMessageSender>();
        typeof(CqGroupMessageSender)
            .GetField("<Card>k__BackingField", BindingFlags.Instance | BindingFlags.NonPublic)!
            .SetValue(group.Sender, "card");
        group.Message = new CqMessage { new CqReplyMsg(9), new CqTextMsg("hello") };
        group.RawMessage = "[CQ:reply,id=9]hello";
        var post = ConvertQQ(group);
        Assert.Equal(new Sender("7", "card"), post.Sender);
        Assert.Equal("-12", post.Id);
        Assert.Equal("hello", post.Text);
        Assert.Equal(group.RawMessage, post.RawText);
        Assert.Equal("9", post.ReplyTo?.Id);
        Assert.Equal(new Target(Platform.QQ, "qq2", "group", "42"), post.Target);
        using var f = new RoutingFixture();
        var reply = new Reply { Text = "one(split)two", Target = post.Target, ReplyToId = post.Id };
        var segments = f.Processor.Split(reply.Text!, reply);
        var (address, first) = QQClientConnector.BuildMessage(segments[0]);
        Assert.Equal(42, address);
        Assert.Equal(-12, Assert.IsType<CqReplyMsg>(first[0]).Id);
        Assert.Equal("one", Assert.IsType<CqTextMsg>(first[1]).Text);
        Assert.IsType<CqTextMsg>(Assert.Single(QQClientConnector.BuildMessage(segments[1]).Message));

        var direct = Context<CqPrivateMessagePostContext>();
        direct.UserId = 7;
        direct.MessageId = 12;
        direct.Sender = Sdk<CqMessageSender>();
        direct.Message = new CqMessage("hi");
        var dm = ConvertQQ(direct);
        Assert.Equal(new Target(Platform.QQ, "qq2", "private", "7"), dm.Target);
        Assert.Null(dm.ReplyTo);
        Assert.Throws<ArgumentException>(() => QQClientConnector.BuildMessage(reply with { ReplyToId = "0" }));
        Assert.Throws<ArgumentException>(() => QQClientConnector.BuildMessage(reply with { ReplyToId = "0001" }));
        Assert.Throws<ArgumentException>(() => QQClientConnector.BuildMessage(reply with {
            Target = new Target(Platform.Kook, "kook", "channel", "7")
        }));
    }

    private static IUserMessage KookMessage(Guid id, bool quote = true) =>
        InterfaceStub.Create<IUserMessage>((method, _) => method.Name switch {
            "get_Id" => id,
            "get_Content" => "raw",
            "get_CleanContent" => "clean",
            "get_Timestamp" => Instant.ToOffset(TimeSpan.FromHours(8)),
            "get_Quote" => quote ? new Quote(Previous) : null,
            _ => throw new InvalidOperationException(method.Name)
        });

    private static IGuildUser Author(string? nickname = null) =>
        InterfaceStub.Create<IGuildUser>((method, _) => method.Name switch {
            "get_Id" => ulong.MaxValue,
            "get_IsBot" => false,
            "get_Nickname" => nickname,
            "get_Username" => "username",
            _ => throw new InvalidOperationException(method.Name)
        });

    private static ITextChannel Channel(ulong? category = null) =>
        InterfaceStub.Create<ITextChannel>((method, _) => method.Name switch {
            "get_Id" => ulong.MaxValue - 1,
            "get_GuildId" => 42UL,
            "get_CategoryId" => category,
            _ => throw new InvalidOperationException(method.Name)
        });

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void KookChannelPreservesHierarchyAndQuotesOnlyFirstSegment(bool grouped) {
        Assert.True(KookClientConnector.TryConvert(KookMessage(Source), Author("nick"), Channel(grouped ? 7UL : null),
            99, "kook2", _logger, out var post), string.Join(", ", _warnings));
        var group = Assert.IsType<Message>(post);
        Assert.Equal("99", group.Connection.AccountId);
        Assert.Equal(Source.ToString(), group.Id);
        Assert.Equal(ulong.MaxValue.ToString(), group.Sender.Id);
        Assert.Equal("nick", group.Sender.Name);
        Assert.Equal("clean", group.Text);
        Assert.Equal("raw", group.RawText);
        Assert.Equal(Instant, group.Timestamp);
        Assert.Equal(TimeSpan.Zero, group.Timestamp.Offset);
        Assert.Equal(Previous.ToString(), group.ReplyTo?.Id);
        Assert.Equal(new Scope(ScopeType.Channel, (ulong.MaxValue - 1).ToString()), group.ScopeChain.Current);
        Assert.Equal(new Scope(ScopeType.Guild, "42"), group.ScopeChain.Root);
        Assert.Equal(grouped ? 3 : 2, group.ScopeChain.Count);
        Assert.Equal(grouped ? new Scope(ScopeType.Category, "7") : null, group.ScopeChain.Find(ScopeType.Category));
        Assert.Equal(new Target(Platform.Kook, "kook2", "channel", (ulong.MaxValue - 1).ToString()), group.Target);
        using var f = new RoutingFixture();
        var parts = f.Processor.Split("one(split)two", new Reply { Text = "one(split)two", Target = group.Target, ReplyToId = group.Id });
        Assert.Equal(Source, KookClientConnector.BuildQuote(parts[0])?.QuotedMessageId);
        Assert.Null(KookClientConnector.BuildQuote(parts[1]));
        Assert.Empty(_warnings);
    }

    [Fact]
    public void KookPrivateReplyUsesChatCodeWhileScopeUsesAuthor() {
        var chat = Guid.Parse("d791660b-b14b-4f56-bfd9-48c696db892a");
        var dm = InterfaceStub.Create<IDMChannel>((method, _) =>
            method.Name == "get_ChatCode" ? chat : throw new InvalidOperationException(method.Name));
        var received = new List<Post>();
        KookClientConnector.ReceiveMessage(KookMessage(Source, false), Author(), dm, 99, "kook2",
            _logger, received.Add);
        Assert.Empty(_warnings);
        var post = Assert.IsType<Message>(Assert.Single(received));
        Assert.Equal("username", post.Sender.Name);
        Assert.Null(post.ReplyTo);
        Assert.Equal(new Scope(ScopeType.Direct, ulong.MaxValue.ToString()), Assert.Single(post.ScopeChain));
        Assert.Equal(new Target(Platform.Kook, "kook2", "dm-chat", chat.ToString()), post.Target);
        Assert.Equal(Source, KookClientConnector.BuildQuote(new Reply { Text = "ok", Target = post.Target, ReplyToId = post.Id })?.QuotedMessageId);
    }

    [Fact]
    public void InvalidContextsWarnAndNeverReachReceiver() {
        int calls = 0;
        void Receive(Post post) => calls++;
        var qq = Context<CqPrivateMessagePostContext>();
        qq.UserId = 8;
        qq.MessageId = 9;
        qq.Message = new CqMessage("hi");
        qq.Sender = null!;
        QQClientConnector.ReceivePost(qq, "qq", _logger, Receive);
        Assert.Contains("QQ CqPrivateMessagePostContext", Assert.Single(_warnings));
        var message = KookMessage(Source);
        var author = Author();
        var channel = Channel();
        var broken = InterfaceStub.Create<IUserMessage>((_, _) => throw new IOException("broken"));
        KookClientConnector.ReceiveMessage(message, author, channel, null, "k", _logger, Receive);
        KookClientConnector.ReceiveMessage(message, null, channel, 1, "k", _logger, Receive);
        KookClientConnector.ReceiveMessage(KookMessage(Guid.Empty), author, channel, 1, "k", _logger, Receive);
        KookClientConnector.ReceiveMessage(message, author, null, 1, "k", _logger, Receive);
        KookClientConnector.ReceiveMessage(broken, author, channel, 1, "k", _logger, Receive);
        Assert.Equal(0, calls);
        Assert.Equal(6, _warnings.Count);
        Assert.All(_warnings.Skip(1), warning => Assert.Contains("KOOK", warning));
    }
}
