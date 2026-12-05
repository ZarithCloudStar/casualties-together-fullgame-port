# BUGFIX-GEAR-OWNERSHIP-16.md

Bug log 16 (2026-12-05): "玩家被夺舍 / a client rejoin stole a teammate's items", reported on 5.5.6-cu-port-bugfix1/2. Host logs by 一路好心情, client logs by 向家, same session.

## Evidence

- weeds was admitted with `playerId=3` at 17:04:53, left at 17:54:28, rejoined at 17:55:41 with `playerId=4`.
- xiang jia (previously `playerId=1`) left at 18:04:16, rejoined at 18:04:22 and received the recycled `playerId=3`.
- At 18:04:28.5 the host logged 48x `LOAD: no inventory seat for ...; retained as a world item` in one burst at xiang jia's spawn (-178.1, -509.4).
- The dumped set matches weeds' save (`slots/slot2/df57.../STEAM_76561199346721415`, 133 items) on 36/48 items, but xiang jia's own checkpoint only on 10/48.

## Root cause chain (all server side)

1. LiteEntitySystem's `ServerEntityManager.RemovePlayer` calls `_playerIdQueue.ReuseId(player.Id)` (RevenantX/LiteEntitySystem source); the mod calls `Net.RemoveServerPlayer` on disconnect (`Net.cs`), so player ids recycle immediately.
2. `PlayerCheckpoint._gear` (pending gear-reclaim list) was keyed by `playerId`. weeds' list stayed under key 3 after he rejoined as id 4, because `ReclaimGear(4)` looked up key 4 and found nothing (old code). 48 item references lingered under key 3.
3. On a same-layer rejoin the host restores the player's own gear from `PlayerSavedState.invholder` (`PlayerSavedState.Apply` -> `PickUpItem(item, i, force:true)` plus wearables), filling the new body's slots.
4. `FixRejoinBaseline` / `ServerMain.LateSpawnLocation` then called `ReclaimGear(3)` for xiang jia. The playerId-keyed dict returned weeds' 48 items; with no free slots every `Seat` failed and dropped them at xiang jia's feet - the client picked them up and "stole a teammate's items".

The same mechanism explains "被夺舍": had the body slots been empty, weeds' gear would have been seated straight onto xiang jia's body.

## Fix (togetherbugfix)

- `_gear` is keyed by persistent id (`ScavPlayer.GetPersistentId()`): a reconnect with a new playerId finds its own list, and a recycled id never inherits another player's list.
- `PlayerCheckpoint.Reclaim(body, list, ownerKey)` enforces a persistent-id ownership invariant through the Unity-free `GearOwner.IsForeign`: loose / same body / same player's stale body are reclaimable; a different player, or either id unresolvable, drops the reference and never moves the item.
- Diagnostics: `[gear] reclaim player=… key=… items=…`, `[gear] skip <item> owned by <body>`, `LOAD: body-only … items=… freeSlots=…`, `no inventory seat … freeSlots=… onlyHoldInHands=…`.
- Unit tests: `scripts/GearOwnerTests` (9 assertions over every IsForeign branch).

## Why "bind a player to a stable id" is not available in-mod

playerId is the LiteEntitySystem NetPlayer id: `AddPlayer(AbstractNetPeer)` accepts no id argument and `RemovePlayer` recycles the id immediately (third-party library). A persistent-id alias is the only stable binding available to the mod layer; changing the allocation would require forking LiteEntitySystem.

## Verification

Run a reconnect cycle with this build. Expected host log: `[gear] reclaim` under the player's own persistent key, a `LOAD: body-only` line with sane `freeSlots`, and no 48-line `no inventory seat` burst. Any item still skipped for ownership reasons shows up as `[gear] skip ... owned by ...`.
