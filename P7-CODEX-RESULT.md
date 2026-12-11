P7 的 A → B → C 已在独立副本 `p7-all` 实现，原 worktree 保持原样。传输修复、HostTransfer v3 保护、专服与 OwnerPipe、Fullgame 包清单和更新器设置保护均已落地。`NetworkVersion` 保持 `5.5.8preview2`。

- [PlaytestFullgame DLL](F:/cu-port/review/5.5.8-sync-base/build/5.5.8-preview1/p7-all/build/p6-closeout/PlaytestFullgame/CasualtiesMP.dll) · **0 error**
- [ShipFullgame DLL](F:/cu-port/review/5.5.8-sync-base/build/5.5.8-preview1/p7-all/build/p6-closeout/ShipFullgame/CasualtiesMP.dll) · **0 error**
- [P7-ONE-SHOT-NOTES.md](F:/cu-port/review/5.5.8-sync-base/build/5.5.8-preview1/p7-all/P7-ONE-SHOT-NOTES.md) · 开关、CLI、已知风险及 Captain 验收步骤
- [P7-PROGRESS.md](F:/cu-port/review/5.5.8-sync-base/build/5.5.8-preview1/p7-all/P7-PROGRESS.md) · A/B/C 完成记录

后台接收和双开菜单默认关闭。专服停止本地相机脚本和场景图层渲染，保留 Unity 游戏 API 所需的 `Camera.main` 引用。本轮仅做编辑、编译和静态核验。Steam 同账号双开、专服存档恢复、Windows 控制台关窗停机及 8 人联机仍待实机验收。