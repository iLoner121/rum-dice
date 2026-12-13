namespace RumDice.Framework;

/// <summary>
/// 纯无状态的消息解析与回信包构造静态辅助工具。
/// </summary>
public static class MsgHelper {
    internal static MsgType GetSendTarget(Send send) => send.MsgType switch {
        MsgType.Group or MsgType.Private => send.MsgType,
        _ when send.UserID != 0 => MsgType.Private,
        _ when send.GroupID != 0 => MsgType.Group,
        _ => MsgType.None
    };

    public static MsgType GetMsgType(Post post) {
        var baseMsg = (BaseMsg)post;
        return baseMsg.MsgType;
    }

    public static string GetTextMsg(Post post) {
        var baseMsg = (BaseMsg)post;
        return baseMsg.Msg;
    }

    public static string GetMsgWithoutPrefix(Post post, string prefix) {
        var baseMsg = (BaseMsg)post;
        return GetMsgWithoutPrefix(baseMsg.Msg, prefix);
    }

    public static string GetMsgWithoutPrefix(string msg, string prefix) {
        int index = msg.IndexOf(prefix, StringComparison.OrdinalIgnoreCase);
        int finalIndex = -1;
        for (int i = index + prefix.Length; i < msg.Length; i++) {
            if (msg[i] == ' ')
                continue;
            finalIndex = i;
            break;
        }
        if (finalIndex == -1)
            return "";
        return msg.Substring(finalIndex);
    }

    public static Send MakeSend(string msg, Post post, KookMsgType type = KookMsgType.Code) {
        Send send = post.BotType switch {
            BotType.QQbot => new OneBotSend(),
            BotType.KOOKbot => new KookSend(type),
            _ => new Send()
        };
        send.Msg = msg;
        send.MsgType = GetMsgType(post);
        switch (send.MsgType) {
            case MsgType.Private:
                var pm = (PrivateMsg)post;
                send.UserID = pm.UserID;
                break;
            case MsgType.Group:
                var gm = (GroupMsg)post;
                send.GroupID = gm.GroupID;
                break;
            default:
                break;
        }
        return SetBotType(post, send);
    }

    public static List<Send> MakeSend(List<string> msgs, Post post, KookMsgType type = KookMsgType.Code) {
        var res = new List<Send>(msgs.Count);
        foreach (string msg in msgs) {
            res.Add(MakeSend(msg, post, type));
        }
        return res;
    }

    public static List<Send> MakeSend(List<string> msgs, Send send) {
        var res = new List<Send>(msgs.Count);
        foreach (string msg in msgs) {
            res.Add(MakeSend(msg, send));
        }
        return res;
    }

    public static Send MakeSend(string msg, Send send) {
        var res = (Send)send.Clone();
        res.Msg = msg;
        return SetBotType(send, res);
    }

    public static Send SetBotType(Post post, Send send) {
        send.BotType = post.BotType;
        return send;
    }

    public static Send SetBotType(Send oldSend, Send send) {
        send.BotType = oldSend.BotType;
        return send;
    }
}
