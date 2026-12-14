using RumDice.Framework;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http.Headers;
using System.Text;
using System.Threading.Tasks;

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
        /// <param name="post">触发命令的消息，也可直接声明为 BaseMsg。</param>
        [CommandMatch("echo", AllowBare = true)]
        public Send TestEcho(Post post) {
            // 命令由消息触发，传入的 Post 一定是 BaseMsg。
            var baseMessage = (BaseMsg)post;

            string echo = _msgTool.GetMsgWithoutPrefix(post, "echo");

            // 回复内容由词条模板配置，也可以直接返回文本。
            echo = _msgTool.GenerateMsg("RumDice.Module.IExample.TestEcho", new List<string> { echo });

            // 分别示范固定路径和配置路径两种读取方式。
            var returnWords = _dataCenter.ReadFile<ReturnWordTable>("System/Text/ReturnWordTable.json")!;
            returnWords = _dataCenter.ReadFile<ReturnWordTable>(_env.Setting.FileConfig.ReturnWordTable)!;

            string word = returnWords.table["RumDice.Module.IExample.TestEcho"]["default"];
            _logger.Debug("echo", $"echo测试程序默认的返回词是：{word}");

            // 根据原消息确定群聊或私聊目标。
            Send send = _msgTool.MakeSend(echo, post);

            return send;
        }

        /// <summary>前缀命中后仅输出到控制台。</summary>
        [KeyWordMatch(".prefixt", Mode = MatchMode.Prefix)]
        public void TestKeyWord1(Post post) {
            Console.WriteLine("testkeyword1已被触发");
        }

        /// <summary>用更高优先级处理与短前缀重叠的消息。</summary>
        [KeyWordMatch(".prefixtest", Mode = MatchMode.Prefix)]
        [Priority(1)]
        public Send TestKeyWord2(Post post) {
            var msg = _msgTool.GenerateMsg("RumDice.Module.IExample.TestKeyWord2", new List<string> { "TestKeyWord2的参数" });
            var send = _msgTool.MakeSend(msg, post);
            return send;
        }

        /// <summary>演示通过列表返回一批回复。</summary>
        [ExactMatch("replytest")]
        public List<Send> TestKeyWord3(Post post) {
            var msg = _msgTool.GenerateMsg("RumDice.Module.IExample.TestKeyWord2", new List<string> { "TestKeyWord3的参数" });
            var sends = _msgTool.MakeSend(new List<string> { msg }, post);
            return sends;
        }

        /// <summary>仅在群聊中响应两种标点写法。</summary>
        [ChatScope(ChatScope.Group)]
        [ExactMatch("德洛莉丝!", "德洛莉丝！")]
        public string TestDolores(Post post) {
            var num = new Random().Next(10);
            string res;
            if(num%4==0) {
                res ="喵~";
            } else {
                res = "你好！";
            }
            return res;

        }

        /// <summary>监听群消息撤回，向原群发送提示。</summary>
        [EventListener(AllType.GroupRecall)]
        public Send RecallTest(Post post) {
            var send = new Send();
            send.BotType = post.BotType;
            send.Msg = "有人撤回了信息，但是我不告诉你内容是什么";
            if(post is FriendRecallNotice a) {
                send.UserID = a.UserID;
                return send;
            } else if(post is GroupRecallNotice b ) {
                send.GroupID=b.GroupID;
                return send;
            }
            return send;
        }

        /// <summary>将模板中的 {echotest} 替换为测试文本。</summary>
        [InnerService("echotest")]
        public string EchoTest(string s) {
            return "很高兴程序运行一切正常";
        }
    }
}
