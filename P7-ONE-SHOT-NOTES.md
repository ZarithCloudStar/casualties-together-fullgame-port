# P7 一次性交付说明

改动位于 `p7-all`。`PlaytestFullgame` 与 `ShipFullgame` 均使用指定的 `build/p6-closeout-build.ps1` 编译，结果为 0 error。ShipFullgame 更新 patcher 单独编译为 0 error。包清单、模板及程序集引用做了静态核验。游戏、测试套件与打包流程待 Captain 执行。

## A 传输层与 HostTransfer v3

- `Net/SteamworksNet.cs` 按本次请求的数量选用精确长度的收包数组。主线程路径保留 host 每连接 255 条和 client 全局 256 条的帧预算。
- `Net/SteamworksNet.cs`、`HostTransfer/TransferTransport.cs` 为每个 Steam peer 保留可靠发送 FIFO。Steam 发送缓冲满时排队，每 peer 最多 256 条、2 MiB，单条最长等待 10 秒。每帧每 peer 最多重试 8 条，按 256 KiB 字节预算处理，单条超过该预算时允许独占一次。队满、超时或永久错误通过连接清理和状态/会话日志报告。checkpoint 节流同时统计应用队列、Steam pending 和未确认可靠字节。客户端 intro 先提交到同一可靠路径，再允许后续业务消息。
- `Net/ManagedSteamReceive.cs` 提供可选的后台接收。每次只允许一个帧批次在途，按连接顺序收包，使用池化缓冲，每 peer 最多 1 MiB，并在主线程检查连接身份和会话世代、按批次顺序 dispatch。默认仍在主线程接收。显式加 `--mp-net-thread` 启用。会话内可在多人面板点 **Use main-thread Steam receive**，专服可执行 `net-main`。接收异常也触发该回退。
- `HostTransfer/LobbyHostTransfer.cs`、`HostTransfer/HostTransferUI.cs`、`Compatibility/MultiplayerQuit.cs` 在 v3 中增加 debug map 拒绝、关窗点击屏蔽、关窗后 3 秒的退出保护及 owner 变更检测。正常交接和回滚都等 Steam 报告预期 owner，再切换传输。

## B Dedicated / Headless

- `Net/DedicatedServer.cs`、`Net/DedicatedSettings.cs`、`Net/DedicatedConsole.cs` 实现 profile 锁、启动设置、Steam 大厅 ready 状态、运维命令、帧率限制与进程内 `AudioListener` 静音。专服默认开 private 大厅，30 FPS，最多 8 位玩家并启用文件哈希校验。独立的 Steam 大厅席位用于专服账号自身。
- `SavesystemPatch.cs`、`SaveSlots.cs`、`SaveCurrentLayerExit.cs`、`SpSaveSlots.cs` 将专服指向自己的存档槽和 checkpoint。专服可从玩家 checkpoint 生成存档根描述，玩家角色仍由各自文件恢复。停机等待世界或存档恢复稳定，写入并验证槽位，再关闭传输并退出 Unity。文件写入失败时保留进程以便重试。
- `Plugin.cs`、`ScavMultiplayer.cs`、`ServerMain.cs`、`SharedMain.cs`、世界和相机 patches、准入与 ready 路径保留 Steam 账号大厅、玩家准入、权限、聊天、远程玩家模拟区域及换层。专服隐藏主机 HUD 和预览，禁用本地玩家相机脚本，保留游戏 API 仍引用的相机壳和停用的初始化角色对象。皮肤目录、网站桥和 P6 屏幕走 dedicated 门控，皮肤上传仍执行现有包校验和中继。
- `Net/OwnerPipe.cs`、`Net/HeadlessLaunch.cs`、`Net/SteamworksNet.cs`、`UI/UIMainMenu.cs` 将已配对的父进程作为本机玩家接入子进程。随机 loopback 端口、双向认证、父 PID/启动时间和 Steam 身份绑定都在本地。分帧上限 1 MiB，有读写预算和 5 秒握手期限。intro 沿用现有校验，再由 `PendingCharacterAdmission` 分配临时 ID，角色确认后才晋升；本机玩家也必须 ready。父进程退出后，已 ready 的专服继续服务 Steam 客人，本机连接被清理。

### 启动和操作

独立专服示例。需在 Fullgame 游戏目录启动已登录 Steam 的 Windows 实例。配对菜单会自行启动同目录子进程。

```powershell
.\CasualtiesUnknown.exe -batchmode --mp-dedicated --mp-profile captain --mp-save-slot 1
```

