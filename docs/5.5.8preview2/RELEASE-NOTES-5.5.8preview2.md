# Casualties Together 5.5.8preview2

**P6 功能预览包，非正式。** 基于 CUCoreLib 1.2，面向 Casualties: Unknown 1.0.2。  
版本、网络版本、更新标识和协议均为 `5.5.8preview2`；房主和客机必须使用同一份包。

## 包

| 项目 | 值 |
| --- | --- |
| ZIP | `CasualtiesTogether-Fullgame-5.5.8preview2.zip` |
| ZIP SHA256 | `C363AD1D1521044B6D47160421C4716E7249CB8CBC7684EE3F3B0185B7EA39A7` |
| Ship DLL SHA256 | `4CAF574EFE47D71EC81DBE6A6E02DC39B2F56D1924099B22E23A87A32D459FF5` |
| Playtest DLL SHA256 | `707F36CA95623F7782473A68FFAB0ACD762D97C4507FF4EE0888A80D07FE470A` |
| CUCoreLib | 1.2.0.0 / 文件版本 1.2 |
| 源码 | `5.5.8-preview2` / `df079c91e0116b5b61f55934d4cfc6f9e735e67b` |
| 源码 tag | `v5.5.8preview2` |

## P6 已完成

- **P6.0 UI/CCL 基础**：screen ID、资源加载、模态互斥、输入优先级
- **P6.1 Locale**：ko-KR、ru-RU、zh-TW，六语言键合并
- **P6.2 Trust**：持久 TrustList、咬/投掷/喂食/搬运/治疗权限
- **P6.3 Ban**：GlobalBanList、reason、管理员权限、离线 ID、host transfer 继承
- **P6.4b Profile**：名字/物种/状态/信任来源、举报/ban 入口
- **P6.4c Radial**：上游 radial 资源，默认仍用旧右键，配置开启
- **P6.4d**：gamemode selection、TpDoors 主机执行与存档恢复
- **P6.5a**：双面/不对称 sprite
- **P6.5b**：原版 wearable/item 自定义 sprite
- **P6.5c**：游戏内皮肤浏览器、本地 catalog、下载校验、槽位回滚
- **P6.6**：医疗日志聊天页、物品链接
- **P6.7**：保留 v3 host transfer，补 Complete/Returners、5 秒重连宽限、Resume 入口、失败回滚、trust/ban 继承
- **P6.8**：确认通用 MP minigame 框架仍禁用，现有 CPR/绷带/骨折/锁沿用原路径
- **P6.9**：多人菜单「关于」加入移植指南/社区链接

## P6.5d 网站一键安装

**已启用**，使用与上游同等级的验证：

- 只监听 `127.0.0.1:27123`
- 只接受 `Origin: https://casutogether.com`
- Editor Referer 或 `X-Together-Skin-Editor: 1`
- CORS 只对官方 Origin
- 请求体最大 24 MiB
- 校验 JSON 结构、物种和 `SkinEditorArtwork` 可读取
- pending 队列上限 4
- 皮肤锁定/冷却检查
- 游戏内弹出已命名皮肤，槽位卡片显示 **Install**，必须手动选槽
- 使用现有 catalog installer 的备份/暂存/回滚路径，不写任意路径

仍没有发布者签名/可信摘要，因此信任边界与上游相同：浏览器 Origin 校验，不是密码学来源认证。本机任意进程理论上可伪造 header，但用户仍需选槽确认。网站不可用时，本地 catalog/JSON 导入仍可用。

## 自动测试

各批次均做过 Ship/Playtest 构建和通用回归：

- candidate
- session
- core
- physics
- medical
- chip
- pump
- Ship

均通过；pump 偶发 flake，单独重跑通过。  
**UI、皮肤浏览器、trust/ban 页面、聊天页、host transfer 的实际游戏流程仍需人工验收。**

## 需要人工验收

1. **UI 共存**：旧右键/交易/背包/伤口/聊天/控制台与 Profile/Radial/Gamemode 互斥；不同分辨率、缩放和六语言。
2. **Trust/Ban**：五类交互权限、管理员/普通玩家、离线/改名、举报、解封、host transfer 继承。
3. **Skin**：旧 PNG 导入、双面、vanilla item、catalog 预览/下载/失败回滚、房主锁定、换场景。
4. **Chat**：医疗日志权限、连续操作合并、物品链接/未知 ID/超长输入。
5. **Host transfer**：跨层/带档/仅大厅、5 秒重连宽限、返回者、失败回滚、迁移后装备/世界/信任/封禁。
6. **P6.4d**：模式切换后规则恢复、TpDoors 主客权限、防回跳、存档恢复、迟加入/重连。
7. **P6.5d**：官方编辑器 ping/安装、Origin/Referer/header 拒绝、超大/错误 JSON、队列满、皮肤锁定、槽位选择/取消/失败回滚。
8. **P7**：LES/Steam native/headless 完全未做。

## 静音/防火墙

- 测试保持 Unity 音频启用，双端 48kHz
- Windows 只对测试 PID mute/音量 0，逐个回读
- 固定允许路径，未出现新防火墙弹窗
- PID 9196、CU_102_B/C 未操作

## 风险

- P6 是大型 UI/功能批次，自动回归不能替代实机 UI 测试。
- Host transfer 自动回滚依赖原主机仍在大厅且 Steam 接受所有权归还；失败时保留恢复档。
- P6.5d 采用上游同级浏览器 Origin 验证，但没有发布者签名；一键安装需人工确认和端到端测试。
- 未同步 P7；不要和正式稳定包混用。
