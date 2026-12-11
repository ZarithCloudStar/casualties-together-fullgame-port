# Casualties Together 九人局性能评估

## 结论

- **以 C（P7）为实施基线，先削重复工作，再调发送节奏。** P 和 C 的角色发送、对象量化、客户端裁剪、区块同步、区块压缩助手、模拟范围和 `SendBudget` 相关文件逐文件比对一致。角色发送已经按 16/33ms 和自适应静止间隔节流，重合并价值低。第一批改动宜为块/流体直调、可靠性不变的父级缓存复用，以及能拆出瓶颈的埋点。随后优先验证同块重复压缩、流体无关收件人和近身补块绕过预算三条路径。证据：`ClientMain.cs:218–293`、`Extras/SendBudget.cs:12–33`、`SyncSystems/TilemapSync.cs:281–307,414–461,610–627`。
- **九人同区和九人分散要分别量。** 同区更易重复制作相同的包，分散会显著增加主机模拟并集并稀释流体轮转。两者都可能使上传或慢 peer 排队成为瓶颈。A 的低帧率与地图迟滞因果链有代码支撑，玩家实际遇到的「错位」根因与收益幅度静态无法确认。应区分未收到、等待应用、渲染未刷新、权威数据不一致。证据：`Optimizinator/Fixes/FixSimRange.cs:24–54,109–122`、`SyncSystems/TilemapSync.cs:281–302,452–461,711–760`。
- **保留近处及活动布娃娃 10Hz。** 先共享序列化和压缩，再按远且静止的对象小范围试 5Hz。Steam span pin 单独从 C 改，保留 P7 的可靠队列所有权和故障语义。接收线程默认继续关闭，按采样结果做开关对照。证据：`Player.cs:858,916–945`、`ClientMain.cs:1134–1149`、`Net/SteamworksNet.cs:3141–3237`、`Net/ManagedSteamReceive.cs:10–15`。

**口径。** P 为指定 `worktree`，C 为指定 `p7-all`，U56/U58 为两份指定上游。代码引用以各树 `ScavPrototypeMP/` 为根，未标树时指 C。九人局指 1 房主 + 8 客机，常规版默认上限为 6（`ScavMultiplayer.cs:83–88`）。本评估为静态源码核对，未执行游戏、测试、构建或打包。工作区有多个带 bugfix2 后缀的发布物，历史对照文档明确指 **5.5.5-cu-port-bugfix2**（`review/5.5.8-sync-base/5.5.6-CHANGES-vs-5.5.5-bugfix2.md:7–23`）。另有 **5.5.6-cu-port-bugfix2**，审计记载源分支 `test1-opt1`，并提到可关闭两项裁剪（`dist/PACKAGE-AUDIT-5.5.6-cu-port-bugfix2.md:25–26,50–53,71`）。历史文档能支持旧 5.5.5 发布线的描述，指定四树无法直接确认旧发布 DLL 的每个行为，也无法确认首次落在哪个提交。A 的历史断言应绑定版本。

## A 说法核对表

