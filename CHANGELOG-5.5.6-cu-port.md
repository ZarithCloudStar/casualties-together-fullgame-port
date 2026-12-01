# 5.5.6-cu-port 变更清单

基线：`5.5.5-cu-port-bugfix2`  
发布：`5.5.6-cu-port`（协议 `5.5.6-cu-port`）

## 一、上游 5.5.6 同步/移植

- **FriendThrow 推搡键扔队友**：F 键投掷、房规关闭、客户端预测、主机核对。
- **角色包发送计时**：移动 60Hz、看方向 30Hz、静止 10Hz；投掷时强制立即发。
- **字段量化**：旋转整度、缩放 0.01、物品 condition、建筑 HP 按峰值约 1%，并保护精确边沿。
- **物理追帧**：`Plugin.CapPhysicsCatchUp()` 把 `Time.maximumDeltaTime` 夹在 1～2 个 fixed step；`LocalWalk` 对本地站立玩家补偿移速/推力，最多 4 倍，>0.5s 不补偿。
- **Dune XP passive-skill 中继**：客机上报 STR/RES/INT 基础经验，主机只应用一次，避免 Dune 0.5 被二次减半。
- **物品释放**：held→loose 首帧权威位置修正，不再从捡起地点弹出。
- **楼梯/朝向**：远端跳过本地 `TryStepUp`，look 插值，修复楼梯翻转/朝向错乱。
- **容器/同步写**：容器锁死修复、`FixInvSync` 主机重写、同步写失败保护。
- **窄炮塔/蜘蛛 IK**：实验室窄炮塔、蜘蛛腿 pin。

## 二、我们额外修复/优化

### 出生与世界
- `NetBody has no SyncBody` 空异常修复。
- 客机 placement 缓存，等本地 body 绑定后再应用；主机等注册后下发。
- 修复客机卡“正在请求出生点”、断连后重连。
- 远距离地形 chunk 修复：跟随当前相机区域、替换过期请求、可靠有序下发。

### 方块/陷阱/战斗
- 方块 HP 主机权威：客户端保留即时反馈，主机按顺序发累计 HP/确认碎裂并控制掉落；修复 0% 后刷 100%。
- 远处圆锯片：主机验证客户端观察到的接触，应用原生磨损，并在视野外发布血量。
- 测试线动作修复：FriendThrow 单次 release pose、ragdoll 包校验、远端攀爬姿态。

### 蓝图/医疗/状态
- **蓝图 XP 全队共享**：使用蓝图给所有玩家 30 INT，Dune 0.5 正常结算。
- **蓝图 XP 新玩家补发**：迟入/重连按已使用蓝图补发，一次且不重复。
- **地图底部辐射/腿部伤害**：清理残留 hot/toxic `standingOn`；保留 `#if !FULLGAME` 去掉旧 postfix 的重复叠加。
- **精神抹除/空洞 buff**：按玩家清空 `RecipesHasCrafterBefore` / `clientCrafted`，修复 INT 归零后制作配方仍显示已制作。
- **抓缠草/抓缠菇**：专属 60Hz tip 通道，客机直接使用 host tip，不再速度外推。
- **水晶层加载**：状态请求立即响应、0.5s 重试、160 单位距离回退；状态响应 4～6 个一批、50ms 凑批、单包 ≤1200B；`CrystalStream` 按 2ms/帧预加载附近水晶。

### 合作者分支/PR
- **PR #3 实验室检查点**：`EndingLabObjects.SpawnCheckpointScene` 补 DOSPAWN；`WorldSnapshotTransfer.ClientLoad` 调用；`StartEscapePresentation` 清理本地表现标记；`EndingFlow.Escape` 手术门/逃逸状态。
- **together-nogce 选中修复**：建筑血量 ≥0 / 不可破坏建筑死亡特效保护、BagSleep `Using(item)`（无限绷带）、`CanStartWorkout` 锻炼闸门、实验室手术门 `entranceFading` 重置、逃逸 focused moodle、Lang zh-CN 回退、CJK 字体回退、Roster 不可用提示、es-ES/zh-TW remind key。

### 性能/配置
- **culling**：`SyncInfoPark=true`、`FarBody=true` 默认开启。
- **物理 `StepCap=true`** 默认开启。
- 结构批量预加载尝试后因主机注册/注销 churn 回退，未包含在最终包。

## 三、未解决/未包含

- 音乐延迟/变调/断音：未修；判断为共享播放缓冲 pitch 控制 + 主线程成批供应 + 无 jitter buffer。
- 部分布娃娃 local-owner 首身分离：仍需实测。
- Steam P2P 超时/重连：`Remote_Timeout` / `P2P_Rendezvous`，按网络/中继问题观察。
- 结构/物资箱加载仍走原流式注册，未做批量预加载。
- Steam 传输层多线程、CpuAdv、实体只发一次、完整吞吐 −80%：暂缓/未合。
- PR #3 已编译进发布包，但尚未在 test5 线做完整真人读档回归。

## 四、发布包

- 包：`CasualtiesTogether-Fullgame-5.5.6-cu-port.zip`
- 大小：3,323,496 bytes
- SHA256：`F27D5936439E9D9AC1EF78148100BD250F1210DB0057C0EB4F01816F7FCCA853`
- DLL SHA256：`0AEC52DB2E0BB943CE9BCF2644B63422503929A0F79A4A6DE364863B670FF315`
- 默认：`SyncInfoPark=true`、`FarBody=true`、`StepCap=true`
