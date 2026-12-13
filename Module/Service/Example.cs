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

        /// <summary>
        /// 实例服务Echo
        /// </summary>
        /// <param name="post">必须声明为Post类型的参数</param>
        /// <returns>可以返回void, string, Send, List\<Send\>作为发信内容</returns>
        [CommandMatch("echo", AllowBare = true)]
        public Send TestEcho(Post post) {
            // 用显式将post转换为各种Message格式（详见文档内的各种内置格式的说明）
            var baseMessage = (BaseMsg)post;

            // 利用注入的 IMsgTool 处理信息
            string echo = _msgTool.GetMsgWithoutPrefix(post, "echo");

            /*
             *使用MessageTool的GenerateMessage方法生成消息
             *这种方式可以让你能够便捷的在json文件中自定义回复语句的内容
             *当然你也可以绕过这一步，直接返回自己想要的字符串
             *但是我十分建议你用我提供这个方法
            */
            echo = _msgTool.GenerateMsg("RumDice.Module.IExample.TestEcho", new List<string> { echo });


            // 通过构造函数注入的 DataCenter 与 RuntimeEnv 读取配置和资源
            var returnWords = _dataCenter.ReadFile<ReturnWordTable>("System/Text/ReturnWordTable.json")!;
            returnWords = _dataCenter.ReadFile<ReturnWordTable>(_env.Setting.FileConfig.ReturnWordTable)!;


            // 通过构造函数注入的 IRumLogger 记录日志
            string word = returnWords.table["RumDice.Module.IExample.TestEcho"]["default"];
            _logger.Debug("echo", $"echo测试程序默认的返回词是：{word}");

            // MessageTool可以根据post的类型自动制作相应的回复包（群聊/私聊）
            Send send = _msgTool.MakeSend(echo, post);

            // 返回消息
            return send;
        }

        [KeyWordMatch(".prefixt", Mode = MatchMode.Prefix)]
        public void TestKeyWord1(Post post) {
            Console.WriteLine("testkeyword1已被触发");
        }

        [KeyWordMatch(".prefixtest", Mode = MatchMode.Prefix)]
        [Priority(1)]
        public Send TestKeyWord2(Post post) {
            var msg = _msgTool.GenerateMsg("RumDice.Module.IExample.TestKeyWord2", new List<string> { "TestKeyWord2的参数" });
            var send = _msgTool.MakeSend(msg, post);
            return send;
        }

        [ExactMatch("replytest")]
        public List<Send> TestKeyWord3(Post post) {
            //Send send = new Send();
            // send.GroupID=11111111111;
            var msg = _msgTool.GenerateMsg("RumDice.Module.IExample.TestKeyWord2", new List<string> { "TestKeyWord3的参数" });
            var sends = _msgTool.MakeSend(new List<string> { msg }, post);
            return sends;
        }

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

        [InnerService("echotest")]
        public string EchoTest(string s) {
            return "很高兴程序运行一切正常";
        }
    }
}
