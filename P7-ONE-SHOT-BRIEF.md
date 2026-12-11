# P7 一次性实现任务（Codex）

## 目标

在**独立副本** `F:\cu-port\review\5.5.8-sync-base\build\5.5.8-preview1\p7-all`（下称 C）中，一次性实现 P7 已批准的 6 项。不要动原 worktree。

范围：

1. **无头服务器**：HeadlessLaunch / DedicatedConsole / 无相机运行 / 正常停机。
2. **无头音频**：只做进程内最小静音；不做完整 WASAPI。
3. **专用服务器设置 / OwnerPipe**：DedicatedSettings；OwnerPipe 接我们的准入。
4. **传输层**：5a1 收包契约、5a2 可靠发送失败处置、5b managed receive-only（默认关）。
5. **HostTransfer v3**：只补 debug map / 关闭时序 / owner 变化等定向保护，不移植上游 v2。
6. **构建/更新器**：普通 Fullgame wrapper/包清单核验；dedicated 打包/设置模板；不恢复 native 构建。

**明确不做**：

- `TogetherSteamIo` native helper / native 构建链。
- LES DLL / `ScavLiteEntitySystem` 线协议升级。
- 5.5.8 的“每连接拉空”、transport 级 `_held`、LES diff pacing。
- 上游 HostTransfer v2 替换 v3。
- 匿名 GameServer / 真正无 GPU / 跨平台专服。
- 永久修改 `boot.config`、无条件删共享存档、`ExitProcess` 当正常停机、WASAPI 改系统音量。

## 工作区

- C：`F:\cu-port\review\5.5.8-sync-base\build\5.5.8-preview1\p7-all`
- 上游 5.5.8：`F:\cu-port\review\upstream-5.5.8`
- 上游 5.5.6：`F:\cu-port\review\upstream-5.5.6`
- 原分支 worktree（只读参考，不要改）：`F:\cu-port\review\5.5.8-sync-base\build\5.5.8-preview1\worktree`

## 构建

每次完成一个子系统后必须编译，不能把错误堆到最后：

```powershell
cd F:\cu-port\review\5.5.8-sync-base\build\5.5.8-preview1\p7-all
pwsh -NoProfile -File .\build\p6-closeout-build.ps1 -Configuration PlaytestFullgame
pwsh -NoProfile -File .\build\p6-closeout-build.ps1 -Configuration ShipFullgame
```

两条都必须 0 error。构建产物在 `build\p6-closeout\<Configuration>\CasualtiesMP.dll`。

## 硬约束

1. **只改方法/局部，不整文件覆盖。** 保留 C 的自研实现：
   - HostTransfer v3（槽位/自动离房/权威状态/跨传输回滚）
   - Skins、P6、CUCoreLib
   - `PendingCharacterAdmission` / `CharacterReadyGate`
   - 存档槽/checkpoint、P1–P6 修复
2. **不改 wire，不改 NetworkVersion。** 传输修复是内部行为；只有 LES 才改 wire，本任务不做 LES。
3. **不引入 native 资产**，不改 csproj 的 `BuildSteamIo`/MSVC 目标。
4. **不运行游戏、不跑测试、不打包、不改防火墙/音频设置。** 只编辑代码 + 编译。
5. 新增功能必须默认关闭或只在 dedicated/显式入口启用，不能改变普通联机默认行为。
6. 无法完成/有风险的地方，写在 `P7-ONE-SHOT-NOTES.md`，不要静默跳过。

## 工作顺序（按此顺序做，全部尽量完成）

### A. 传输层

#### A1. 5a1 收包数组契约

文件：`ScavPrototypeMP/Net/SteamworksNet.cs`，`_Update_PollMessages()`。

- `ReceiveMessagesOnConnection` 要求 `ppOutMessages.Length == nMaxMessages`。
- 现在传固定 `_pollPtrs` + 较小 `take`，client 第二次循环可能长度不等。
- 修法：每次调用用长度精确等于 `take` 的数组（或按 `take` 切片），不要改变每帧 cap 语义。
- 保持 host 每连接 255、client 全局 256 的现有预算。

#### A2. v3 定向保护

文件：`ScavPrototypeMP/HostTransfer/LobbyHostTransfer.cs`、`HostTransferUI.cs`、`Compatibility/MultiplayerQuit.cs`。

参考 U58 的同类保护，但只补进我们的 v3：

- `NextLayer` 拒绝 `InDebugMap`（用我们现有的 `biomeOverride`/debug map 判定）。
- 关闭弹窗后的点击穿透、关闭后 `PreRunScript.Quit` 3 秒保护。
- 目标 owner 中途变化时提前中止，不要等到超时。
- 不替换 v3 的状态机、消息、returners、rollback。

#### A3. 5a2 可靠发送失败处置

文件：`ScavPrototypeMP/Net/SteamworksNet.cs`、`HostTransfer/TransferTransport.cs`。

