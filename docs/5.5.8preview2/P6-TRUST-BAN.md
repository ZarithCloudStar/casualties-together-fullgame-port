# P6.2 Trust 与 P6.3 Global Ban

## Trust

`trust list` 在本地控制台显示在线身份和已存记录。用 `trust <SteamID64|持久ID|唯一在线名> <trusted|neutral|untrusted|forget>` 改记录。在线名只用于找到当前玩家，保存时使用解析出的身份。清除记录后可重新套用好友或 KnownPersons 的默认信任。数据保存在游戏的 `Application.persistentDataPath/mp_trustlist.json`。

在 `BepInEx/config/CasualtiesMP.cfg` 的 `[Trust permissions]` 中分别设置 `Bite`、`Throw`、`Feed`、`Carry` 和 `Treatment`。每项可选 `Everyone`、`TrustedOnly` 或 `Nobody`，默认 `Everyone`。显式 `untrusted` 拒绝这五类操作，显式 `neutral` 不享受好友自动信任。Steam 好友默认可作为信任来源，特权 KnownPersons 的自动信任可单独启用。管理员身份本身不绕过被交互者的设置。

被交互者把权限发给当前主机。主机按请求发送者和目标的身份检查，再给各客机发送该客机可执行的权限，用于本地入口提示。原有清醒喂食、咬击确认、距离、物品和伤口验证继续生效。直接连接沿用现有名称衍生身份，因此改名或同名无法提供 Steam 身份等级的保证。兼容旧端时，未收到权限的远端采用原有允许行为。

## Global Ban

- `globalban <SteamID64> <reason_with_underscores> [offline_name]` 新增或更新条目。原因中的下划线转换为空格。
- `globalunban <SteamID64>` 删除当前名单中的封禁。
- `globalbanlist` 查看现有条目的 SteamID、名字、原因、UTC 时间和来源。

本机全局封禁保存在 `Application.persistentDataPath/mp_globalbanlist.json`，和旧 `mp_banlist.json` 并行生效。主机控制台和现有服务器管理员可管理，普通玩家无权写入。Steam 加入阶段使用传输识别的 SteamID，比对时使用 ID。直连没有可验证的 SteamID，仍由旧 IP/名称名单处理。

Steam 大厅交接时，当前生效的全局封禁与同一大厅的解封记录由既有交接流程私下送给接任者。接任者确认读到该数据后才允许交接，在开启监听前应用。继承记录只作用于该 Steam 大厅，接任者本机的全局名单继续用于其自行创建的其他大厅。交接准备完成至接任期间冻结封禁修改。全局名单由管理员维护，无上游网络版名单依赖。

## Captain 验收

1. 主客互换，分别用默认、`TrustedOnly`、`Nobody` 以及显式不信任验证 Dune 主动和自动咬击、从双方发起搬运、投掷、喂食、伤口处理、针筒、绷带、CPR 和除颤。确认正常距离、原同意提示、合法动作、给物品及自行治疗行为。
2. 用好友与普通账号验证显式覆盖、重启后名单仍在、Steam 改名后身份不变。确认普通访客不能用服务器命令改全局封禁，已授权管理员能按 ID 处理离线账号。
3. 验证 Steam 在线封禁、离线封禁、改名重入、解封及旧 BanList 独立生效。分别验证仅大厅交接和带存档交接，确认接任者在开放监听时就拦截已封账号，能在同一大厅解封，随后再次迁移仍允许该账号加入。
4. 验证权限更新覆盖等待中的喂食确认和 AED 充电。关注重连、高延迟或刚切换权限时双方是否有短暂预测差异，尤其是背负、投掷和未开启喂食确认的场景。
