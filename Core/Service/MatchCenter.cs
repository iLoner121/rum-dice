using System.Reflection;
using RumDice.Framework;
using RumDice.Module;

namespace RumDice.Core;

/// <summary>
/// Core 引擎匹配与规则中心：集中管理模块扫描出的指令、事件监听与内置服务规则表
/// （扫描机制将在 T13 升级为单遍扫描，匹配算法将随 T13/T6 逐步充血收口至此）。
/// </summary>
public sealed class MatchCenter {
    private readonly Dictionary<List<KeyWordAttribute>, string> _matchTable = new();
    private readonly Dictionary<string, MyMethodInfo> _funcTable = new();
    private readonly Dictionary<string, MyMethodInfo> _serviceTable = new();
    private readonly Dictionary<AllType, List<MyMethodInfo>> _listenerTable = new();
    private readonly Dictionary<AllType, IReadOnlyList<MyMethodInfo>> _listenerTableView = new();
    private readonly Dictionary<string, string> _keyWordTable = new();
    private readonly IRumLogger _logger;

    public IReadOnlyDictionary<List<KeyWordAttribute>, string> MatchTable => _matchTable;
    public IReadOnlyDictionary<string, MyMethodInfo> FuncTable => _funcTable;
    public IReadOnlyDictionary<string, MyMethodInfo> ServiceTable => _serviceTable;
    public IReadOnlyDictionary<AllType, IReadOnlyList<MyMethodInfo>> ListenerTable => _listenerTableView;
    public IReadOnlyDictionary<string, string> KeyWordTable => _keyWordTable;

    public int MinPriority { get; private set; } = 1;
    public int MaxPriority { get; private set; } = 5;

    public MatchCenter(IRumLogger logger) {
        ArgumentNullException.ThrowIfNull(logger);
        _logger = logger;
    }

    internal void RegisterCommand(List<KeyWordAttribute> keywords, string commandKey, MyMethodInfo methodInfo) {
        _matchTable.Add(keywords, commandKey);
        _funcTable.Add(commandKey, methodInfo);
        if (methodInfo.Priority < MinPriority) MinPriority = methodInfo.Priority;
        if (methodInfo.Priority > MaxPriority) MaxPriority = methodInfo.Priority;
    }

    internal void RegisterListener(AllType type, MyMethodInfo methodInfo) {
        if (!_listenerTable.TryGetValue(type, out var list)) {
            list = new List<MyMethodInfo>();
            _listenerTable.Add(type, list);
            _listenerTableView.Add(type, list);
        }
        list.Add(methodInfo);
    }

    public ValueTask Initialize() => LoadInnerFunc();