| 项目 | P | C | 判定与源码证据 |
| --- | --- | --- | --- |
| 客机移动 60、视角 30、静止 10Hz，发送时间戳 | 已有 | 已有，同 P | 对当前树说“每帧因为时间戳不更新”已过时。移动或未站立 16ms，目标变化 33ms，静止最低发送间隔是 100ms / `ServerPerformanceScale`，还有移动起停等提前分支。频率受客户端帧采样约束，实际运动在 60FPS 时可以近似每帧。时间戳在提交不可靠包后更新，不代表收到。P/C `ClientMain.cs:203–209,218–268,277–293`。U56 `ClientMain.cs:235–286`、U58 `ClientMain.cs:240–291` 两份都是 35/65ms，均更新发送时间戳，不能把这两份上游的常量称为 60/30Hz。 |
| `SyncInfoPark` / `FarBody` | 已有 | 已有，同 P | Fullgame 默认开启，纯客机适用，房主热点收益有限。旧测试线文档表述是 test2 **默认启用**。P/C `Optimizinator/OptimizerMain.cs:45–54,121–124`、`Optimizinator/SyncInfoPark.cs:39–91,145–184`、`Optimizinator/FarBody.cs:1,20–58,122–145`。两份上游也安装裁剪，U56/U58 `Optimizinator/OptimizerMain.cs:79–80`。 |
| 旋转、缩放、物品 condition、建筑 HP | 已有 | 已有，同 P | 对当前树说原始浮点照发已过时。常规 `SyncInfo` 旋转整度、缩放和 condition 0.01、建筑 HP 以历史峰值或 1 为基准取约 1% 步长。量化主要降低脏变频率，字段类型/线宽未因此普遍缩小。P/C `Net/ScavLiteEntitySystem.cs:850–870,924,1930–1939,1956,2029`。U56 同文件 `2011–2017,2035–2043,2107–2116`，U58 同文件 `2043–2052,2070–2078,2144–2153` 为同类策略。 |
| 房主每玩家 3×3 | 已有 | 已有，同 P | 对普通房主成立。九个互不相交的玩家窗口贡献至多 81 个模拟格，边界和重叠会减少，`SimKeep` 可再增加格子。P/C `Optimizinator/Fixes/FixSimRange.cs:24–54,109–122`。C 的 Dedicated 走 `SharedMain.cs:146–156,192–239` 的另一条范围路径，不能套 81；模拟格、32×32 同步块和流体模拟区是不同尺度，后者看 `SyncSystems/TilemapSync.cs:50–89,165–173`。 |
| `SendBudget` per-viewer | 已有回调 | 已有，同 P | LES 接口传 `NetPlayer`，实际策略只以它做空值判断。附近判断是任一玩家，远处一般 `SyncInfo` 按实体 ID/tick 每四 tick 放行一次；人体、人物携带、晶体、新鲜掉落有豁免。P/C `Net/Net.cs:687–695`、`Extras/SendBudget.cs:7–33`、`SyncSystems/ObjectSync.cs:165–188`。U56 `Extras/SendBudget.cs:8–14` 恒放行，U58 同文件 `14–49,52–65` 才有按 viewer 的热区及身体规则。 |
| 块和流体反射与压缩 | 仍存在 | 仍存在，同 P | 缓存的是反射方法对象及共用压缩器，不同请求仍各自 pack/deflate。块写头、坐标、长度体及发送均走反射，流体热路径写包走反射、实际发送在调用者。P/C `Optimizinator/ChunkWire.cs:31–96,132–149`、`Optimizinator/Fixes/FixChunkBlock.cs:34–54`、`FixChunkFluid.cs:38–57`、`FixUtilCompressDeflate.cs:24–54`、`SyncSystems/TilemapSync.cs:358–391,460–461`。 |
| 自适应区块计时、每帧队列额度、快照丢弃 | 仍存在 | 仍存在，同 P | 两个计时器都加自适应 delta，但纯客机流体更新分支为空，约 35ms 的周期流体同步是主机发起。队列额度 `max(字典人数/2,1)`，九人通常为每帧 4 项；还有独立快速路径。完整地形块和 `SetBlock` 在快照门禁期间丢弃；流体收包没有同一门禁。P/C `ClientMain.cs:203–209,762–765`、`Player.cs:813`、`SyncSystems/TilemapSync.cs:158–160,281–307,396–414,554–594,610–627,677–715`。 |
| Steam 每包 `ToArray()+GCHandle` | 直接发送有 | 即时发送仍有 | P `Net/SteamworksNet.cs:3052–3060`。C `Net/SteamworksNet.cs:3149–3174,3183–3206,3230–3237`，可靠 FIFO 非空直接做队列所有权复制，立即发送先复制再 pin，缓冲满时复用该数组入队。重试直接 pin 队列自己的数组。OwnerPipe/本地回环走各自路径。 |

## A 的改法逐项评估

### 1. 块和流体直调 | 先做

- **动手点。** 使用 `public static NetDataWriter Net.CreateWriter(in Enum msgid)`，另有 byte/ushort 重载与显式容量重载。使用 `public static void Net.Server_SendToClients(in DeliveryMethod delivery, in NetDataWriter writer, in knetid clientIds)`。它转给 `Server_SendTo`，通过 writer 的有效 span 分流至回环、LiteNetLib 的 `peer.Send(span, delivery)` 或 Steam 的 `SubmitSend`，Steam 单发仍经过 OwnerPipe。C 的普通压缩后备已这么调用。在 `FixChunkBlock.Try`、`FixChunkFluid.TryReplace` 与 `ChunkWire` 收起反射及装箱，先由 `chunkBlock/chunkFluid` 命中与回退计数确认反射路径实际走通，部署时的反射解析成功率静态无法确认。只保留受控的 pack/deflate 和 stock 前置回退。保留消息 ID、坐标顺序、`PutBytesWithLength`、交付方式、回环和统计。不要在已经调用发送后因异常再走 stock 重发。证据：`Net/Net.cs:218,865–905,916–938,1023–1040`、`Net/SteamworksNet.cs:3294–3311`、`SyncSystems/TilemapSync.cs:321–390`。
- **收益与交互。** 九人时预期少几十至更多次反射和短命对象，次数取决于实际补块量。直接好处是 host CPU/GC，线字节、观感和恢复逻辑沿用原值，帧时间改善幅度静态无法确认。流体周期路径每次只 pack 一个块再扇出，无八倍反射/压缩；近身单发可以另有重复。这一步沿用 P7、HostTransfer、Skins/P6 的传输入口和顺序，不接触接收线程。证据：`Optimizinator/ChunkWire.cs:65–95`、`SyncSystems/TilemapSync.cs:414–461,610–627`、`HostTransfer/LobbyHostTransfer.cs:208–226`、`Skins/MpSkinSync.cs:278–285,533–574`。

