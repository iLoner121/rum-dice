# 回归测试

从仓库根目录运行 `python3 scripts/verify.py`（Windows 可用 `python`）。需 Python 3.9+、.NET SDK **10.0.400** 及首次 NuGet 下载网络。SDK 由 global.json 精确固定；常规及发布依赖由相应锁文件固定。正式门禁使用 locked-mode；有意更新依赖时运行 `dotnet restore tests/RumDice.Tests/RumDice.Tests.csproj --force-evaluate` 并审阅锁文件差异。

入口依次检查门禁自身的负向样例、还原、Release 全量构建、xUnit 断言测试，并解析本次 TRX。测试为零、有跳过、有失败、计数与结果不一致都返回非零退出码。每次运行先重建本入口独占的 artifacts/verification/，避免旧成功报告混入；请勿在该目录存放手工文件。SDK、原始构建告警、测试数量和 TRX 均保存在此目录。GitHub Actions 在 Ubuntu、Windows、macOS 执行相同命令；项目须在托管平台启用该 workflow，并在需要合并保护时将三个 Verify 检查设为必需。

## GitHub Actions

- **Pull request verification** 在面向 `main` 的每个 PR 上运行 Linux 完整回归。安装、升级、路径、文件锁、进程或平台相关改动须补受影响的原生检查。流水线按改动路径识别常见情形。评审者检查跨目录影响，按需加 `test:windows` 或 `test:macos` 标签。三个结果汇入固定名称的 `PR verification` 检查。新提交或标签变更重选平台。
- **Main trial packages** 在 `main` 实际合入的 SHA 上运行 Linux 全量回归，包含独立文件的并发写入用例。通过后从 Linux 为三个 OS 的 x64 和 ARM64 目标生成试用 ZIP。ZIP 内 `package-info.json` 记录目标和提交。当前是依赖目标机 .NET 运行时的归档，跨平台产包只验证生成过程。应同时查看试用包所在提交的原生回归结果。
- **Main native regression** 可从 `main` 手动选择 Windows、macOS 或两者，运行该次调用所选 `main` 提交的原生回归。失败显示在 Actions，不影响 Linux 验证后试用包的可用性。
- **Maintain release proposal** 在 `main` 更新后使用 Release Please 创建或刷新同一个发版 PR。每批按上次正式版以来最高级的变更计算一次版本，`fix` 升补丁，`feat` 升次版本，破坏兼容升主版本。没有既有正式 tag 时首个托管版本提议为 `v0.7.0`。已批准但未发出的版本会暂停下一轮提议。
- **Release candidate** 在维护者合入机器人发版 PR 后，使用合并提交和已批准的 changelog。六个目标分别跑原生回归、产包和解压验包。全部通过后，用同一批归档及校验文件创建并发布 Release。失败时重跑同一 Actions 运行。保留手动入口，默认只验包，`draft=true` 可以生成草稿。

机器人使用安装在本仓库的私有 GitHub App。配置 Actions 变量 `RELEASE_APP_ID`（App Client ID）和 `RELEASE_APP_SLUG`，以及密钥 `RELEASE_APP_PRIVATE_KEY`。App 安装只需要仓库内容及 PR 的写权限。由 App 创建的 PR 仍需经过普通 PR 门禁。未配置 App 时，自动提议会报告错误。

正式验包继续检查 `--version`、只读 `check --instance-dir`、包内模板与资源及脱敏旧实例夹具 `tests/release/previous-instance/`。资源和夹具的验收仍由后续文件系统、部署与升级工作承接。日常启动验证可以在不含业务资源的发布目录执行。

切换主干保护时，在实施 PR 上识别并观察新的 `PR verification` 检查后，用它替换原先三个必需检查。保留 PR 要求、最新 main、检查来源与管理员约束。

更新 NuGet 依赖时同时刷新发布锁：
`dotnet restore RumDice.csproj -p:RumDicePackaging=true --force-evaluate`。`packages.publish.lock.json` 由 SDK 生成，涵盖登记的六个 RID。


主程序与测试宿主均为 `net10.0`。启动测试使用平台替身覆盖 Host 初始化及资源缺省路径。归档进程验证需在目标系统与架构的 .NET 10 运行时执行，真实平台服务与正式部署另行验收。每轮结果见 summary.json 与 build.log。

真实覆盖包括 EventManager 匹配/作用域/优先级及事件回复、DataCenter JSON 往返/缺失读取/写失败、MsgTool 模板与回复目标。严格接口替身拒绝意外调用；RecordingSender 可记录发送或返回失败，FailingStorage 可复现文件异常，ManualClock 可由测试推进时间。时间和失败替身是后续测试工具，不能据此声称现有 RumTimer、平台重试或原子写入已经修复。

遗留静态单例以 StaticScope 保存并恢复，测试禁用并行。文件测试使用唯一临时沙盒并自动释放。现有 DataCenter 文件测试在临时目录内使用旧式反斜杠路径。启动回归单独检查业务目录缺失时的行为。

新增测试放 tests/RumDice.Tests/，测试真实生产类；不要复制业务实现，也不要使用随机消息、真实网络、固定 sleep 或共享用户数据。Test/Tester.cs 仍是旧人工驱动，不纳入自动化通过依据。

工具接入依据：[xUnit v2 官方入门](https://xunit.net/docs/getting-started/v2/getting-started)、[.NET SDK 选择规则](https://learn.microsoft.com/en-us/dotnet/core/tools/global-json)。
