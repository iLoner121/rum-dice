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

    public string GetMsgWithoutPrefix(string msg, string prefix) {
        int index = msg.IndexOf(prefix, StringComparison.OrdinalIgnoreCase);
        return index < 0 ? string.Empty : msg[(index + prefix.Length)..].TrimStart(' ');
    }
}