### 2. 压缩缓存 | 同区测量后推进，保持线格式

- **最小版。** 在 `FixChunkBlock.Try` / `ChunkWire` 缓存只读的压缩 payload。key 用当前世界代际、坐标、数据类型（地形/流体），每坐标保留当前一份，记录原始线字节用于精确比较。按需在主线程从当前格子打包，先比这 1024 字节，变了才重新压缩。64 位摘要可作加速预筛，命中仍可比原字节；无需每帧扫整个地图。八个客机同时需要一个未变块时理想为一次 deflate、八次投递。后续若改用 mutation epoch，须覆盖生成/直接写数组/快照/流体模拟路径，否则继续比较真实字节。现有 `SetBlock` 补丁按主机/生成/自动更新过滤，只适合提供脏提示。证据：`Optimizinator/ChunkWire.cs:11–13,132–149`、`Optimizinator/Fixes/FixChunkBlock.cs:40–54`、`Patches/WorldGenerationPatches.cs:238–244,269–290`。
- **拒绝直接以 `Server_ChunkHashes` 为缓存真值。** 它是懒填的报告对账临时网格，LateUpdate 清空；协议 hash 对 ushort 两字节做 FNV 后折成 uint，再混入非零计数，发送只取每格低字节。它既可能同帧滞后也可能碰撞。高位 tile ID 导致 hash/线上块无法一致的风险已存在，是否有实际 ID 超过 255 静态无法确认，若出现应单列协议兼容缺陷。证据：`SyncSystems/TilemapSync.cs:295,332–350,470–505,734–755,799–814`、`Optimizinator/Fixes/FixChunkHashes.cs:58–65`、`Optimizinator/ChunkWire.cs:132–139`。
- **所有权和失效。** 在场景/世界生成回调及断线、换层、快照发布/重置、HostTransfer 迁移时失效，世界对象或数组换引用也要防止复用；按字节与条目设上限，优先淘汰久未使用项，流体另设更小窗口并按收益决定。每次发送临时构造 writer，或在一次同步分发中共用一个从构造到所有调用返回都不修改的 writer。P7 排队保存独立的整包 `byte[]`，并没有持有 `NetDataWriter`；OwnerPipe 负责复制帧。不要把 writer、共享 Raw 或池化数组借给异步消费者。缓存命中仍由每个 peer 自己验证/发送，不能代填 `known_chunks`。证据：`SyncSystems/TilemapSync.cs:208–216,350–354`、`Compatibility/WorldSnapshotTransfer.cs:63–69,165–185,419–434`、`HostTransfer/LobbyHostTransfer.cs:812–917`、`Net/SteamworksNet.cs:3152–3174`、`Net/OwnerPipe.cs:64–76,231–237`。
- **收益边界。** 同区补块可省 pack 后的 deflate 和输出分配，减少帧尖峰并间接缩短恢复。分散或频繁变化的流体命中率可能低。压缩复用本身不减少发送扇出和字节，Skins/P6、快照继续走原传输。共享 deflate 原来已复用 codec 且带锁和重入保护，仍会复制精确长度的输出。证据：`Optimizinator/Fixes/FixUtilCompressDeflate.cs:24–54`、`SyncSystems/TilemapSync.cs:460–461`、`Net/SteamworksNet.cs:3305–3311`。

### 3. 真实时间报告、队列背压与快照 | 同一阶段，分开开关