    /// <summary>
    /// 扫描所有内置方法并写入只读规则表（T13 将改为由 Startup 传入 Assembly[] 单遍扫描）。
    /// </summary>
    public async ValueTask LoadInnerFunc() {
        await Task.Delay(0);
        var assemblys = Assembly.GetAssembly(typeof(IExample))!.ExportedTypes
            .ToList();

        _logger.Debug("MatchCenter", $"*已读取到{assemblys.Count}个类和接口");

        #region 识别接口匹配规则
        foreach (var assembly in assemblys) {
            if (assembly.GetCustomAttribute(typeof(MyClassAttribute)) is not MyClassAttribute)
                continue;

            _logger.Debug("MatchCenter", $"**已读取到自定义服务类：{assembly.Name}");

            var methods = assembly.GetMethods();
            foreach (var method in methods) {
                var atts = new List<KeyWordAttribute>();
                foreach (var att in method.GetCustomAttributes()) {
                    if (att is not KeyWordAttribute a)
                        continue;
                    atts.Add(a);
                }
                if (atts.Count > 0) {
                    try {
                        _matchTable.Add(atts, $"{assembly.FullName}.{method.Name}");
                        _keyWordTable.Add(atts[0].KeyWord, $"{assembly.FullName}.{method.Name}");
                        _funcTable.Add($"{assembly.FullName}.{method.Name}", new MyMethodInfo(method));
                        _logger.Debug("MatchCenter", $"***已导入回复接口：{method.Name}");
                    }
                    catch (Exception ex) {
                        _logger.Error(ex, "***导入回复接口失败：重复的关键词或方法名称");
                        if (_matchTable.ContainsKey(atts))
                            _matchTable.Remove(atts);
                        if (_funcTable.ContainsKey($"{assembly.FullName}.{method.Name}"))
                            _funcTable.Remove($"{assembly.FullName}.{method.Name}");
                        if (_keyWordTable.ContainsKey(atts[0].KeyWord))
                            _keyWordTable.Remove(atts[0].KeyWord);
                    }
                }
            }
        }
        #endregion

        #region 识别reply规则
        foreach (var assembly in assemblys) {
            if (assembly.GetCustomAttribute(typeof(MyClassAttribute)) is not MyClassAttribute)
                continue;
            var methods = assembly.GetMethods();
            foreach (var method in methods) {
                foreach (var att in method.GetCustomAttributes()) {
                    if (att is not ReplyAttribute a)
                        continue;
                    try {
                        if (!_funcTable.ContainsKey($"{assembly.FullName}.{method.Name}")) {
                            var myInfo = new MyMethodInfo(method);
                            myInfo.Priority = 0;
                            _funcTable.Add($"{assembly.FullName}.{method.Name}", myInfo);
                        }
                        var k = new List<KeyWordAttribute>() { new KeyWordAttribute(a.Reply, isFullMatch: true) };
                        _matchTable.Add(k, $"{assembly.FullName}.{method.Name}");
                        _keyWordTable.Add(k[0].KeyWord, $"{assembly.FullName}.{method.Name}");
                        _logger.Debug("MatchCenter", "-*-导入Reply接口成功");
                    }
                    catch (Exception ex) {
                        _logger.Error(ex, "-*-导入Reply接口失败");
                    }
                }
            }
        }
        #endregion

        #region 设置自动前缀指令
        foreach (var assembly in assemblys) {
            if (assembly.GetCustomAttribute(typeof(MyClassAttribute)) is not MyClassAttribute)
                continue;
            var methods = assembly.GetMethods();
            foreach (var method in methods) {
                foreach (var att in method.GetCustomAttributes()) {
                    if (att is not PrefixMatchAttribute a)
                        continue;
                    try {
                        _matchTable.Add(
                            new List<KeyWordAttribute>() { new KeyWordAttribute($".{a.Prefix}", isPrefix: true) },
                            $"{assembly.FullName}.{method.Name}");
                        _matchTable.Add(
                            new List<KeyWordAttribute>() { new KeyWordAttribute($"。{a.Prefix}", isPrefix: true) },
                            $"{assembly.FullName}.{method.Name}");
                        _matchTable.Add(
                            new List<KeyWordAttribute>() { new KeyWordAttribute($"{a.Prefix}", isPrefix: true, isDivided: true) },
                            $"{assembly.FullName}.{method.Name}");
                        _keyWordTable.Add($"{a.Prefix}", $"{assembly.FullName}.{method.Name}");
                        _logger.Debug("MatchCenter", $"---已导入前缀指令：{a.Prefix}->{method.Name}");
                        if (_funcTable.ContainsKey($"{assembly.FullName}.{method.Name}")) {
                            return;
                        }
                        var myInfo = new MyMethodInfo(method);
                        _funcTable.Add($"{assembly.FullName}.{method.Name}", myInfo);
                    }
                    catch (Exception ex) {
                        _logger.Error(ex, "---导入前缀指令失败");
                    }
                }
            }
        }
        #endregion

        #region 识别仅内部调用接口
        foreach (var assembly in assemblys) {
            if (assembly.GetCustomAttribute(typeof(MyClassAttribute)) is not MyClassAttribute)
                continue;
            var methods = assembly.GetMethods();
            foreach (var method in methods) {
                foreach (var att in method.GetCustomAttributes()) {
                    if (att is not MyServiceAttribute a)
                        continue;
                    var myInfo = new MyMethodInfo(method);
                    try {
                        _serviceTable.Add(a.command, myInfo);
                        _logger.Debug("MatchCenter", $"-=-已导入内部服务：{a.command}->{method.Name}");
                    }
                    catch (Exception ex) {
                        _logger.Error(ex, "-=-导入内置服务失败");
                    }
                }
            }
        }
        #endregion

        #region 识别接口优先级
        foreach (var method in _funcTable.Values) {
            var priorityAttribute = (PriorityAttribute?)method.MethodInfo.GetCustomAttribute(typeof(PriorityAttribute));
            if (priorityAttribute != null) {
                method.Priority = priorityAttribute.Priority;
                _logger.Debug("MatchCenter", $"===方法{method.MethodInfo.Name}的优先级为{priorityAttribute.Priority}");
                if (priorityAttribute.Priority < MinPriority) MinPriority = priorityAttribute.Priority;
                if (priorityAttribute.Priority > MaxPriority) MaxPriority = priorityAttribute.Priority;
            } else {
                method.Priority = 3;
                _logger.Debug("MatchCenter", $"===方法{method.MethodInfo.Name}的优先级为3");
            }
        }
        #endregion

        #region 设置接口是否为私聊
        foreach (var method in _funcTable.Values) {
            var isPrivateAttribute = (IsPrivateAttribute?)method.MethodInfo.GetCustomAttribute(typeof(IsPrivateAttribute));
            if (isPrivateAttribute != null) {
                method.Scope = isPrivateAttribute.IsOnlyPrivate ? 3 : 2;
            } else {
                method.Scope = 1;
            }
        }
        #endregion

        #region 设置监听方法
        foreach (var assembly in assemblys) {
            if (assembly.GetCustomAttribute(typeof(MyClassAttribute)) is not MyClassAttribute)
                continue;
            var methods = assembly.GetMethods();
            foreach (var method in methods) {
                foreach (var att in method.GetCustomAttributes()) {
                    if (att is not ListenAttribute a)
                        continue;
                    try {
                        if (_listenerTable.TryGetValue(a.Type, out var list)) {
                            var myInfo = new MyMethodInfo(method);
                            myInfo.Priority = 0;
                            list.Add(myInfo);
                        } else {
                            var myInfo = new MyMethodInfo(method);
                            myInfo.Priority = 0;
                            var created = new List<MyMethodInfo> { myInfo };
                            _listenerTable.Add(a.Type, created);
                            _listenerTableView.Add(a.Type, created);
                        }
                        _logger.Debug("MatchCenter", "^^^导入监听服务成功");
                    }
                    catch (Exception ex) {
                        _logger.Error(ex, "^^^导入监听服务失败");
                    }
                }
            }
        }
        #endregion
    }
}
