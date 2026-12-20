namespace RumDice.Framework;

public interface IMsgTool {
    string GetMsgWithoutPrefix(string msg, string prefix);
    string GenerateMsg(string fullname, List<string> paramList, string returnWordName = "default");
    string GenerateMsg(string fullname, Dictionary<string, string> paramList, string returnWordName = "default");
}