- **真实时间只用于到期判断。** 现有 0.25s 是中心变化的最短报告间隔，1.061102s 是中心不变时的周期；一次可靠报告做 64 次 32×32 hash，服务器再验并重排。以单调真实时间给重点窗口设最小间隔，稳定区维持低频并加抖动，不补发漏过的周期。`force` 从世界生成可绕过节流，须接入同一个调度器，快照等待时合并成一个待重对账。若当前 scale 为 0.5，直接改真实时间可以使报告频率翻倍；64 项 × 8 peer 理论上可同时产生 512 个逻辑候选。客户端低帧率也无法保证定时准确。优先做每 peer 最新中心合并、最小接收处理间隔和背压，随后再开启真实时间。证据：`ClientMain.cs:203–209`、`SyncSystems/TilemapSync.cs:158–160,540–594,767–826`、`SyncSystems/WorldMP.cs:752–777,797–803`。
- **发送预算按时间、字节与 peer 并行约束。** 拒绝队列长度 >64 就翻倍。当前距离优先已有，但每次报告 `RemoveAll` 并重插，`FindIndex/Insert` 与头部 `RemoveAt(0)` 都搬移数据。按 peer 保留最新候选，以 (peer, chunk, epoch) 去重；近身 `Server_CheckPlrPosChunk` 的可靠地形及配套流体纳入同一预算并给脚下/落点保留小配额。优先近处，再跨 peer 轮转及按等待年龄提权。每帧主线程时间达到配额、全局字节额度耗尽，或 peer 传输积压过高时停止提交，空闲帧可有限补发。起点可试 0.5ms/帧、每 peer 4–8 个逻辑待发重点块、少量可撤销的预取，须基于基线调整。缺失块在发送前复核当前世代、位置及新报告；工作量超出上限时淘汰远处请求，下一次对账继续发现。证据：`SyncSystems/TilemapSync.cs:281–295,601–627,780–826`。
- **区分待发、传输提交、客户端验证。** 现有 `known_chunks` 是提交尝试后记账，`Net.Server_SendToClients` 返回 void。第一版可在服务器用应用层计数限制批次与在途估计，报告 hash 是最近实测收敛信号；借 Steam 每 peer pending 状态与 P7 FIFO 深度做低优先级限流，LiteNetLib/OwnerPipe 采用各自的发送指标或保守上限。客户端只维护最新待发报告并以超时退避，不把可靠提交成功当 ACK。若要准确限制在途并判断版本，第二版加按连接能力协商的报告序号/区块 ACK，无协商走原协议。不要从通用 FIFO 移除地图包或提升其顺序，HostTransfer、快照、Skins/P6 控制流需要容量和时序。可靠地图块一旦进 native/P7 FIFO 即按原语义排队，应用层只能提前少投或取消尚未提交的预取。证据：`SyncSystems/TilemapSync.cs:350–354,594,780–826`、`Net/Net.cs:308–350,916–938`、`Net/SteamworksNet.cs:2871–2880,3141–3225`、`Net/OwnerPipe.cs:64–94`。
- **快照选丢弃旧包 + 新对账。** 快照应用成功、交回世界且地形可读后，合并触发一次当前中心的 hash 报告，留最短间隔与退避。现有世界生成完有强制刷新，但每个快照/HostTransfer 过渡时序是否都覆盖，静态无法确认。当前快照在 Applied 后先发 ACK，再走出生和完成生成。不要只在 Applied 翻转时立即发送，应等当前世界可读取且位置锚点就绪，复用现有完成路径去重。地形整块及 `SetBlock` 的门禁继续使用，对未同样拦截的流体检查是否需要世界就绪/快照门禁和解禁后的最新流体补齐（恢复代码在对象初始化后还会重载一次快照流体，重点是不可靠包跨过快照的到达顺序）。不要存包等解禁回放：旧包缺少世界代际和块修订，校验 payload hash 只验证内容，无法验证比快照更新。若抓包证实有解禁后晚到的旧包，补同会话/世界版本与单调块修订或快照后的确认屏障，区分旧协议回退；可靠地形全量与增量保持提交顺序，不可靠流体若需强时序则另加版本。证据：`SyncSystems/TilemapSync.cs:677–760`、`ClientMain.cs:762–765`、`Compatibility/WorldSnapshotTransfer.cs:25–28,218–249,309–324,419–469`、`SyncSystems/WorldMP.cs:797–803`、`Patches/WorldGenerationPatches.cs:297–310`。
- **恢复和风险。** 这组改动的目标是缩短首个可用近块和整窗收敛，限制慢 peer 对可靠控制业务的挤占；可能使远块恢复稍慢。主机过载时用最近优先和有界积压稳定工作量。快照恢复、慢网和跨层优先验证，不能依据房主掉帧直接认定碰撞/坐标映射故障。诊断带世界代际、本地/主机块坐标与内容摘要，记录收到、应用与重建节点。证据：`SyncSystems/TilemapSync.cs:534–537,714–760,780–826`。

### 4. `SendBudget` 父级缓存 | 小补丁先做，命中条件要严谨

- Tracker 有 `_heldParent`、`_held`、`HeldByBody()` 和 `NoteCarry()`，也有附近/可见/模拟范围缓存。优先在 `ObjectSync.cs` 暴露 tracker 的持有判定，仅当 tracker 与 `SyncInfo.go` 一致时复用，未就绪或失配保留原查询。仅比立即父级会漏掉袋子/插槽的祖先改挂和失效。最小安全做法是对祖先可能变化的路径保守失效，若无法覆盖所有挂接路径，先只在同一 LES 序列化批次内按实体复用，或对有疑义的嵌套层级回退。拾放、背袋、拖拽、重生换身、断线和注册重绑要覆盖。保持 `HasPublishedFreshDrop` 长豁免及 baseline 原行为。证据：`SyncSystems/ObjectSync.cs:126–135,165–212,237–254`、`Extras/SendBudget.cs:7–33`。
- 收益是重复父级遍历的 host CPU，并可能少一些组件查询开销，带宽、画面和队列行为应一致。另有 `SyncInfo` 自身的查询和 raw pose 与量化值比较的多余工作，单独处理：在 `PoseDirty` 与写入共享相同量化规则，保留所有物理、容器与液体变脏判断。涉及 Skins/P6 的对象或换身时用现有生成/挂接生命周期，保持权威对象和外观骨架逻辑。接收线程和 FIFO 无需修改。证据：`Net/ScavLiteEntitySystem.cs:1785–1793,1853–1875,1916–1956`、`Skins/MpSkinSync.cs:278–285,1077–1111`。

