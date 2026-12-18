using RumDice.Framework;

namespace RumDice.Test {
    public class Tester {
        Action<Post>? _handlePrivateMessage;
        Action<Post>? _handleGroupMessage;

        public void SetHandlePrivateMessage(Action<Post> handlePrivateMessage) {
            _handlePrivateMessage = handlePrivateMessage;
        }
        public void SetHandleGroupMessage(Action<Post> handleGroupMessage) {
            _handleGroupMessage = handleGroupMessage;
        }

        public async ValueTask RunTest() {
            ArgumentNullException.ThrowIfNull(_handleGroupMessage);
            void SendGroup(string text) => _handleGroupMessage(new Message(
                new Connection("qq", Platform.QQ, "1"), DateTimeOffset.UtcNow, Guid.NewGuid().ToString(),
                new Sender("2", "tester"), ScopeChain.Single(new Scope(ScopeType.Group, "1")), text, "group", "1"));

            SendGroup("decklist 显示牌堆");
            SendGroup(".CharacterList");
            for (int i = 0; i < 100; i++) {
                SendGroup(Random.Shared.Next(1, 6) switch {
                    1 => "Echo echo测试信息" + i,
                    2 => ".prefixt 测试" + i,
                    3 => ".prefixtest 测试" + i,
                    4 => "replytest test" + i,
                    _ => "replytest"
                });
            }
            SendGroup("丝莉洛德.CharacterChange");
            SendGroup("故障机器人.CharacterChange");
            SendGroup(".draw 蛞蝓猫的道具");
            await Task.Delay(100000);
        }
    }
}