- 当前 `SendThroughSteamSocketWithResult` 在 `k_EResultLimitExceeded` 时只记日志、直接丢包。
- 增加**每 peer 有界 FIFO**（只对可靠消息保序；不可靠可丢）：
  - 失败入队；后续可靠消息排在同一 peer 队尾，保持顺序。
  - 每帧 drain 预算；慢 peer 不阻塞其他 peer。
  - 字节/条数上限 + 超时；队列满/永久失败要回传上层，不能静默。
  - 保住 intro 首包；禁止无限重试。
- `CanSendCheckpoint` 必须把应用层队列字节也算进去，不能只看 Steam pending。
- 不引入 5.5.8 的 transport 级 `_held`。

#### A4. 5b managed receive-only（默认关）

文件：`ScavPrototypeMP/Net/SteamworksNet.cs` + 必要的新文件。

- 后台线程只做 `ReceiveMessagesOnConnection` + 复制到池化/预分配缓冲；dispatch 回主线程。
- 有界队列、per-peer 预算、会话世代、停机顺序。
- 默认关闭（配置/`--mp-net-thread`），可一局内回退；不在默认路径启用。
- 不改 wire；保留主线程 dispatch 顺序。
- 如果时间/上下文不够，先完成 A1–A3，A4 写清楚未完成部分。

### B. Dedicated / Headless

#### B1. d0 隔离/停机

文件：`Patches/SavesystemPatch.cs`、`Plugin.cs`、`ServerMain.cs`、`SharedMain.cs`。

- 增加独立 dedicated profile/存档根（CLI 参数，例如 `--mp-profile <name>` 或 `--mp-dedicated-profile`）。
- dedicated 启动不得删除普通玩家的共享 MP 存档；新建/读档必须显式。
- 有序停机：先保存、再停网络、再退出；不要 `ExitProcess` 作为正常路径。
- 进程互斥/单实例检查；失败可恢复。

#### B2. d1 运维附件

新增/适配：

- `DedicatedConsole.cs`：控制台/日志/命令/聊天镜像；窗口关闭走有序停机。
- `DedicatedSettings.cs`：settings.json 启动读一次 + 校验；热载可选；坏 JSON 不破坏大厅。
- 进程内静音：只对 dedicated 进程 `AudioListener` 静音；不做完整 WASAPI。
- FPS cap、ready 状态、`--mp-verifyhash`/`--mp-enforcemods` 参数解析。
- 不改变普通联机默认行为。

#### B3. d2 Steam / 门控

- dedicated 下禁用/短路 Skins 目录、网站桥 `127.0.0.1:27123`、P6 屏幕、相机/HUD、预览。
- 保留服务端必需处理：准入、权限、皮肤包验证/中继、聊天。
- 无本地身体的出生/换层/自动继续；参考现有 `WorldMP`/`ServerMain` 分支。
- Steam 大厅启动；不启用匿名 GameServer。

#### B4. d3 OwnerPipe / 菜单双开

- 新增 `OwnerPipe.cs`（loopback TCP，分帧、最大帧、握手超时、每帧处理预算）。
- `TryAcceptOwner` 必须接 `PendingCharacterAdmission`/`CharacterReadyGate`，不要直接 `ServerCreatePlayer` 绕过。
- 父子实例身份绑定、本机玩家角色、断线清理、与远程玩家共存。
- `HeadlessLaunch` 菜单入口：拉起子进程、参数、等待 ready；`boot.config` 启动前改、失败/退出恢复（不永久改）。
- 菜单入口默认不显示/可配置，首版不开放一键重启。

### C. 构建 / 更新器

- 检查 `CasualtiesTogether.csproj` Fullgame PostBuild 过滤：不得重复带 `com.rlabrecque.steamworks.net.dll`/旧 wrapper。
- 保持无 native 目标；不新增 `TogetherSteamIo`。
- dedicated settings 模板/打包清单/更新器保留用户设置（只改必要部分，不重写更新器）。
- 不执行打包；只保证构建与清单逻辑正确。

## 交付物

1. 代码修改（C 内）。
2. PlaytestFullgame + ShipFullgame 两条 0 error 构建。
3. `P7-ONE-SHOT-NOTES.md`：
   - 改了哪些文件/子系统；
   - 默认开关/CLI；
   - 已知风险/未完成项；
   - Captain 测试建议（2 实例、v3、dedicated、OwnerPipe、8 人）。
4. `P7-PROGRESS.md`：每完成 A/B/C 一块就更新，写清楚“已完成/未完成/阻塞”。

## 备注

- 这是“一次性交付”，不要按波次等确认；按 A→B→C 连续做。
- 如果某一块被现有接口/未知游戏 API 卡住，记录到 notes，继续下一块，最后统一列出。
- 不要修改原 worktree；不要运行游戏/测试/打包。