| 参数或位置 | 行为 |
| --- | --- |
| `--mp-dedicated` | 启动独立 Steam 专服。Fullgame 的旧 `--mp-startserver` / `--mp-setserver` 也走隔离入口。 |
| `--mp-profile <name>` | 默认 `default`。目录为 Unity `persistentDataPath/mp_dedicated/profile-<name>`。同一 Windows 用户同时运行一个专服实例。 |
| `--mp-save-slot <1–5>` | 默认槽 1。`--mp-new` 或控制台 `new` 需要空槽；`--mp-load` 或 `load` 需要有效的已有槽位。二者都等待玩家准入及 ready；省略时停留在大厅。 |
| `--mp-verifyhash [0/1]`、`--mp-enforcemods [0/1]` | 启动时覆盖设置。仅写开关表示启用，也接受 `true` / `false`。 |
| `settings.json` | 优先读 profile 目录，其次读插件的 `Dedicated/settings.json`。可复制包内 `settings.example.json` 使用。启动只读一次；无效 JSON 使用 private 默认值并保留原文件。远程试跑可设为 `friendsonly` 或 `public`。 |
| `[Dedicated] ShowLaunchMenu = true` | 在 BepInEx 模组配置中启用 Steam 菜单的 **Launch dedicated lobby**。默认为 `false`。`LaunchProfile` 默认为 `local`。若 profile 设有密码，父窗口需填写同一密码。 |

控制台命令为 `status`、`lobby`、`new`、`load`、`save`、`say <message>`、`net-main`、`stop`。停服后可更新和重新启动。首版没有专服热载和一键重启。

## C 构建与更新器

- `CasualtiesTogether.csproj` 的 PostBuild 使用 `build/FullgamePackage.props` 排除 `com.rlabrecque.steamworks.net.dll`、`Steamworks.NET.dll` 与 `steam_api64.dll`，并将设置示例复制至 `BepInEx/plugins/Together/Dedicated/settings.example.json`。离线构建脚本直接用游戏的 Fullgame 托管 wrapper，`Directory.Build.props` 与原 worktree 的版本字段一致。
- `UpdateInstaller.cs` 在本机专服运行时延后更新。专服启动不消费共享更新 stage。更新 patcher 保留插件内的用户 `Dedicated/settings.json`，profile 内设置位于游戏更新目录外。在带游戏内置 Steam wrapper 的安装上，当前 patcher 会从插件目录清理旧 Steam 副本。
- 用干净的 Fullgame 发布暂存目录核对清单。此次使用离线 Roslyn 构建验证代码与 wrapper 引用，并读取 PostBuild 清单做静态核验。

## 已知风险和验收边界

- 同账号双进程的 Steam 初始化／回调、大厅可见性、专服场景换层、存档恢复和外部模组兼容性都需要实机验证。专服仍依赖 Unity 图形环境。`Camera.main` 保留为游戏 API 的兼容引用，渲染层为空。第三方模组或游戏自带 BepInEx 文件日志仍可能使用共享安装目录。
- Windows 关闭控制台窗口或注销时会给主线程有限的收尾时间。大型存档可能来不及提交。用 `stop` 验证正常可重试的停机流程；若没有任何当前层有效角色 checkpoint，专服无法生成可恢复的根档，停机请求会报告错误并保留进程。
- `boot.config` 在子进程 ready、启动失败或父窗口正常退出时恢复。启动阶段强制终止父进程时，存活的子进程会尝试恢复；双进程一起被强杀时，下次配对启动会尝试从同目录备份恢复。遇到第三方同时改写文件会保留原始备份并报错，供 Captain 核对。
- `--mp-net-thread` 通过主线程消费池化批次，可能增加一帧接收延迟，也仍需在主线程生成消息处理器拥有的精确长度数组。是否值得启用，以 8 人会话的帧耗时、排队和断线结果判断。

## Captain 验收建议

1. **普通联机双实例。** 先用现有入口建房、确认角色、ready、聊天、开局和换层。比较默认收包与 `--mp-net-thread`，在收包时回退。核对每次重连的 intro 顺序、角色不重复、普通存档槽行为和普通 HUD。
2. **v3 双实例。** 验证普通换层移交、带槽位移交、自动离房、提交后断线回滚和迟到 returner。debug map 下一层移交应被拒绝。关闭弹窗后在背景退出按钮位置点击，3 秒内游戏应保持打开；换 owner 或目标退出时应及时中止并保留已有快照。
3. **独立专服。** 用独立 profile 和空槽，以可见 Steam 大厅加入、确认角色和 ready，再命令 `new`。换层后保存并 `stop`，重启同一 profile 以 `load` 恢复。分别核对坏 JSON、重复实例、停机保存失败、无人时已有 checkpoint 的恢复，以及普通进程自己的存档和声音。
4. **OwnerPipe。** 从隐藏入口启用配对，确认子进程 ready 后原窗口必须经过角色选择和 ready。验证本机与远程 Steam 玩家同局、离线后本机重接、父窗口退出后远程继续，以及启动超时／失败／正常退出后的 `boot.config` 字节恢复。
5. **8 人。** 用 8 名普通 Steam 玩家跑基线，再验证 1 名 OwnerPipe 本机玩家加 7 名 Steam 玩家。覆盖集体进入新层、晚加入、一个慢连接与 checkpoint 并发、可靠积压超时，以及其余玩家的同步与聊天。记录两种接收模式的帧耗时、状态日志与掉线原因。
