# Changelog

## 0.7.0 (2026-12-09)


### ⚠ BREAKING CHANGES

* **core:** 移除 ICoreData/CoreData、*.Instance 静态入口、DataCenter/RumLogger 二次 Initialize 与无参 MsgTool；相关服务与内置模块改为 DI 构造注入。
* **storage:** 移除 LoggerConfig.Location 配置项（日志固定输出至实例目录下的 Log）；删除 ConfiguredDirectory，废弃旧式反斜杠相对路径及 AppSetting.json 外部目录配置。现有配置文件与调用方须将 FileConfig.RepositoryRoot（非空）及数据文件路径统一迁移为不带前导 '/' 的纯 '/' 相对路径（如 "File"、"System/Text/ReturnWordTable.json"）。
* **data:** 移除 IDataCenter、SaveFile、CustomScan/CustomRead、*TxtFile 及 readType 运行时语义；调用方改用 DataCenter 的 ReadFile/TryReadFile、ReadFilesByType/ReadFilesInDirectory、TryCreateFile，带 fileType 契约的类型须标注 [DataFileType]。已有 JSON 不可经文件接口覆盖，外部变更重启后生效。
* **startup:** 运行环境须提供 .NET 10。显式使用 run 或 check，并在 DLL 旁提供 AppSetting.json，或用 --config 指定绝对路径。

### Bug Fixes

* **data:** use JSON snapshots and atomic create-only writes [T4] ([37f8f16](https://github.com/iLoner121/rum-dice/commit/37f8f16c8cacb1ab3ac791f9881b84c12fecd24d))
* **startup:** make RumDice startup portable on .NET 10 [T3] ([b67f718](https://github.com/iLoner121/rum-dice/commit/b67f7189498b3bfa32071559b3750dab9cd08f96))
* **storage:** enforce relative path and symlink boundaries [T5] ([7b4e560](https://github.com/iLoner121/rum-dice/commit/7b4e560739d9275968470401b455bd3c75537720))


### Code Refactoring

* **core:** split CoreData into RuntimeEnv and DI services ([2242349](https://github.com/iLoner121/rum-dice/commit/2242349e396c34dda030d5a49e977d0cd04d661e))
