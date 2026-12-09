namespace RumDice.Framework;

public class MsgTool : IMsgTool {
    private readonly ReturnWordStore _returnWordStore;
    private readonly IRumLogger _logger;

    public MsgTool(ReturnWordStore returnWordStore, IRumLogger logger) {
        ArgumentNullException.ThrowIfNull(returnWordStore);
        ArgumentNullException.ThrowIfNull(logger);
        _returnWordStore = returnWordStore;
        _logger = logger;
    }

    public string GenerateMsg(string fullname, List<string> paramList, string returnWordName = "default") {
        var returnWord = _returnWordStore.GetTemplate(fullname, returnWordName);

        if (returnWord == null) {
            _logger.Warn("MsgTool", "未找到回复词");
            returnWord = "{0}";
        }
        for (int i = 0; i < paramList.Count; i++) {
            string temp = "{" + i + "}";
            if (returnWord.Contains(temp)) {
                _logger.Debug("MessageTool", $"在回复语句中识别到参数{temp}，将替换为\"{paramList[i]}\"");
                returnWord = returnWord.Replace(temp, paramList[i]);
            }
        }
        _logger.Debug("MessageTool", "回复语句已生成");
        return returnWord;
    }

    public string GenerateMsg(string fullname, Dictionary<string, string> paramList, string returnWordName = "default") {
        var returnWord = _returnWordStore.GetTemplate(fullname, returnWordName);

        if (returnWord == null) {
            _logger.Warn("MsgTool", "未找到回复词");
            returnWord = "{0}";
        }
        foreach (var r in paramList) {
            string temp = "{" + r.Key + "}";
            if (returnWord.Contains(temp)) {
                _logger.Debug("MessageTool", $"在回复语句中识别到参数{temp}，将替换为\"{r.Value}\"");
                returnWord = returnWord.Replace(temp, r.Value);
            }
        }
        _logger.Debug("MessageTool", "回复语句已生成");
        return returnWord;
    }

    public MsgType GetMsgType(Post post) => MsgHelper.GetMsgType(post);

    public string GetMsgWithoutPrefix(Post post, string prefix) => MsgHelper.GetMsgWithoutPrefix(post, prefix);

    public string GetMsgWithoutPrefix(string msg, string prefix) => MsgHelper.GetMsgWithoutPrefix(msg, prefix);

    public string GetTextMsg(Post post) => MsgHelper.GetTextMsg(post);

    public Send MakeSend(string msg, Post post, KookMsgType type = KookMsgType.Code) => MsgHelper.MakeSend(msg, post, type);

    public List<Send> MakeSend(List<string> msgs, Post post, KookMsgType type = KookMsgType.Code) => MsgHelper.MakeSend(msgs, post, type);

    public List<Send> MakeSend(List<string> msgs, Send send) => MsgHelper.MakeSend(msgs, send);

    public Send MakeSend(string msg, Send send) => MsgHelper.MakeSend(msg, send);

    public Send SetBotType(Post post, Send send) => MsgHelper.SetBotType(post, send);

    public Send SetBotType(Send oldSend, Send send) => MsgHelper.SetBotType(oldSend, send);
}
