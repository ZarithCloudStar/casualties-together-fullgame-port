# Steam 传输层多线程评估（2026-12-01）

- 当前包：`5.5.6-cu-port-test2`（主机实例实测）
- 当前主机：3 名玩家，`SyncInfoPark=true`、`FarBody=true`
- 结论：**暂不合并到主线**；先保留现有传输层，继续监测。

## 一、当前实现

文件：`ScavPrototypeMP/Net/SteamworksNet.cs`

- `TransportSteamworks.Update()` 在 Unity 主线程执行：
  - `UpdateTheIDDicts()`
  - `_Update_PollMessages()`：每帧 `ReceiveMessagesOnConnection`，有消息上限
    - `ClientPollCap = 256`
    - `HostPollCap = 255`
  - 一秒一次 `UpdateOneSecond()`：更新 ping/连接质量
- 发送：主线程直接调用 `SteamNetworkingSockets.SendMessageToConnection` / GameServer 对应接口。
- 没有独立 IO 线程、没有 native 辅助库、没有发送 pacing 队列。

## 二、上游 v5.5.6 的改动

上游同样文件约 **3004 行**，当前约 **2542 行**，新增约 **462 行**：

- `Thread _ioThread`：`TogetherSteamIo` 后台线程
- `ConcurrentQueue`：`_outNow`、`_outPaced`、`_flush`、`_incoming`、`_sendFails`
- 发送 pacing：按连接限速、pacing lane、发送预算
- `SteamIoNative.cs` + native `TogetherSteamIo.dll`（上游仓库 `ScavPrototypeMP/Native/TogetherSteamIo.dll`）
- 无 native DLL 时有 managed 线程 fallback

## 三、当前主机监测

主机（test2、3 人）：

| 指标 | 观测 |
|---|---|
| FPS | 102～108 |
| CPU | 47%～53% |
| GPU | 41%～49% |
| RAM | 20.7～21.0 / 31.8 GB |
| 传输错误 | 日志出现 1 次 `TransportSteamworks.Send: Could not send: k_EResultLimitExceeded`，对应玩家 ping 408ms 后断线/重连 |

判断：

- 主机帧率稳定在 100+，CPU/GPU 都未饱和，没有证据表明 Steam 传输层是当前主线程瓶颈。
- `k_EResultLimitExceeded` 只出现 1 次，且对应高 ping 客户端断线；更像客户端网络/发送缓冲问题，不足以证明需要整套 IO 线程改造。
- 当前 poll 已有每帧消息上限，避免单帧无限收取。
- 现有包没有 `TogetherSteamIo.dll`；合并需要同时引入 native 二进制、C 源码、P/Invoke、线程生命周期和打包变更。

## 四、结论

**暂不需要合并到主线。**

理由：

1. 当前 2～4 人场景主机 FPS/CPU 正常，传输层未成为瓶颈。
2. 上游改动大（约 462 行）+ native DLL，回归面覆盖连接、大厅、HostTransfer、重连、线程关闭。
3. 收益主要在高消息量/大 lobby/高丢包场景；当前没有足够证据。
4. 现有 `ClientPollCap/HostPollCap` 已限制单帧收包量，主线程不会被无限消息拖死。

## 五、什么时候重新评估

出现以下情况再开独立分支验证：

- 4～6 人以上大厅，主机 FPS 明显下降，且 `[frames] net` 尖峰与卡顿对齐
- `k_EResultLimitExceeded` 频繁出现
- 高 ping 客户端反复断线/重连
- HostTransfer/重连期间出现主线程长阻塞

届时的最小验证：

1. 引入上游 `TogetherSteamIo.dll` + `SteamIoNative.cs` + IO 线程/队列
2. 先只做接收线程，发送仍主线程；对比 `net` 峰值
3. 再做发送 pacing；长测大厅、重连、HostTransfer
4. 保留开关，默认关，确认稳定后再考虑默认开

---

## 六、Codex gpt-6.2-sol xhigh 复核（2026-12-01）

结论：**LATER**。当前主线继续用单线程；只有 profiling 证明 Steam 收包/拷贝反复造成帧尖峰时，才做“managed 接收线程 pilot”。

### 上游 v5.5.6 本身可见的阻断级问题

1. **native 发送背压常量错误**：`TogetherSteamIo.c:19` 把 `RESULT_LIMIT` 定义成 26，而 Valve `k_EResultLimitExceeded=25`、`Revoked=26`。真正 send buffer 满时走 log-and-free，可靠包也会被丢。
2. **native/fallback 队列不一致**：native push 失败转 managed 队列，但 native 启动时跳过 managed worker；这些包可能永久滞留。
3. **队列无硬上限**：native 接收环溢出会丢已收到的 reliable 消息；managed outbound/deferred/failure/pacing 队列也没有硬上限；主线程一次可能 drain 4096 条。
4. **线程关停不安全**：native stop 忽略等待结果并释放 worker 仍可能使用的状态；managed stop 忽略 join 失败；`KSteam.OnDestroy` 调 `SteamAPI.Shutdown` 前没有先停 worker。
5. **顺序/节奏风险**：host 按 SteamID 的大部分流量都进 pacing，包括 reliable control；immediate/deferred/paced 多路径可能改变提交顺序；`FlushNagle` 可能先于相关 payload；会导致位置抖动、ragdoll 晚到、投掷/容器状态延迟。
6. **native 加载/升级**：硬编码 `steam_api64.dll` 的 v012 导出和结构偏移；缺 helper/导出不匹配时可能留下“活着但不干活”的 worker。我们的 updater 目前没有 native helper 的安装/降级清理。
7. **Proton/Steam Deck**：Windows x64 native DLL 需要单独验证。

### 当前证据

- 3 人 test2 主机 102～108 FPS、CPU 47%～53%，没有主线程传输瓶颈的正向证据。
- 1 次 `k_EResultLimitExceeded` + 408ms ping 只能说明该连接发送缓冲压力/客户端网络差，不能证明需要整套 IO 线程。
- 现有 `ClientPollCap=256` / `HostPollCap=255` 已限制单帧收包；但需要把 Steam 调用、消息拷贝、游戏 dispatch 分开计时，才能归因 `[frames] net` 尖峰。

### 如果要做，最低风险路径

1. 先 profiling：3/4～6 人、join burst、世界加载，记录 p95/p99 receive/copy/dispatch/frame。
2. 只做 **managed receive-only pilot**，默认关；发送、callbacks、dispatch 仍主线程。
3. 队列必须有 byte/message 上限、每帧 dispatch budget、SteamID+session generation 校验；停 worker 前停止 poll，确认退出后再关句柄。
4. pacing 只在背压复发时做；控制/checkpoint 流量显式保序，checkpoint 统计要覆盖应用层+Steam 队列。
5. native 只有在可测出优于 managed 且 ABI/缺 DLL/Proton/updater 全过时才引入。
6. 保留回滚：默认关、失败下一局切回单线程、保留旧包和 updater manifest。

