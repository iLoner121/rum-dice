using EleCho.GoCqHttpSdk;
using EleCho.GoCqHttpSdk.Action;
using EleCho.GoCqHttpSdk.Message;
using RumDice.Framework;

namespace RumDice.Core {
    public sealed class QQClientConnector(RuntimeEnv env, IRumLogger logger) : IPlatformClient {
        private CqWsSession? _session;

        public BotType Platform => BotType.QQbot;
        public bool IsEnabled => env.Setting.ServerConfig.QQbot;

        public ValueTask SendAsync(Send send, CancellationToken cancellationToken = default) {
            cancellationToken.ThrowIfCancellationRequested();
            var session = _session ?? throw new InvalidOperationException("QQ 客户端尚未启动");
            if (send is OneBotSend { Action: not OneBotAction.None } operation) {
                HandleOneBotOperation(session, operation);
                logger.Info("QQClientConnector", $"已向 OneBot 平台发送控制命令：{operation.Action}");
                return ValueTask.CompletedTask;
            }

            switch (MsgHelper.GetSendTarget(send)) {
                case MsgType.Group:
                    session.SendGroupMessage(send.GroupID, new CqMessage(send.Msg));
                    break;
                case MsgType.Private:
                    session.SendPrivateMessage(send.UserID, new CqMessage(send.Msg));
                    break;
            }
            return ValueTask.CompletedTask;
        }

        private static void HandleOneBotOperation(CqWsSession session, OneBotSend operation) {
            switch (operation.Action, operation) {
                case (OneBotAction.RecallMsg, RecallMsgSend s):
                    session.RecallMessage(s.MessageID);
                    break;
                case (OneBotAction.KickGroupMember, KickGroupMemberSend s):
                    session.KickGroupMember(s.GroupID, s.UserID, s.RejectRequest);
                    break;
                case (OneBotAction.BanGroupMember, BanGroupMemberSend s):
                    session.BanGroupMember(s.GroupID, s.UserID, s.Duration);
                    break;
                case (OneBotAction.BanGroupAll, BanGroupAllSend s):
                    session.BanGroupAllMembers(s.GroupID);
                    break;
                case (OneBotAction.CancelBanGroupMember, CancelBanGroupMemberSend s):
                    session.CancelBanGroupMember(s.GroupID, s.UserID);
                    break;
                case (OneBotAction.CancelBanGroupAll, CancelBanGroupAllSend s):
                    session.CancelBanGroupAllMembers(s.GroupID);
                    break;
                case (OneBotAction.SetGroupAdmin, SetGroupAdminSend s):
                    session.SetGroupAdministrator(s.GroupID, s.UserID, s.Enable);
                    break;
                case (OneBotAction.SetGroupCard, SetGroupCardSend s):
                    session.SetGroupNickname(s.GroupID, s.UserID, s.CardName);
                    break;
                case (OneBotAction.SetGroupName, SetGroupNameSend s):
                    session.SetGroupName(s.GroupID, s.GroupName);
                    break;
                case (OneBotAction.LeaveGroup, LeaveGroupSend s):
                    session.LeaveGroup(s.GroupID);
                    break;
                case (OneBotAction.SetGroupTitle, SetGroupTitleSend s):
                    session.SetGroupSpecialTitle(s.GroupID, s.UserID, s.Title);
                    break;
                case (OneBotAction.AcceptFriend, AcceptFriendSend s):
                    session.ApproveFriendRequest(s.Flag, s.Remark);
                    break;
                case (OneBotAction.AcceptGroup, AcceptGroupSend s):
                    session.ApproveGroupRequest(s.Flag, s.RequestType);
                    break;
                case (OneBotAction.DeleteFriend, DeleteFriendSend s):
                    session.DeleteFriend(s.UserID);
                    break;
                case (OneBotAction.DeleteNonFriend, DeleteNonFriendSend s):
                    session.DeleteUnidirectionalFriend(s.UserID);
                    break;
                case (OneBotAction.UploadGroupFile, UploadGroupFileSend s):
                    session.UploadGroupFile(s.GroupID, s.FilePath, s.FileName);
                    break;
                default:
                    throw new ArgumentException($"无效的 OneBot 操作包：{operation.Action}", nameof(operation));
            }
        }

