# P7 实现进度

| 阶段 | 状态 | 验证 |
| --- | --- | --- |
| A 传输与 v3 | 已完成 A1–A4。精确长度收包、v3 保护、可靠发送 FIFO、可回退的 managed 接收。 | 每项的 PlaytestFullgame 与 ShipFullgame 均为 0 error。 |
| B Dedicated / Headless | 已完成 B1–B4 代码。独立 profile、保存后停机、控制台、启动设置、专服显示与音频门控、OwnerPipe 与菜单启动。Unity 和 Steam 双实例行为待 Captain 实机验证。 | 每项的 PlaytestFullgame 与 ShipFullgame 均为 0 error。 |
| C 构建与更新器 | 已完成。Fullgame wrapper 过滤、Dedicated 设置示例与清单、更新时用户设置保护。 | 清单和模板静态核验通过。最终 PlaytestFullgame、ShipFullgame 和 ShipFullgame 更新 patcher 均为 0 error。 |

Unity 和 Steam 运行行为，以及实际发布包内容，按本次编辑与编译范围留给 Captain 验收。已知风险和验收路径见 `P7-ONE-SHOT-NOTES.md`。
