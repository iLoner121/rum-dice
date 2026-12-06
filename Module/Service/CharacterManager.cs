using CSScriptLib;
using RumDice.Core;
using RumDice.Framework;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.ExceptionServices;
using System.Runtime.InteropServices.ComTypes;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;

namespace RumDice.Module{
    public class CharacterManager: ICharacterManager{

        private string moduleName = "CharacterManager";
        private Character? character;
        private CharacterList? characterList;
        private string local = "RumDice.Module.ICharacterManager.{0}";

        public string ShowCharacterList(Post post){
            if (!DataCenter.Instance!.TryReadFile<CharacterList>("\\Character\\CharacterList.json", out var c) || c is null)
                return "角色列表出错了！";
            string res = "";
            int cnt = 0;
            foreach (string name in c.table.Keys){
                if (cnt != 0)
                    res += "\n";
                cnt += 1;
                res += cnt.ToString() + " " + name;
            }
            return new MsgTool().GenerateMsg(string.Format(local, "ShowCharacterList"), new List<string>{res});
        }

        public string CharacterChange(Post post){
            IMsgTool mt = new MsgTool();
            DataCenter? dataCenter = DataCenter.Instance;
            IRumLogger rumLogger = RumLogger.Instance;
            var coreData = CoreData.Instance;
            ReturnWordTable newRes = new ReturnWordTable();
            string location = "\\Character";
            string list = "\\CharacterList.json";

            string name = "";
            foreach (char i in mt.GetTextMsg(post)){
                if (i == '.')
                    break;
                name += i;
            }
            if (dataCenter is not null && dataCenter.TryReadFile<CharacterList>(location + list, out var loadedList) && loadedList is not null) {
                characterList = loadedList;
            }
            else {
                rumLogger.Debug(this.moduleName, "角色表异常");
                return "切换失败";
            }
            if (characterList.table.ContainsKey(name)){
                character = characterList.table[name];
            }
            else{
                return "不存在此角色";
            }
            foreach (var i in character.table){
                Dictionary<string, string> dic = new Dictionary<string, string>();
                dic.Add("default", i.Value);
                newRes.table.Add(i.Key, dic);
            }
            coreData.ReLoadRes(newRes, moduleName);
            character = null;
            characterList = null;
            return mt.GenerateMsg(string.Format(local, "CharacterChange"), new List<string>());
        }

        public void Initialize(Post post){
            string location = "\\Character";
            string list = "\\CharacterList.json";
            var coreData = CoreData.Instance;
            var dataCenter = DataCenter.Instance;
            string? KtoV = "";

            if (dataCenter is null || !dataCenter.TryReadFile<CharacterList>(location + list, out var aggregate) || aggregate is null)
                return;
            characterList = aggregate;
            var otherCharacter = dataCenter.ReadFilesByType<Character>();
            foreach (var item in otherCharacter){
                character = item;
                if (!characterList.table.ContainsKey(character.name)){
                    characterList.table.Add(character.name, new Character());
                    characterList.table[character.name].name = character.name;
                }
                // 后覆盖
                foreach (var j in character.table){
                    if (coreData.KeyWordTable.ContainsKey(j.Key)){
                        KtoV = coreData.KeyWordTable[j.Key];
                    }
                    else{
                        KtoV = j.Key;
                    }
                    characterList.table[character.name].table[KtoV] = j.Value;
                }
            }

            //todo: 自定义启动角色
            if (characterList.table.ContainsKey("德洛莉丝") &&
                dataCenter.TryReadFile<ReturnWordTable>(coreData.Setting.FileConfig.ReturnWordTable, out var replies) &&
                replies is not null) {
                character = characterList.table["德洛莉丝"];
                ReturnWordTable iniRes = new ReturnWordTable();
                foreach (var i in character.table){
                    Dictionary<string, string> dic = new Dictionary<string, string>();
                    dic.Add("default", i.Value);
                    iniRes.table.Add(i.Key, dic);
                }
                coreData.ReLoadRes(iniRes, moduleName);
            }

            character = null;
            characterList = null;
        }
    }
}