        public async ValueTask StartAsync(Action<Post, AllType> onReceived, CancellationToken cancellationToken = default) {
            ArgumentNullException.ThrowIfNull(onReceived);
            cancellationToken.ThrowIfCancellationRequested();
            var server = env.Setting.ServerConfig;
            _session = new CqWsSession(new CqWsSessionOptions {
                BaseUri = new UriBuilder("ws", server.Location, server.Port).Uri
            });

            _session.UseGroupMessage((context, next) => {
                GroupMsg message = new();
                #region 赋值
                DateTime dtStart = TimeZone.CurrentTimeZone.ToLocalTime(new DateTime(1970, 1, 1));
                TimeSpan toNow = context.Time.Subtract(dtStart);
                long timeStamp = toNow.Ticks;
                long time = long.Parse(timeStamp.ToString().Substring(0, timeStamp.ToString().Length - 4));
                try {
                    message.BotType = BotType.QQbot;
                    message.Time = time;
                    message.SelfId = context.SelfId;
                    message.PostType = PostType.Message;
                    message.MsgType = MsgType.Group;
                    message.MsgSubType = MsgSubType.Group;
                    message.MsgID = context.MessageId;
                    message.UserID = context.UserId;
                    message.Msg = context.Message.Text;
                    message.RawMsg = context.RawMessage;
                    message.Font = context.Font;
                    message.NickName = context.Sender.Nickname;
                    message.Sex = context.Sender.Gender.ToString();
                    message.Age = context.Sender.Age;
                    message.GroupID = context.GroupId;
                    message.Card = context.Sender.Card;
                    message.Area = context.Sender.Area;
                    message.Level = context.Sender.Level;
                    message.Role = context.Sender.Role.ToString();
                    message.Title = context.Sender.Title;
                    //message.AnonymousID = context.Anonymous.Id;
                    //message.AnonymousName = context.Anonymous.Name;
                    //message.Flag = context.Anonymous.Flag;
                } catch (Exception ex) {
                    logger.Warn(ex, "数据包转换出错");
                }


                #endregion
                onReceived(message, AllType.GroupMsg);
                next();
            });

            _session.UsePrivateMessage((context, next) => {
                PrivateMsg message = new PrivateMsg();

                DateTime dtStart = TimeZone.CurrentTimeZone.ToLocalTime(new DateTime(1970, 1, 1));
                TimeSpan toNow = context.Time.Subtract(dtStart);
                long timeStamp = toNow.Ticks;
                long time = long.Parse(timeStamp.ToString().Substring(0, timeStamp.ToString().Length - 4));
                try {
                    message.BotType = BotType.QQbot;
                    message.Time = time;
                    message.SelfId = context.SelfId;
                    message.PostType = PostType.Message;
                    message.MsgType = MsgType.Private;
                    message.MsgSubType = MsgSubType.Friend;
                    message.MsgID = context.MessageId;
                    message.UserID = context.UserId;
                    message.Msg = context.Message.Text;
                    message.RawMsg = context.RawMessage;
                    message.Font = context.Font;
                    message.NickName = context.Sender.Nickname;
                    message.Sex = context.Sender.Gender.ToString();
                    message.Age = context.Sender.Age;

                    message.TempSource = (int)context.TempSource;
                } catch (Exception ex) {
                    logger.Warn(ex, "数据包转换出错");
                }

                onReceived(message, AllType.PrivateMsg);
                next();
            });

            _session.UseFriendMessageRecalled((context, next) => {
                FriendRecallNotice notice = new FriendRecallNotice();

                DateTime dtStart = TimeZone.CurrentTimeZone.ToLocalTime(new DateTime(1970, 1, 1));
                TimeSpan toNow = context.Time.Subtract(dtStart);
                long timeStamp = toNow.Ticks;
                long time = long.Parse(timeStamp.ToString().Substring(0, timeStamp.ToString().Length - 4));
                try {
                    notice.BotType = BotType.QQbot;
                    notice.Time = time;
                    notice.SelfId = context.SelfId;
                    notice.PostType = PostType.Notice;
                    notice.NoticeType = NoticeType.FriendRecall;
                    notice.UserID = context.UserId;
                    notice.MessageID = context.MessageId;
                } catch (Exception ex) {
                    logger.Warn(ex, "数据包转换出错");
                }

                onReceived(notice, AllType.FriendRecall);
                next();
            });

            _session.UseGroupMessageRecalled((context, next) => {
                GroupRecallNotice notice = new GroupRecallNotice();

                DateTime dtStart = TimeZone.CurrentTimeZone.ToLocalTime(new DateTime(1970, 1, 1));
                TimeSpan toNow = context.Time.Subtract(dtStart);
                long timeStamp = toNow.Ticks;
                long time = long.Parse(timeStamp.ToString().Substring(0, timeStamp.ToString().Length - 4));
                try {
                    notice.BotType = BotType.QQbot;
                    notice.Time = time;
                    notice.SelfId = context.SelfId;
                    notice.PostType = PostType.Notice;
                    notice.NoticeType = NoticeType.GroupRecall;
                    notice.GroupID = context.GroupId;
                    notice.UserID = context.UserId;
                    notice.OperatorID = context.OperatorId;
                    notice.MessageID = context.MessageId;
                } catch (Exception ex) {
                    logger.Warn(ex, "数据包转换出错");
                }

                onReceived(notice, AllType.GroupRecall);
                next();
            });

            _session.UseGroupMemberIncreased((context, next) => {
                GroupIncreaseNotice notice = new GroupIncreaseNotice();

                DateTime dtStart = TimeZone.CurrentTimeZone.ToLocalTime(new DateTime(1970, 1, 1));
                TimeSpan toNow = context.Time.Subtract(dtStart);
                long timeStamp = toNow.Ticks;
                long time = long.Parse(timeStamp.ToString().Substring(0, timeStamp.ToString().Length - 4));
                try {
                    notice.BotType = BotType.QQbot;
                    notice.Time = time;
                    notice.SelfId = context.SelfId;
                    notice.PostType = PostType.Notice;
                    notice.NoticeType = NoticeType.GroupIncrease;
                    notice.UserID = context.UserId;
                    notice.GroupID=context.GroupId;
                    notice.OperatorID = context.OperatorId;
                    notice.SubType = context.ChangeType.ToString();
                } catch (Exception ex) {
                    logger.Warn(ex, "数据包转换出错");
                }

                onReceived(notice, AllType.GroupIncrease);
                next();
            });

            _session.UseGroupMemberDecreased((context, next) => {
                GroupDecreaseNotice notice = new GroupDecreaseNotice();

                DateTime dtStart = TimeZone.CurrentTimeZone.ToLocalTime(new DateTime(1970, 1, 1));
                TimeSpan toNow = context.Time.Subtract(dtStart);
                long timeStamp = toNow.Ticks;
                long time = long.Parse(timeStamp.ToString().Substring(0, timeStamp.ToString().Length - 4));
                try {
                    notice.BotType = BotType.QQbot;
                    notice.Time = time;
                    notice.SelfId = context.SelfId;
                    notice.PostType = PostType.Notice;
                    notice.NoticeType = NoticeType.GroupDecrease;
                    notice.UserID = context.UserId;
                    notice.GroupID = context.GroupId;
                    notice.OperatorID = context.OperatorId;
                    notice.SubType = context.ChangeType.ToString();
                } catch (Exception ex) {
                    logger.Warn(ex, "数据包转换出错");
                }

                onReceived(notice, AllType.GroupDecrease);
                next();
            });

            _session.UseGroupAdministratorChanged((context, next) => {
                GroupAdminNotice notice = new GroupAdminNotice();

                DateTime dtStart = TimeZone.CurrentTimeZone.ToLocalTime(new DateTime(1970, 1, 1));
                TimeSpan toNow = context.Time.Subtract(dtStart);
                long timeStamp = toNow.Ticks;
                long time = long.Parse(timeStamp.ToString().Substring(0, timeStamp.ToString().Length - 4));
                try {
                    notice.BotType = BotType.QQbot;
                    notice.Time = time;
                    notice.SelfId = context.SelfId;
                    notice.PostType = PostType.Notice;
                    notice.NoticeType = NoticeType.GroupAdmin;
                    notice.UserID = context.UserId;
                    notice.GroupID= context.GroupId;
                    notice.SubType = context.ChangeType.ToString();
                } catch (Exception ex) {
                    logger.Warn(ex, "数据包转换出错");
                }

                onReceived(notice, AllType.GroupAdmin);
                next();
            });

            _session.UseGroupMemberBanChanged((context, next) => {
                GroupBanNotice notice = new GroupBanNotice();

                DateTime dtStart = TimeZone.CurrentTimeZone.ToLocalTime(new DateTime(1970, 1, 1));
                TimeSpan toNow = context.Time.Subtract(dtStart);
                long timeStamp = toNow.Ticks;
                long time = long.Parse(timeStamp.ToString().Substring(0, timeStamp.ToString().Length - 4));
                try {
                    notice.BotType = BotType.QQbot;
                    notice.Time = time;
                    notice.SelfId = context.SelfId;
                    notice.PostType = PostType.Notice;
                    notice.NoticeType = NoticeType.GroupBan;
                    notice.UserID = context.UserId;
                    notice.GroupID = context.GroupId;
                    notice.OperatorID = context.OperatorId;
                    notice.SubType = context.ChangeType.ToString();
                    notice.Duration = context.Duration.Milliseconds;
                } catch (Exception ex) {
                    logger.Warn(ex, "数据包转换出错");
                }

                onReceived(notice, AllType.GroupBan);
                next();
            });

            _session.UseFriendAdded((context, next) => {
                FriendAddNotice notice = new FriendAddNotice();

                DateTime dtStart = TimeZone.CurrentTimeZone.ToLocalTime(new DateTime(1970, 1, 1));
                TimeSpan toNow = context.Time.Subtract(dtStart);
                long timeStamp = toNow.Ticks;
                long time = long.Parse(timeStamp.ToString().Substring(0, timeStamp.ToString().Length - 4));
                try {
                    notice.BotType = BotType.QQbot;
                    notice.Time = time;
                    notice.SelfId = context.SelfId;
                    notice.PostType = PostType.Notice;
                    notice.NoticeType = NoticeType.FriendAdd;
                    notice.UserID = context.UserId;
                } catch (Exception ex) {
                    logger.Warn(ex, "数据包转换出错");
                }

                onReceived(notice, AllType.FriendAdd);
                next();
            });

            _session.UsePoked((context, next) => {
                PokeNotice notice = new PokeNotice();

                DateTime dtStart = TimeZone.CurrentTimeZone.ToLocalTime(new DateTime(1970, 1, 1));
                TimeSpan toNow = context.Time.Subtract(dtStart);
                long timeStamp = toNow.Ticks;
                long time = long.Parse(timeStamp.ToString().Substring(0, timeStamp.ToString().Length - 4));
                try {
                    notice.BotType = BotType.QQbot;
                    notice.Time = time;
                    notice.SelfId = context.SelfId;
                    notice.PostType = PostType.Notice;
                    notice.NoticeType = NoticeType.Poke;
                    notice.UserID = context.UserId;
                    notice.GroupID = (long)context.GroupId;
                    notice.TargetID = context.TargetId;
                } catch (Exception ex) {
                    logger.Warn(ex, "数据包转换出错");
                }

                onReceived(notice, AllType.GroupPoke);
                next();
            });

            _session.UseGroupMemberHonorChanged((context, next) => {
                HonorNotice notice = new HonorNotice();

                DateTime dtStart = TimeZone.CurrentTimeZone.ToLocalTime(new DateTime(1970, 1, 1));
                TimeSpan toNow = context.Time.Subtract(dtStart);
                long timeStamp = toNow.Ticks;
                long time = long.Parse(timeStamp.ToString().Substring(0, timeStamp.ToString().Length - 4));
                try {
                    notice.BotType = BotType.QQbot;
                    notice.Time = time;
                    notice.SelfId = context.SelfId;
                    notice.PostType = PostType.Notice;
                    notice.NoticeType = NoticeType.Honor;
                    notice.UserID = context.UserId;
                    notice.GroupID = context.GroupId;
                    notice.HonorType = context.HonorType.ToString();
                } catch (Exception ex) {
                    logger.Warn(ex, "数据包转换出错");
                }

                onReceived(notice, AllType.Honor);
                next();
            });

            _session.UseGroupMemberTitleChangeNoticed((context, next) => {
                GroupTitleNotice notice = new GroupTitleNotice();

                DateTime dtStart = TimeZone.CurrentTimeZone.ToLocalTime(new DateTime(1970, 1, 1));
                TimeSpan toNow = context.Time.Subtract(dtStart);
                long timeStamp = toNow.Ticks;
                long time = long.Parse(timeStamp.ToString().Substring(0, timeStamp.ToString().Length - 4));
                try {
                    notice.BotType = BotType.QQbot;
                    notice.Time = time;
                    notice.SelfId = context.SelfId;
                    notice.PostType = PostType.Notice;
                    notice.NoticeType = NoticeType.Title;
                    notice.UserID = context.UserId;
                    notice.GroupID = context.GroupId;
                    notice.Title = context.NewTitle;
                } catch (Exception ex) {
                    logger.Warn(ex, "数据包转换出错");
                }

                onReceived(notice, AllType.Title);
                next();
            });

            _session.UseFriendRequest((context, next) => {
                FriendRequest request = new FriendRequest();

                DateTime dtStart = TimeZone.CurrentTimeZone.ToLocalTime(new DateTime(1970, 1, 1));
                TimeSpan toNow = context.Time.Subtract(dtStart);
                long timeStamp = toNow.Ticks;
                long time = long.Parse(timeStamp.ToString().Substring(0, timeStamp.ToString().Length - 4));
                try {
                    request.BotType = BotType.QQbot;
                    request.Time = time;
                    request.SelfId = context.SelfId;
                    request.PostType = PostType.Request;
                    request.RequestType = RequestType.Friend;
                    request.UserID = context.UserId;
                    request.Commnet = context.Comment;
                    request.Flag = context.Flag;
                } catch (Exception ex) {
                    logger.Warn(ex, "数据包转换出错");
                }

                onReceived(request, AllType.FriendRequest);
                next();
            });

            _session.UseGroupRequest((context, next) => {
                GroupRequest request = new GroupRequest();

                DateTime dtStart = TimeZone.CurrentTimeZone.ToLocalTime(new DateTime(1970, 1, 1));
                TimeSpan toNow = context.Time.Subtract(dtStart);
                long timeStamp = toNow.Ticks;
                long time = long.Parse(timeStamp.ToString().Substring(0, timeStamp.ToString().Length - 4));
                try {
                    request.BotType = BotType.QQbot;
                    request.Time = time;
                    request.SelfId = context.SelfId;
                    request.PostType = PostType.Request;
                    request.RequestType = RequestType.Group;
                    request.UserID = context.UserId;
                    request.Comment = context.Comment;
                    request.GroupID = context.GroupId;
                    request.Flag = context.Flag;
                    request.SubType=context.GroupRequestType.ToString();
                } catch (Exception ex) {
                    logger.Warn(ex, "数据包转换出错");
                }

                onReceived(request, AllType.GroupRequest);
                next();
            });

            await _session.StartAsync();
        }
    }
}
