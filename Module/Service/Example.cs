using RumDice.Framework;
using System;

namespace RumDice.Module {
    [RumModule]
    public class Example {
        private readonly DataCenter _dataCenter;
        private readonly RuntimeEnv _env;
        private readonly IRumLogger _logger;
        private readonly IMsgTool _msgTool;

        public Example(
            DataCenter dataCenter,
            RuntimeEnv env,
            IRumLogger logger,
            IMsgTool msgTool) {
            _dataCenter = dataCenter;
            _env = env;
            _logger = logger;
            _msgTool = msgTool;
        }

        /// <summary>提取 echo 命令后的文本，按模板生成回复。</summary>
        [CommandMatch("echo", AllowBare = true)]
        public Reply TestEcho(Message message) {
            string echo = _msgTool.GetMsgWithoutPrefix(message.Text, "echo");

            // 回复内容由词条模板配置，也可以直接返回文本。
            echo = _msgTool.GenerateMsg("RumDice.Module.IExample.TestEcho", new List<string> { echo });

            // 分别示范固定路径和配置路径两种读取方式。
            var returnWords = _dataCenter.ReadFile<ReturnWordTable>("System/Text/ReturnWordTable.json")!;
            returnWords = _dataCenter.ReadFile<ReturnWordTable>(_env.Setting.FileConfig.ReturnWordTable)!;

            string word = returnWords.table["RumDice.Module.IExample.TestEcho"]["default"];
            _logger.Debug("echo", $"echo测试程序默认的返回词是：{word}");

            return new Reply { Text = echo };
        }

        /// <summary>前缀命中后仅输出到控制台。</summary>
        [KeyWordMatch(".prefixt", Mode = MatchMode.Prefix)]
        public void TestKeyWord1() {
            Console.WriteLine("testkeyword1已被触发");
        }

        /// <summary>用更高优先级处理与短前缀重叠的消息。</summary>
        [KeyWordMatch(".prefixtest", Mode = MatchMode.Prefix)]
        [Priority(1)]
        public Reply TestKeyWord2() {
            var msg = _msgTool.GenerateMsg("RumDice.Module.IExample.TestKeyWord2", new List<string> { "TestKeyWord2的参数" });
            return new Reply { Text = msg };
        }

        /// <summary>演示通过列表返回一批回复。</summary>
        [ExactMatch("replytest")]
        public List<Reply> TestKeyWord3() {
            var msg = _msgTool.GenerateMsg("RumDice.Module.IExample.TestKeyWord2", new List<string> { "TestKeyWord3的参数" });
            return [new Reply { Text = msg }];
        }

        /// <summary>仅在群聊中响应两种标点写法。</summary>
        [ChatScope(ChatScope.Group)]
        [ExactMatch("德洛莉丝!", "德洛莉丝！")]
        public string TestDolores() {
            return Random.Shared.Next(10) % 4 == 0 ? "喵~" : "你好！";
        }

        /// <summary>将模板中的 {echotest} 替换为测试文本。</summary>
        [Inline("echotest")]
        public string EchoTest() {
            return "很高兴程序运行一切正常";
        }
    }
}
