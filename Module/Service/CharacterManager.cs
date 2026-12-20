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
    [ChatScope(ChatScope.Group)]
    public class CharacterManager {

        private string moduleName = "CharacterManager";
        private Character? character;
        private CharacterList? characterList;
        private string local = "RumDice.Module.ICharacterManager.{0}";

        private readonly DataCenter _dataCenter;
        private readonly IRumLogger _logger;
        private readonly IMsgTool _msgTool;
        private readonly RuntimeEnv _env;
        private readonly ReturnWordStore _returnWordStore;

        public CharacterManager(
            DataCenter dataCenter,
            IRumLogger logger,
            IMsgTool msgTool,
            RuntimeEnv env,
            ReturnWordStore returnWordStore) {
            _dataCenter = dataCenter;
            _logger = logger;
            _msgTool = msgTool;
            _env = env;
            _returnWordStore = returnWordStore;
        }

        /// <summary>列出当前可用角色。</summary>
        [ExactMatch(".CharacterList")]
        public string ShowCharacterList(Message message) {
            if (!_dataCenter.TryReadFile<CharacterList>("Character/CharacterList.json", out var c) || c is null)
                return "角色列表出错了！";
            string res = "";
            int cnt = 0;
            foreach (string name in c.table.Keys) {
                if (cnt != 0)
                    res += "\n";
                cnt += 1;
                res += cnt.ToString() + " " + name;
            }
            return _msgTool.GenerateMsg(string.Format(local, "ShowCharacterList"), new List<string> { res });
        }

        /// <summary>按命令前的角色名切换回复词条。</summary>
        [KeyWordMatch(".CharacterChange", Mode = MatchMode.Suffix)]
        public string CharacterChange(Message message) {
            ReturnWordTable newRes = new ReturnWordTable();
            const string characterListPath = "Character/CharacterList.json";

            string name = "";
            foreach (char i in message.Text) {
                if (i == '.')
                    break;
                name += i;
            }
            if (_dataCenter.TryReadFile<CharacterList>(characterListPath, out var loadedList) && loadedList is not null) {
                characterList = loadedList;
            } else {
                _logger.Debug(this.moduleName, "角色表异常");
                return "切换失败";
            }
            if (characterList.table.ContainsKey(name)) {
                character = characterList.table[name];
            } else {
                return "不存在此角色";
            }
            foreach (var i in character.table) {
                Dictionary<string, string> dic = new Dictionary<string, string>();
                dic.Add("default", i.Value);
                newRes.table.Add(i.Key, dic);
            }
            _returnWordStore.ReLoadRes(newRes, moduleName);
            character = null;
            characterList = null;
            return _msgTool.GenerateMsg(string.Format(local, "CharacterChange"), new List<string>());
        }

        /// <summary>启动时汇总角色配置并加载默认角色的回复。</summary>
        [EventListener(EventType.Start)]
        public void Initialize() {
            const string characterListPath = "Character/CharacterList.json";
            string? KtoV = "";

            if (!_dataCenter.TryReadFile<CharacterList>(characterListPath, out var aggregate) || aggregate is null)
                return;
            characterList = aggregate;
            var otherCharacter = _dataCenter.ReadFilesByType<Character>();
            foreach (var item in otherCharacter) {
                character = item;
                if (!characterList.table.ContainsKey(character.name)) {
                    characterList.table.Add(character.name, new Character());
                    characterList.table[character.name].name = character.name;
                }
                // 同一角色的同名回复以后读到的内容为准。
                foreach (var j in character.table) {
                    if (_returnWordStore.TryResolveCommandKey(j.Key, out var resolvedKey)) {
                        KtoV = resolvedKey;
                    } else {
                        KtoV = j.Key;
                    }
                    characterList.table[character.name].table[KtoV] = j.Value;
                }
            }

            //todo: 自定义启动角色
            if (characterList.table.ContainsKey("德洛莉丝") &&
                _dataCenter.TryReadFile<ReturnWordTable>(_env.Setting.FileConfig.ReturnWordTable, out var replies) &&
                replies is not null) {
                character = characterList.table["德洛莉丝"];
                ReturnWordTable iniRes = new ReturnWordTable();
                foreach (var i in character.table) {
                    Dictionary<string, string> dic = new Dictionary<string, string>();
                    dic.Add("default", i.Value);
                    iniRes.table.Add(i.Key, dic);
                }
                _returnWordStore.ReLoadRes(iniRes, moduleName);
            }

            character = null;
            characterList = null;
        }
    }
}
