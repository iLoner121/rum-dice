namespace RumDice.Framework;

/// <summary>
/// 回复词运行态极薄过渡存储（严格保持原 CoreData / MsgTool 读写行为，待 T35 按路线 A 整体替换）。
/// </summary>
public sealed class ReturnWordStore {
    private readonly DataCenter _dataCenter;
    private readonly RuntimeEnv _env;
    private readonly IRumLogger _logger;
    private List<string> _knownCommandKeys = new();
    private Dictionary<string, string> _keywordToCommandMap = new(StringComparer.Ordinal);

    public ReturnWordTable? ActiveReturnWordTable { get; private set; }

    public ReturnWordStore(DataCenter dataCenter, RuntimeEnv env, IRumLogger logger) {
        ArgumentNullException.ThrowIfNull(dataCenter);
        ArgumentNullException.ThrowIfNull(env);
        ArgumentNullException.ThrowIfNull(logger);
        _dataCenter = dataCenter;
        _env = env;
        _logger = logger;
    }

    public ValueTask LoadAsync(
        IEnumerable<string> knownCommandKeys,
        IReadOnlyDictionary<string, string>? keywordToCommandMap = null) {
        ArgumentNullException.ThrowIfNull(knownCommandKeys);

        _knownCommandKeys = knownCommandKeys.ToList();
        _keywordToCommandMap = keywordToCommandMap is null
            ? new Dictionary<string, string>(StringComparer.Ordinal)
            : new Dictionary<string, string>(keywordToCommandMap, StringComparer.Ordinal);

        var files = _env.Setting.FileConfig;
        _dataCenter.TryReadFile<ReturnWordTable>(files.ReturnWordTable, out var primary);
        _dataCenter.TryReadFile<ReturnWordTable>(files.ReturnWordBackup, out var backup);
        var returnWordTable = primary ?? backup;
        if (returnWordTable is null)
            return ValueTask.CompletedTask;

        returnWordTable.remark ??= "所有接口的回复词";
        foreach (var name in _knownCommandKeys) {
            returnWordTable.table.TryAdd(name, new Dictionary<string, string> { ["default"] = "{0}" });
        }

        ActiveReturnWordTable = returnWordTable;
        return ValueTask.CompletedTask;
    }

    public ValueTask ReLoadRes(ReturnWordTable newRes, string requester = "ReturnWordStore") {
        ReturnWordTable returnWordTable = newRes;
        ReturnWordTable defaultRes = _dataCenter.ReadFile<ReturnWordTable>(_env.Setting.FileConfig.DefaultRes)
            ?? new ReturnWordTable();
        returnWordTable.remark = returnWordTable.remark == null ? "所有接口的回复词" : returnWordTable.remark;
        foreach (var name in _knownCommandKeys) {
            if (returnWordTable.table.ContainsKey(name))
                continue;

            var dic = new Dictionary<string, string>();
            if (defaultRes.table.ContainsKey(name)) {
                dic = new Dictionary<string, string>(defaultRes.table[name]);
            } else {
                dic.Add("default", "{0}");
            }
            returnWordTable.table.Add(name, dic);
        }

        ActiveReturnWordTable = returnWordTable;
        _logger.Debug(requester, "^^^已在内存中重新装载回复词");
        return ValueTask.CompletedTask;
    }

    public bool TryResolveCommandKey(string key, out string commandKey) =>
        _keywordToCommandMap.TryGetValue(key, out commandKey!);

    public string? GetTemplate(string fullname, string returnWordName = "default") =>
        _dataCenter.ReadFile<ReturnWordTable>(_env.Setting.FileConfig.ReturnWordTable)!.table[fullname][returnWordName];
}
