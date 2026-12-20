using RumDice.Framework;

namespace RumDice.Tests;

internal static class TestMessages {
    public static Message Group(string text = "", string connection = "qq") =>
        new(new Connection(connection, Platform.QQ, "100"), DateTimeOffset.UnixEpoch,
            "-12", new Sender("7", "name"), ScopeChain.Single(new Scope(ScopeType.Group, "42")), text, "group", "42");

    public static Message Direct(string text = "") =>
        new(new Connection("qq", Platform.QQ, "100"), DateTimeOffset.UnixEpoch,
            "12", new Sender("7", "name"), ScopeChain.Single(new Scope(ScopeType.Direct, "7")), text, "private", "7");

    public static Reply ToGroup(string text, string connection = "qq") =>
        new() { Target = new Target(Platform.QQ, connection, "group", "42"), Text = text };
}
