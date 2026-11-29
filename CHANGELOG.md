# Changelog

## 0.7.0 (2026-11-29)


### ⚠ BREAKING CHANGES

* **startup:** 运行环境须提供 .NET 10。显式使用 run 或 check，并在 DLL 旁提供 AppSetting.json，或用 --config 指定绝对路径。

### Bug Fixes

* **startup:** make RumDice startup portable on .NET 10 [T3] ([b67f718](https://github.com/iLoner121/rum-dice/commit/b67f7189498b3bfa32071559b3750dab9cd08f96))