### 5. 九人统一布娃娃 5Hz | 暂缓

当前 `Server_SendRagdollPackets` 是每观察者对半径 40 中非站立、非背负、符合自视角所有权规则的身体发送，站立行走根状态来自其他同步。10Hz 到 5Hz 理论上使这一流的发送次数和重复 limb 序列化约减半，只有把邻域扫描也降频才会少扫描；切掉其他每玩家工作具有不同副作用。保持 `SlowButFastUpdate` 的 LES Group3 控制与姿态节流分离。现有会根据距离阈值做 limb 位置/速度修正，独立 Unreliable 包受实体版本/tick 和姿态状态校验，不能依据 LES 同步变量的插值推出画质无损。调整会影响显示和纠偏，未压测无法量化。P7 控制包顺序、身体初始化与 Skins/P6 绑定仍走现有路径。证据：`Player.cs:858,916–945`、`ClientMain.cs:309–371,1134–1149`、`Net/ScavLiteEntitySystem.cs:170–175,791`。

### 6. Steam span pin | 独立后续阶段，仅基于 C

- Valve 开源实现的 `CSteamNetworkConnectionBase::APISendMessageToConnection` 在调用内分配 native message 并 `memcpy` 后才提交。C 两个 Steamworks.NET 接口接收 `IntPtr`，现有实现本来就在调用返回时释放 pin。具体游戏随包闭源运行时内部实现静态无法确认，合并前以 Fullgame 客户端 API 和 SteamGameServer API 各自做发送后立即改写源缓冲/复用 writer 的字节验证。参考 [Valve 开源实现 1863–1882](https://github.com/ValveSoftware/GameNetworkingSockets/blob/master/src/steamnetworkingsockets/clientlib/steamnetworkingsockets_connections.cpp#L1863-L1882) 和 [Steamworks 发送接口](https://partner.steamgames.com/doc/api/ISteamNetworkingSockets#SendMessageToConnection)。
- 最小改 `SubmitSend/SendNative/EnqueueReliable`。对立即调用在 unsafe `fixed` 内从 `ReadOnlySpan<byte>` 获取指针，只在 P/Invoke 动态作用域使用；对数组切片、栈内存及 native span 都按首元素和有效长度处理，禁止用数组取回假设或跨调用保留指针。现有项目开启 unsafe 和最新语言模式。空 span 在入口显式处理：盘点是否有零长度探针，普通协议包至少有消息 ID；对非法空包沿现有失败语义返回，若确有兼容需求采用显式零长分支并验证两接口，勿对 null 指针盲发。证据：`CasualtiesTogether.csproj:13–14,158–169`、`Net/Net.cs:865–882`、`Net/SteamworksNet.cs:3149–3174,3230–3237`。
- FIFO 已有头时可靠包直接入队并复制一次。立即发送收到可靠 `LimitExceeded` 时从仍有效的 span 复制一次，接受后由队列拥有，重试 pin 队列数组，不再次分配。其他可靠错误按 P7 标记并走断开/迁移回调；不可靠仍按原策略丢弃并限频日志，C 的日志只要 peer/result，无需为失败日志主动复制 payload。保留原 flags、每 peer 顺序、额度、deadline、Kick/重连与 OwnerPipe 路由。预期降低成功 Steam 包的托管分配/CPU，native copy 与线流量仍在。不要改 `--mp-net-thread`、用 `SendMessages` 改所有权，或以 P/U56/U58 整个传输文件覆盖 C。证据：`Net/SteamworksNet.cs:3141–3225,3270–3318`、`Net/ManagedSteamReceive.cs:10–15,93–125`。

## B 的两个顾虑

**布娃娃观感。** 担心成立，近处翻滚、撞击、高速下落、拖拽、醒来等场景在 200ms 间隔下可能有更大纠偏，丢一包会把间隔进一步拉长。先在 `Player.Server_SendRagdollPackets` 保留 10Hz 的全部资格，按本次采样批次的 (netId, entityVersion, serverTick) 共享已序列化压缩姿态，按各观察者资格投递。按客户端仍使用同一 tick 且只给每 viewer 发送一次；同 tick 中若存在姿态切换，宜集中主线程采样一次后一并投递而非跨任意回调复用陈旧结果。再 A/B 比较 10Hz 与仅远且静止 5Hz（例如 30–40 距离，活动/距离双滞回、至少连续 0.5s 安静才降，进入近处、唤醒、交互、所有权变化立即复位补一帧）。保留近处、运动中、刚进入兴趣区、跌落/拖拽/战斗、被强制服务器拥有的自身体及观战/检查目标 10Hz。按 viewer/body 记录最后发包时刻，远处定期保底。比较近处姿态更新间隔、客户端 limb 校正量和盲看录像，连同 host 序列化 CPU。证据：`Player.cs:916–945`、`ClientMain.cs:326–371,1134–1149`、`Optimizinator/FarBody.cs:47–58`。

**同区交接。** 服务端的地形和流体已从全局数组取，客户端也将同步块写入现有数组，块内容相同会跳格子写入、没变化就跳渲染更新。同区跨玩家已有共享的权威数据；重复开销在打包、发送、对账或睡眠唤醒及渲染环节。A 的缓存解决第一个环节，B 可再合并同坐标的待发工作并对需该版本的玩家分别投递。客户端局部窗口移动时应复用**自己**当前世界内重叠的格子及有效已应用状态，拿自己的现值 hash 与 host 对账，绝不能以另一玩家 `known_chunks` 代替。当前同 hash 已跳过全量发送；可减少重叠 hash 重算，但先证明各直接写入路径可维护本地 dirty/version，或用更新后的实测 hash。重连、换主、换层、世界/快照更新清掉验证状态，空洞或超时重新请求，以最新权威块填补；客户端缓存和主机重用 payload 都要允许不同玩家实际内容分叉。证据：`Player.cs:81–106`、`SyncSystems/TilemapSync.cs:189,554–594,622–627,727–760,782–826`。

模拟格和渲染激活是另一层。主机可暂存玩家窗口的中心与引用计数，只处理真正的并集进出，远处玩家交接重叠格时保持热状态。收益取决于是否测到大量重建、休眠/唤醒；现有每帧清表再 stamp，`ChunkSleep` 还有单独的唤醒预算。需保留当前格仍被其他玩家、`SimKeep` 和 Dedicated 路径覆盖等条件。若实现渲染复用，只复用同一客户端当前世界的 renderer/mesh 状态并仍对变更标脏，异常时刷新网格，避免格子有正确数据但图面出现空洞。证据：`SharedMain.cs:216–250`、`Optimizinator/Fixes/FixSimRange.cs:32–54`、`Optimizinator/ChunkSleep.cs:99–103,140–151,199–265`、`Optimizinator/SimKeep.cs:44–76`。

## 漏项与更简单的削减点

| 漏项 | 影响和第一步 |
| --- | --- |
| 流体固定速率全员广播 | 九人分散时主机每轮去重 3×3 邻域并集，只选一个块发送给所有客机，八份上传且远处客机也解压写入；并集大使每个近区的重访更慢。先在 `FluidTilemapSyncUpdate` 一次建立 坐标→实际相关 viewer，以带年龄的轮转发送，按需保留脚下和向下预取安全区，验证移动和液体互动。必要时给新进入者立即发当前状态，保留未验证回退。该改动比先做跨帧流体压缩缓存更直接降扇出。证据：`SyncSystems/TilemapSync.cs:414–461,677–705`。 |
| 身体邻域和 LES 组扫描 | `GetBodiesInRadius` 每次扫描全部 `NetBody.all_instances`，包括 NPC 等；每个 `ScavPlayer` 在同一个 0.1s 回调里还遍历所有 `SyncBody` 关闭 Group3，且 host/未加载玩家也会走扫描。先检查 `visiblebodies` 消费点和组生命周期，再将仅发送所需半径扫描放到已加载远端路径。确认组重设语义后，把“关组”移到 viewer 加入/baseline 或实体产生/版本变更的生命周期，并检验重连与 ID 复用。仍贵再考虑按模拟格索引身体，主线程按玩家精确筛 40 半径。证据：`Player.cs:858,916–945`、`Content/NetBody.cs:277–284`、`Net/ScavLiteEntitySystem.cs:170–175,791`。 |
| 健康、身体、实体的复杂度 | 经典 `HealthSync` 按身体制作并压缩一次后全广播，痛药状态已批量；故上传仍是 viewer×身体，上游健康序列化不能一概说每 viewer 重做。布娃娃实际按 viewer×可见身体重新制作，LES 回调确按 viewer 过滤但一般 `SyncBody` 放行，身体参与模拟与发送是另外两笔耗时。若身体或健康仍主导，先给低争议信息做收件人订阅，所有者、医治方、伤病 UI/观战订阅、确认和首次基线保留，切入时全量刷新；禁止全局照搬 U58 的节流，LES ACK 越过一次重要状态后可能永久丢边沿。证据：`SyncSystems/Medical.cs:2889–2930,2968–3005,3085–3089`、`Extras/SendBudget.cs:20–33`、U58 `Extras/SendBudget.cs:14–49`、`Player.cs:930–945`。 |
| 模拟与纯客机裁剪 | 九人分散时格内物理、AI、流体和物品的成本由活跃面积及密度决定。Pure-client 裁剪在近身/交互状态有豁免，同区客机仍会有大量可见对象；不能据此推断主机已充分裁剪。记录并集、活动物理体/AI、唤醒预算耗尽与就绪时延。保持 `SimKeep` 的抛掷/钩爪/点燃物例外、ChunkSleep 的延迟唤醒与 IK/蜘蛛/抓人植物门禁；先量每种成本，再决定变更窗口维护或布置热路径。证据：`Optimizinator/SyncInfoPark.cs:69–109`、`Optimizinator/FarBody.cs:47–58,122–145`、`Optimizinator/Fixes/FixSimRange.cs:52–53,70–89`、`Optimizinator/ChunkSleep.cs:99–103,199–265`、`SyncSystems/TilemapSync.cs:50–126`。 |
| 度量粒度及慢 peer | `FrameBuckets` 是 verbose 日志的 avg/peak/调用数，方法间可能嵌套，不能直接相加，也不能区分收包、解包、dispatch、deflate、LES 发送、真正的网线吞吐。Optimizer 定期输出计数，默认 160 秒，活动面积与 per-peer 队列年龄需新增。Steam 代码请求 native 发送缓冲 1MiB，实际生效静态无法确认。C 还有 256 消息/2MiB 的 per-peer 可靠 FIFO、10 秒 deadline，每轮最多 8 消息/256KiB 限额（首个大包可超该轮字节限额）。LAN 带宽、Steam relay/真实上行饱和、慢 peer、发送复制要分别看。勿通过加大缓冲掩盖排队和旧包。证据：`Extras/FrameBuckets.cs:38–109,113–199`、`Optimizinator/OptimizerMain.cs:40–47,121–130`、`Net/Net.cs:308–350`、`Net/SteamworksNet.cs:1936–1949,2871–2880,3141–3225`。 |
| 线程与主线程上限 | `--mp-net-thread` 默认关，开后只搬 Steam poll / native-to-managed copy，dispatch、游戏/Unity、LES 和发送仍在主线程。每批最多一在途，存在一帧或更多额外等待及拷贝/批次成本，线程失败有回退，不能靠人数直接开启。若压缩在削重复后仍占主线程，主线程捕获独占的原始字节和代际/块版本，独立有界 worker codec 只做 deflate/纯 hash，主线程校验代际与内容版本或重比原字节再写包/发包。优先级与队列维持在应用层，过期任务丢弃或重新取样，不能进入旧世界的 P7 队列。避开共享 `ChunkWire.Raw` 和 codec 锁，以及 Unity 对象和主线程 gameplay。主机主要受哪个线程约束静态无法确认。证据：`Net/ManagedSteamReceive.cs:10–15,57–89,93–138`、`Net/SteamworksNet.cs:2559–2634`、`Optimizinator/ChunkWire.cs:11–13`、`Optimizinator/Fixes/FixUtilCompressDeflate.cs:24–54`。 |

## 推荐顺序与改法

| 阶段 | Captain 可执行的最小改动 | 开关/回滚和放行条件 |
| --- | --- | --- |
| O0 基线，可立即准备 | 从 C 记录 1+8 的同区、分散、进入新区域、密集倒地、晚进/换层、慢 peer 场景。对 `Net.DoUpdate`、传输、`WorldChunkSync.LateUpdate`、`FluidTilemapSyncUpdate`、`SlowButFastUpdate`、健康/LES 分桶，拆序列化与发送。证据：`Extras/FrameBuckets.cs:113–199`、`Net/Net.cs:735–750`。 | 采样可关且日志成批。先取 C 无性能补丁、Steam 接收线程关闭的基线，P 仅作代码及数据对照。 |
| O1 快赢，可立即实施 | `FixChunkBlock.Try`、`FixChunkFluid.TryReplace`、`ChunkWire` 直调；`SendBudget.Keep` + Tracker 缓存做具备失效/回退的等价复用。标清 `PoseDirty` 量化对齐另一个小提交。证据：`Optimizinator/ChunkWire.cs:65–95`、`Extras/SendBudget.cs:20–33`、`SyncSystems/ObjectSync.cs:194–212`。 | 压缩复用沿现有 `Memory.CompressPooling` 可回退至 stock，父级缓存单提交撤销。验证线格式、交付方式、拿放/拖拽及坏网重连；CPU/分配收益用 O0 对照。 |
| O2 区块与背压，按 O0 落量 | `TilemapSync` 近身和对账统一调度，按 peer 去重与预算、快照后一次重对账。独立加同块内容缓存与相关 viewer 流体扇出。主机接受端先行，最后开真实时间客户端计时；旧 peer 保留既有数据格式。证据：`SyncSystems/TilemapSync.cs:281–307,396–461,540–627,711–826`。 | 分开配置缓存、调度、流体兴趣区和真实时间，默认按灰度逐个开。以同区压缩次数、分散上传/流体年龄、关键地图收敛和慢 peer 控制消息延迟验收。拒绝队列 >64 翻倍。 |
| O3 布娃娃与收件人，等分项数据 | `Player.SlowButFastUpdate/Server_SendRagdollPackets` 优先做资格扫描和共享包，保留 10Hz。明确仍是主要瓶颈才实验远静 5Hz。再按证据考虑 LES/健康订阅。证据：`Player.cs:916–945`、`SyncSystems/Medical.cs:2889–2907`。 | 分别开共享、远静节流，保留一键恢复原路。验近身观感、肢体误差、强控与倒地转换；不做全局九人 5Hz。 |
| O4 传输与 worker，等分项数据 | 若成功即发 copy 的 GC/CPU 占比突出，单独在 C 的 `SubmitSend/EnqueueReliable/SendNative` 实施 span pin，可与 O2 独立排期。若热点在 Steam receive，先单测现有接收线程开关；若热点仍在 deflate，再试独立 worker。证据：`Net/SteamworksNet.cs:2559–2588,3149–3237`。 | span 与压缩 worker 独立开关，接收线程继续启动参数控制。按 Fast path/本地 FIFO 重试/同步与线程 receive 组合验证。合并只提取方法级差异，保留 C 的 P7 生命周期、HostTransfer、Dedicated/OwnerPipe 和 P6 代码。 |

## 验收指标

- **可比基线。** 相同主机硬件/像素设置、世界和路线、8 个客机、主机角色与 NPC 密度相近，至少三次成对采样，预热后分稳态及启动/晚进/换层窗口。记录 host 帧时间 p50/p95/p99、最大尖峰、主线程/渲染线程、TPS 和固定步数、GC 分配每帧/每秒和停顿。按 `FrameBuckets.cs:38–109,113–199` 的现有粒度扩展，不以均值 FPS 判定。
- **块、流体和地图。** 每秒报告数、处理 hash 次数、唯一坐标与请求重复率、pack/deflate 耗时、缓存命中/内存/淘汰、快照丢包与解禁到首次对账。记生成/跨块/换主/换层后首个近块可用及整个兴趣窗 host/client 内容收敛的 p95，另记流体最近采样年龄、应用与 renderer 更新。在稳定网络无持续空洞、无旧 epoch 写入，可靠增量顺序正确，慢 peer 的队列字节及最老年龄有界。证据：`TilemapSync.cs:281–307,460–461,677–826`、`WorldSnapshotTransfer.cs:309–324,419–434`（完整相对路径见上文）。
- **网络与可靠性。** 各 peer 各消息类型的包数、字节、应用待发/Steam pending、FIFO 峰值/年龄、`LimitExceeded`、不可靠损失、重试和断连，区分应用提交字节和实际上行。覆盖 Steam listen host、Dedicated/OwnerPipe、LiteNetLib、可选接收线程开关、慢 peer、突发快照、HostTransfer v3 成功/失败回退、Skins/P6 外观清除/更新和客户端重连。FIFO 的内容、顺序、所有权与 deadline 等价，健康/姿态最新版本仍可收敛。证据：`Net/SteamworksNet.cs:3141–3237`、`Net/OwnerPipe.cs:64–94`、`HostTransfer/LobbyHostTransfer.cs:812–917`、`Skins/MpSkinSync.cs:278–285,533–574`。
- **放行标尺。** 先用同配置重复运行定出波动区间。建议 O2 主场景以 host 帧时间 p95 或近块恢复 p95 至少下降 10% 为候选门槛，另一个指标及 p99 如超出基线波动则回退。纯直调看 wire 等价和分配减少。布娃娃近处保留 10Hz，忙时近处包间隔、校正量及盲看评分不劣化；只在远静节流带来可测收益时启用。数值为建议门槛，实际收益与最优预算静态无法确认。

## 风险

- **版本与因果。** 上游软件版本、旧 bugfix2 发布物、P/C 的协议分支是不同证据来源。保留现有消息 ID、字段编码和传输路由。任何 epoch、revision、ACK 或流体兴趣范围改动要用独立开关，协议变更需协商回退。地图故障真实根因、接收线程收益、游戏的实际主线程占比、旧发布 DLL 包内行为静态无法确认。证据：`SyncSystems/TilemapSync.cs:569–594,677–760`、`Net/ManagedSteamReceive.cs:10–15`。
- **覆盖与时序。** 世界更替、块失效、同坐标跨层、快照 ACK/增量竞态、脏块来源遗漏和 writer 所有权是主要正确性风险。把调度、缓存、频率、线程拆开，复用同一份测试场景做回归判断。若有可靠发送故障，从应用层减少地图提交，沿 P7 明确失败和迁移回调，避免积压溢出导致断线。证据：`Compatibility/WorldSnapshotTransfer.cs:218–249,419–434`、`Patches/WorldGenerationPatches.cs:269–310`、`Net/SteamworksNet.cs:3167–3225`。
