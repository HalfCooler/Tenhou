# 原版材料与取证工具

| 平台 | 原始材料 | 记录与工具 |
| --- | --- | --- |
| Windows 130/0005 | `Windows/Origin/` | [会话采集](Windows/docs/ORIGIN.md) · [协议](Windows/docs/OFFICIAL-PROTOCOL.md) · [回放对照](Windows/Comparison/README.md) |
| Desktop 4K 1141 | `Desktop4K/Origin/` | [入口指纹](Desktop4K/docs/WEB-ORIGIN.md) · [协议与本地差异](Desktop4K/docs/DESKTOP4K.md) · [快照工具](Desktop4K/Tools/README.md) |

保留原始文件。新增取证记录分别放入平台的 `docs/`。自研实现说明见[项目文档](../docs/README.md)。

Desktop 4K 快照不进 Git。换机时保留整套 1141 文件，下载脚本默认跟随 latest，可能与当前服务端不兼容。
