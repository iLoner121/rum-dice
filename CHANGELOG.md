# Changelog

## 1.0.0 (2026-12-26)


### ⚠ BREAKING CHANGES

* **framework:** 旧三表和 IMsgTool 已移除，改用 ReplyData 和 ReplyTable.json。牌堆中需展开的卡牌移入 templates，具名参数 send/sends 改为 reply/replyList。
* **framework:** 文本动作 Send 更名为 Reply，模块和平台适配器需更新类型引用并重新编译。
* InlineRule、MessageRule、EventBinding 和 TimerRule 不再支持位置解构，请改用命名属性并重新编译。
* **framework:** 模块改用 Message、Inline 和 Send，主动发送须指定 Target。移除旧群私聊子类、具体通知和平台管理接口，插件需迁移并重新编译。
* **core:** EventManager 的群聊和私聊入口改为返回 ValueTask，事件分发方法增加可选取消令牌。请重新编译调用方，按需等待结果并调整方法组绑定。直接调用 CharacterManager 和 DeckManager 的 Initialize 时请移除 Post 参数。异步模块方法请将 async void 改为 Task 或 ValueTask。
* **core:** 移除 IClientCPanel、IMsgPipeline、IBaseClient、IOnebotClient 和 AllType.Send。发信改用 IMessageSender，入站接入 MessageReceiver，平台实现 IPlatformClient，移除发信事件监听。
* **core:** 移除 ServiceManager、IServiceManager、IEventManager 和旧模块特性。请在具体类上使用 [RumModule] 和新路由特性，通过构造函数注入依赖，事件分发改用 EventManager。
* **core:** 移除 ICoreData/CoreData、*.Instance 静态入口、DataCenter/RumLogger 二次 Initialize 与无参 MsgTool；相关服务与内置模块改为 DI 构造注入。
* **storage:** 移除 LoggerConfig.Location 配置项（日志固定输出至实例目录下的 Log）；删除 ConfiguredDirectory，废弃旧式反斜杠相对路径及 AppSetting.json 外部目录配置。现有配置文件与调用方须将 FileConfig.RepositoryRoot（非空）及数据文件路径统一迁移为不带前导 '/' 的纯 '/' 相对路径（如 "File"、"System/Text/ReturnWordTable.json"）。
* **data:** 移除 IDataCenter、SaveFile、CustomScan/CustomRead、*TxtFile 及 readType 运行时语义；调用方改用 DataCenter 的 ReadFile/TryReadFile、ReadFilesByType/ReadFilesInDirectory、TryCreateFile，带 fileType 契约的类型须标注 [DataFileType]。已有 JSON 不可经文件接口覆盖，外部变更重启后生效。
* **startup:** 运行环境须提供 .NET 10。显式使用 run 或 check，并在 DLL 旁提供 AppSetting.json，或用 --config 指定绝对路径。

### Features

* **core:** register modules with DI and reload rules by source [T13] ([de105ae](https://github.com/iLoner121/rum-dice/commit/de105aec76b2b797ec5a3e12f3c5172534b6e5af))
* **core:** validate and await module handlers [T34] ([477974a](https://github.com/iLoner121/rum-dice/commit/477974a296cb70d2646e086ee7ad140137a45dc0))


### Bug Fixes

* **data:** use JSON snapshots and atomic create-only writes [T4] ([37f8f16](https://github.com/iLoner121/rum-dice/commit/37f8f16c8cacb1ab3ac791f9881b84c12fecd24d))
* **startup:** make RumDice startup portable on .NET 10 [T3] ([b67f718](https://github.com/iLoner121/rum-dice/commit/b67f7189498b3bfa32071559b3750dab9cd08f96))
* **storage:** enforce relative path and symlink boundaries [T5] ([7b4e560](https://github.com/iLoner121/rum-dice/commit/7b4e560739d9275968470401b455bd3c75537720))


### Code Refactoring

* **core:** split CoreData into RuntimeEnv and DI services ([2242349](https://github.com/iLoner121/rum-dice/commit/2242349e396c34dda030d5a49e977d0cd04d661e))
* **core:** split inbound and outbound message pipelines [T33] ([d7796e7](https://github.com/iLoner121/rum-dice/commit/d7796e76383e7e9d1154418ccf420edff154625a))
* **framework:** Rename the Send action to Reply [T12] ([f5a10b8](https://github.com/iLoner121/rum-dice/commit/f5a10b8e93e7012d4f23af424075388f7c3416fc))
* **framework:** Replace legacy reply text handling [T35] ([b18411a](https://github.com/iLoner121/rum-dice/commit/b18411ad86e123ae39a123861c9ac9e4515b0635))
* **framework:** Unify platform posts and bot actions [T12] ([fe81510](https://github.com/iLoner121/rum-dice/commit/fe81510f857ee9fb47d9a759c7d68a0e70376eb3))
* Remove unused record deconstructors [T12] ([0df8722](https://github.com/iLoner121/rum-dice/commit/0df87222a00e8515f94c06545cb00a6aedd9a915))
