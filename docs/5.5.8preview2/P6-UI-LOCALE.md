# P6.0 UI / CCL 与 P6.1 locale

## 屏幕接入

P6 屏幕由 `Together.UI.P6.P6Screens` 管理。功能模块初始化时用 `Register(id)` 注册，打开时调用 `TryOpen(id, host, out screen)`。ID 格式为 `together.p6.<slug>`，slug 使用小写字母、数字和连字符。每次只允许一个 P6 模态。打开失败会返回 `false`，调用方可以保留现有入口。打开成功后使用返回的 `CUCoreUIScreen` 绑定控件，并通过 `screen.Close()` 和 `screen.Closed` 管理页面自己的状态。

布局文件名为 `<slug>.cclui.json`。先读 `BepInEx/plugins/Together/assets/ui/p6/` 下的外部布局，再读内嵌的 `Together.assets.ui.p6.<slug>.cclui.json`。需要内嵌时，将 `ScavPrototypeMP/assets/ui/p6/` 下的文件逐项加入项目的 `EmbeddedResource`。屏幕名称、Overlay、排序和 Escape 收尾由注册层统一设置。外部布局在每次打开时读取。

P6 使用已启动的 CUCoreLib 1.2 创建独立的 Overlay Canvas，排序为 5000。游戏和 BepInEx 原有 Canvas 继续负责旧界面。外观、HostTransfer、保存提示和角色选择的原有画布位于更高层。P6 使用现有 EventSystem，在自己的画布内用透明背景拦截指针。

## 输入交接

| 占用者 | P6 行为 |
| --- | --- |
| 旧右键玩家菜单、交易、背包、容器、物品拖拽、伤口、制作、小型交互 | 旧界面持有输入时拒绝打开 P6。P6 持有输入时，旧玩家菜单、玩家相机输入和物品拖拽入口暂停响应。 |
| 聊天、控制台 | 已在输入时拒绝打开 P6。P6 打开期间暂停聊天快捷键和 IMGUI 聊天绘制，关闭后恢复。 |
| 旧多人菜单、原生暂停设置、外观、HostTransfer、其他 CCL 屏幕和旧提示 | 已打开的界面优先。旧模态由其他流程打开时，P6 退出并交还控制。 |
| 关闭、换场景、换层或联机状态改变 | 释放 P6 输入占用。关闭当帧仍拦截旧快捷键和拖拽，避免同一次单击或 Escape 落到游戏上。 |

以后从旧右键菜单或旧多人面板转入 P6 时，先通过旧入口完成关闭，再调用 `TryOpen`。尚未打开时保持原交互流程。页面离开后由各功能模块决定是否重开来源面板。

## Locale

外部目录是 `BepInEx/plugins/Together/assets/locale/`，文件名使用语言 ID，例如 `zh-TW.json`。文件为平铺的 JSON 字符串键值表，常规键带 `casualtiestogether_` 前缀。文件在插件初始化时加载，修改后需重启。空值和非字符串不参与覆盖。

默认跟随原游戏语言。可在 `BepInEx/config/CasualtiesMP.cfg` 的 `[Localization]` 中设置 `ModLocale = ko-KR`、`ru-RU` 或 `zh-TW`，只切换 Together 文案。留空恢复随游戏。当前游戏语言匹配时，逐键优先使用外部文件、游戏语言文件中的 Together 条目、内嵌翻译，最后回退英文。指定不同的 Together 语言时跳过游戏语言文件中的 Together 条目。

新 P6 页面通过 `P6Screens.LocaleKey(id, label)` 生成 `p6_ui_<slug>.<label>`，在 JSON 中写成 `casualtiestogether_p6_ui_<slug>.<label>`。只为已接入的控件新增文案。韩语和俄语取自 `v5.5.8` 与当前英文表共有的键，繁中补齐缺键，并只更新能确认未在本分支定制的旧译文。

## Captain 手工核对

Playtest 提供可选的手工预览入口。以 `--mp-p6-ui-preview` 启动，在 `BepInEx/plugins/Together/assets/ui/p6/preview.cclui.json` 放入以下布局后按 F8。Escape 用于关闭。Ship 不包含这个预览入口。

```json
{
  "version": 2,
  "width": 1920,
  "height": 1080,
  "elements": [
    { "id": "preview", "type": "panel", "sprite": "uiBlock", "size": [420, 180] }
  ]
}
```

1. 分别在主菜单和联机世界打开预览。点击画布空白区，确认没有点中底层按钮或拾取物品。尝试聊天、交互、背包和伤口快捷键，确认无抢占。一按 Escape 只关预览，下一次按键才走原界面。删除或损坏预览文件后确认还能操作旧界面。
2. 逐个打开旧右键、交易、背包或容器、伤口、聊天和控制台，再按 F8。确认原界面保持可用且预览不打开。验证外观、HostTransfer、保存提示仍能独立接管输入，换层和断线后不会遗留透明输入层。
3. 分别使用自动跟随及 `ko-KR`、`ru-RU`、`zh-TW`，检查现有多人菜单、玩家操作和伺服器规则。用只含一个常用键的外部文件验证按键覆盖和未列键的回退，再用损坏 JSON 验证内嵌翻译仍可用。回归 EN、es-ES、zh-CN 和本分支现有繁中文案，并检查韩文与西里尔字形、较长按钮文案和格式化参数。
