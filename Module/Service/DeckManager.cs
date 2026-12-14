using CSScriptLib;
using RumDice.Framework;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.ExceptionServices;
using System.Runtime.InteropServices.ComTypes;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;

namespace RumDice.Module {
    [RumModule]
    public class DeckManager {
        // 该实例仅用于初始化，平时会被设为null
        private Deck? deck;
        private readonly DataCenter _dataCenter;
        private readonly IRumLogger _logger;
        private readonly IMsgTool _msgTool;

        public DeckManager(
            DataCenter dataCenter,
            IRumLogger logger,
            IMsgTool msgTool) {
            _dataCenter = dataCenter;
            _logger = logger;
            _msgTool = msgTool;
        }

        // 按牌面标注的权重抽取一张牌。
        string DrawWithWeight(List<string> list) {
            List<int> weight = new();
            List<string> cards = new();
            // 识别文本中的权重项（无权重默认为1）
            string pattern = @"\((.*?)%\)";
            foreach (var s in list) {
                var match = Regex.Match(s, pattern).Groups[1].Value;
                int w;
                if (int.TryParse(match, out w)) {
                    cards.Add(s.Replace("(" + match + "%)", ""));
                    weight.Add(w);
                } else {
                    w = 1;
                    cards.Add(s);
                    weight.Add(w);
                }
            }
            // 计算总权重值
            int weightAll = 0;
            foreach (int w in weight) {
                if (w < 0) {
                    _logger.Warn("DrawCard", "权重数值出错");
                    return "";
                }
                weightAll += w;
            }
            // 求得加权随机数
            int add = 0;
            int n = new Random().Next(1, weightAll + 1);
            for (int i = 0; i < weight.Count; i++) {
                add += weight[i];
                if (n <= add) {
                    return cards[i];
                }
            }
            return null;
        }

        /// <summary>列出公开牌堆，跳过以下划线开头的牌堆。</summary>
        [ExactMatch("deck", "牌堆")]
        [KeyWordMatch("decklist", "显示牌堆", Mode = MatchMode.Contains, WholeWord = true)]
        public string DeckList(Post post) {
            if (!_dataCenter.TryReadFile<Deck>("Deck/AllDeck.json", out var d) || d is null)
                return "牌堆出错了哦！";
            string decklist = "";
            int count= 0;
            foreach(var name in d.table.Keys) {
                if (name.StartsWith("_"))
                    continue;
                decklist += name;
                decklist += "\n";
                count++;
            }
            var pl = new Dictionary<string, string>();
            pl.Add("牌堆列表", decklist);
            pl.Add("牌堆数量", ""+count);
            return _msgTool.GenerateMsg("RumDice.Module.IDeckManager.DeckList", pl);
        }

        /// <summary>解析抽卡命令，生成交给内置服务展开的表达式。</summary>
        [CommandMatch("draw", AllowBare = true)]
        public string DrawCard(Post post) {
            var msg = _msgTool.GetTextMsg(post);
            var deckname = _msgTool.GetMsgWithoutPrefix(msg, "draw");
            bool isRepeat = false;
            if(deckname.StartsWith('%')) {
                isRepeat = true;
                deckname = deckname.Substring(1);
            }
            // 查找是否有该牌堆
            if (!_dataCenter.TryReadFile<Deck>("Deck/AllDeck.json", out var d) || d is null)
                return "牌堆出错了哦！";
            if(!d.table.ContainsKey(deckname)) {
                return "没有这个名字的牌堆哦";
            }
            // 将回复字符串的结果替换为内置服务
            string res = "{" + (isRepeat ? "%draw:" : "draw:") + deckname + "}";
            return _msgTool.GenerateMsg("RumDice.Module.IDeckManager.DrawCard", new List<string> { res });
        }

        /// <summary>按表达式中的牌堆名抽牌，返回牌面文本。</summary>
        [InnerService("draw:")]
        public string DrawCard(string command) {
            if (!_dataCenter.TryReadFile<Deck>("Deck/AllDeck.json", out var d) || d is null)
                return "";
            var deckname = _msgTool.GetMsgWithoutPrefix(command, "draw:");

            // 寻找匹配牌组
            foreach (var t in d.table) {
                string key = t.Key;
                if (key.StartsWith("_")&&!deckname.StartsWith('_'))
                    key = key.Substring(1);

                if (key.Equals(deckname)) {
                    return DrawWithWeight(t.Value);
                }
            }

            return "";
        }


        /// <summary>启动时将各牌堆合并到汇总牌堆，同名牌堆去重。</summary>
        [EventListener(AllType.Start)]
        public void Initialize() {
            // 牌堆地址默认值
            const string allDeckPath = "Deck/AllDeck.json";

            if (!_dataCenter.TryReadFile<Deck>(allDeckPath, out var aggregate) || aggregate is null)
                return;
            deck = aggregate;

            // 添加初始牌堆
            if (deck.table.Count == 0) {
                deck.table.Add("朗姆骰", new List<string> {
                    "赛高！",
                    "崭新营业！",
                    "肝到通宵！",
                    "肝到通宵！",
                    "肝到通宵！",
                    "肝到通宵！",
                    "肝到通宵！！！",
                });
            }
            // 设置remark
            deck.remark = (deck.remark == null||deck.remark==string.Empty) ? "汇总牌堆" : deck.remark;
            // 用本地其他牌堆的内容填补汇总牌堆
            var otherDeck = _dataCenter.ReadFilesByType<Deck>();
            foreach(var item in otherDeck) {
                foreach (var sd in item.table) {
                    // 如果有相同的牌堆名称，则将内容不保留重复项地合并
                    if (deck.table.ContainsKey(sd.Key)) {
                        deck.table[sd.Key] = deck.table[sd.Key].Union(sd.Value).ToList<string>();
                    } else {
                        deck.table.Add(sd.Key, sd.Value);
                    }
                }
            }

            deck = null;
        }

        /// <summary>将同名牌堆合并去重，其余牌堆直接加入。</summary>
        public void MergeDeck(object obj) {
            if (obj is not Dictionary<string,List<string>> d)
                return;
            foreach (var item in d) {
                // 如果有相同的牌堆名称，则将内容不保留重复项地合并
                if (deck.table.ContainsKey(item.Key)) {
                    deck.table[item.Key] = deck.table[item.Key].Union(item.Value).ToList<string>();
                } else {
                    deck.table.Add(item.Key, item.Value);
                }
            }
        }
    }
}
