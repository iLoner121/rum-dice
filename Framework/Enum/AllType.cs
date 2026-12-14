using System.Collections.Frozen;
using System.Reflection;

namespace RumDice.Framework;

public enum AllType : int {
    [EventParameter<Post>]                 Post = 0,
    [EventParameter<BaseMsg>]              Msg = 1,
    [EventParameter<PrivateMsg>]           PrivateMsg = 2,
    [EventParameter<GroupMsg>]             GroupMsg = 3,

    [EventParameter<FriendRecallNotice>]   FriendRecall = 5,
    [EventParameter<GroupRecallNotice>]    GroupRecall = 6,
    [EventParameter<GroupIncreaseNotice>]  GroupIncrease = 7,
    [EventParameter<GroupDecreaseNotice>]  GroupDecrease = 8,
    [EventParameter<GroupAdminNotice>]     GroupAdmin = 9,
    [EventParameter<GroupBanNotice>]       GroupBan = 11,
    [EventParameter<FriendAddNotice>]      FriendAdd = 12,
    [EventParameter<PokeNotice>]           GroupPoke = 13,
    [EventParameter<HonorNotice>]          Honor = 15,
    [EventParameter<GroupTitleNotice>]     Title = 16,
    [EventParameter<GroupCardNotice>]      GroupCard = 17,

    [EventParameter<FriendRequest>]        FriendRequest = 18,
    [EventParameter<GroupRequest>]         GroupRequest = 19,

    None = 20,
    [EventParameter<Post>(DefaultPost = true)] Start = 100,
}

internal static class AllTypeExtensions {
    // 只在静态初始化时读取一次枚举特性。
    private static readonly FrozenDictionary<AllType, EventParameterAttribute?> Parameters = typeof(AllType)
        .GetFields(BindingFlags.Public | BindingFlags.Static)
        .ToFrozenDictionary(
            field => (AllType)field.GetValue(null)!,
            field => field.GetCustomAttribute<EventParameterAttribute>());

    /// <summary>获取事件参数声明。None 和未知事件返回 null。</summary>
    internal static EventParameterAttribute? GetEventParameter(this AllType eventType) => Parameters.GetValueOrDefault(eventType);
}
