using RumDice.Framework;
using System;

namespace RumDice.Module {
    [RumModule]
    public class Example {
        [CommandMatch("echo", AllowBare = true)]
        [ReplyText("你刚才发出的语句是：{text}", "text")]
        public ReplyData TestEcho(Message message, Context context) {
            int start = context.Match?.ArgumentStart ?? throw new InvalidOperationException("缺少命令命中位置");
            return ReplyData.From(("text", message.Text[start..].TrimStart(' ')));
        }

        [Inline("player")]
        public string Player(Message message) => message.Sender.Name;

        /// <summary>前缀命中后仅输出到控制台。</summary>
        [KeyWordMatch(".prefixt", Mode = MatchMode.Prefix)]
        public void TestKeyWord1() {
            Console.WriteLine("testkeyword1已被触发");
        }

        /// <summary>用更高优先级处理与短前缀重叠的消息。</summary>
        [KeyWordMatch(".prefixtest", Mode = MatchMode.Prefix)]
        [Priority(1)]
        [ReplyText("{result}", "result")]
        public ReplyData TestKeyWord2() => ReplyData.From("TestKeyWord2的参数");

        /// <summary>演示通过列表返回一批回复。</summary>
        [ExactMatch("replytest")]
        [ReplyText("{result}", "result")]
        public List<Reply> TestKeyWord3() => [new(ReplyData.From("TestKeyWord3的参数"))];

        /// <summary>仅在群聊中响应两种标点写法。</summary>
        [ChatScope(ChatScope.Group)]
        [ExactMatch("问候测试!", "问候测试！")]
        public string Greet() => "你好！";

        /// <summary>将模板中的 {echotest} 替换为测试文本。</summary>
        [Inline("echotest")]
        public string EchoTest() {
            return "很高兴程序运行一切正常";
        }
    }
}
