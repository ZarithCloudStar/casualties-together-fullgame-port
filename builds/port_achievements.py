# -*- coding: utf-8 -*-
# 把 bugfix2 (cefbb63) 的成就系统移植到 release/function-nogce
import io, subprocess, sys

def rep(path, old, new, expect=1):
    s = io.open(path, encoding='utf-8-sig').read()
    n = s.count(old)
    if n != expect:
        print(f"MISMATCH {path}: expected {expect}, got {n}")
        print(old[:120])
        sys.exit(1)
    io.open(path, 'w', encoding='utf-8-sig', newline='').write(s.replace(old, new))
    print(f"ok {path}")

CEF = 'cefbb63'

# 0) 三个新文件
for f in ['ScavPrototypeMP/Patches/MultiplayerAchievements.cs',
          'ScavPrototypeMP/Patches/AchievementEventPatches.cs',
          'ScavPrototypeMP/Patches/EndlessAchievementPatch.cs']:
    content = subprocess.run(['git', 'show', f'{CEF}:{f}'], capture_output=True).stdout.decode('utf-8')
    io.open(f, 'w', encoding='utf-8', newline='\n').write(content)
    print('new', f)

# 1) PortMsgId
rep('ScavPrototypeMP/Net/PortMsgId.cs',
    "    CLIENT_ModSyncError = 287,",
    "    CLIENT_ModSyncError = 287,\n    CLIENT_RemindReady = 288,\n    CLIENT_UnlockAchievement = 289,")

# 2) AchievementPatches: 签名 + IsRouted 闸门
rep('ScavPrototypeMP/Patches/AchievementPatches.cs',
    """    static bool Prefix(bool force) {
        if (!Net.IsRunning) {
            return true;
        }
        // tutorial / scripted force unlocks stay as-written (those paths are local scenes).""",
    """    static bool Prefix(string type, bool force) {
        if (!Net.IsRunning) {
            return true;
        }
        // Audited IDs require an explicit award from the authoritative event.
        if (MultiplayerAchievements.IsRouted(type)) {
            return MultiplayerAchievements.IsLocalAward(type);
        }
        // tutorial / scripted force unlocks stay as-written (those paths are local scenes).""")

# 3) Patches.cs: EXPRESSROUTE
rep('ScavPrototypeMP/Patches/Patches.cs',
    """didTeleport = true;
WorldGeneration.world.doPod = true;
""",
    """didTeleport = true;
WorldGeneration.world.doPod = true;
#if FULLGAME
MultiplayerAchievements.ServerAward(body, MPAchievement.EXPRESSROUTE);
#endif
""")

# 4) BodyPatches: MINDWIPE
rep('ScavPrototypeMP/Patches/BodyPatches.cs',
    """    public static IEnumerator Copypasted_WipeRoutine(MindwipeScript __instance) {
        yield return new WaitForSeconds(2f);""",
    """    public static IEnumerator Copypasted_WipeRoutine(MindwipeScript __instance) {
#if FULLGAME
        bool startedWipe = !__instance.active;
#endif
        yield return new WaitForSeconds(2f);""")
rep('ScavPrototypeMP/Patches/BodyPatches.cs',
    """        __instance.active = true;
    }


    static bool Prefix(MindwipeScript __instance, ref IEnumerator __result) {""",
    """        __instance.active = true;
#if FULLGAME
        if (startedWipe)
            MultiplayerAchievements.ServerAward(body, MPAchievement.MINDWIPE);
#endif
    }


    static bool Prefix(MindwipeScript __instance, ref IEnumerator __result) {""")

# 5) CraftCommit: HEAVYMETAL
rep('ScavPrototypeMP/Extras/CraftCommit.cs',
    """        SendSpend(receipt);
        return receipt;""",
    """        SendSpend(receipt);
#if FULLGAME
        if (spawn.item != null && spawn.item.id == "titaniumslab")
            MultiplayerAchievements.ServerAward(pb.body, MPAchievement.HEAVYMETAL);
#endif
        return receipt;""")

# 6) TraderCommit: Hug 声望跨越
rep('ScavPrototypeMP/SyncSystems/TraderCommit.cs',
    """                case Op.Hug:
                if (!trader.didHug) {
                    float rep = trader.reputation;
                    trader.TryHug();
                    // stock leaves this false on a dune success. the hug is still spent for everyone.
                    trader.didHug = true;""",
    """                case Op.Hug:
                if (!trader.didHug) {
                    float rep = trader.reputation;
                    trader.TryHug();
#if FULLGAME
                    MultiplayerAchievements.TraderReputationChanged(actor, rep, trader.reputation);
#endif
                    // stock leaves this false on a dune success. the hug is still spent for everyone.
                    trader.didHug = true;""")

# 7) TraderSync: EnsureFirstMeet 印象归属
rep('ScavPrototypeMP/SyncSystems/TraderSync.cs',
    """        bool freeDressing = false;
        bool any = false;
        var plrs = ScavPlayer.GetPlayerBodiesInRadius(trader.transform.position, 16f);
        foreach (var pb in plrs) {
            if (pb?.body == null) continue;
            any = true;
            var res = MeetPlayer_CalculateFirstImpression(pb.body);
            reputation = Mathf.Max(res.Item1, reputation);""",
    """        bool freeDressing = false;
        bool any = false;
#if FULLGAME
        Body impressionOwner = null;
#endif
        var plrs = ScavPlayer.GetPlayerBodiesInRadius(trader.transform.position, 16f);
        foreach (var pb in plrs) {
            if (pb?.body == null) continue;
            any = true;
            var res = MeetPlayer_CalculateFirstImpression(pb.body);
#if FULLGAME
            if (res.Item1 > reputation) impressionOwner = pb.body;
#endif
            reputation = Mathf.Max(res.Item1, reputation);""")
rep('ScavPrototypeMP/SyncSystems/TraderSync.cs',
    """        if (!any && prefer != null) {
            var res = MeetPlayer_CalculateFirstImpression(prefer);
            reputation = res.Item1;
            hostility = res.Item2;
            freeDressing = res.Item3;
            any = true;
        }""",
    """        if (!any && prefer != null) {
            var res = MeetPlayer_CalculateFirstImpression(prefer);
            reputation = res.Item1;
            hostility = res.Item2;
            freeDressing = res.Item3;
            any = true;
#if FULLGAME
            impressionOwner = prefer;
#endif
        }""")
rep('ScavPrototypeMP/SyncSystems/TraderSync.cs',
    """        trader.reputation = reputation;
        trader.hostility = hostility;""",
    """        trader.reputation = reputation;
        trader.hostility = hostility;
#if FULLGAME
        MultiplayerAchievements.TraderReputationChanged(impressionOwner, 0f, reputation);
#endif""")

# 8) TrapClaim: 炮台/枪雷爆头生存追踪
rep('ScavPrototypeMP/Extras/TrapClaim.cs',
    """Each(nb.body, mask, limb => TurretScript_Shoot_MultiplayerPatch.Stolen_ShootApplyDamageLimb(limb, null, false));
Publish(nb);
return true;
}

static bool AcceptGun(knetid id, NetBody nb, ushort mask) {""",
    """Each(nb.body, mask, limb => {
TurretScript_Shoot_MultiplayerPatch.Stolen_ShootApplyDamageLimb(limb, null, false);
#if FULLGAME
if (limb.isHead) MultiplayerAchievements.TrackSurvival(nb.body, MPAchievement.AINTTHATAKICKTOTHEHEAD);
#endif
});
Publish(nb);
return true;
}

static bool AcceptGun(knetid id, NetBody nb, ushort mask) {""")
rep('ScavPrototypeMP/Extras/TrapClaim.cs',
    """Relay(KindGun, id, 6f);
Each(nb.body, mask, limb => TurretScript_Shoot_MultiplayerPatch.Stolen_ShootApplyDamageLimb(limb, null, false));
Publish(nb);""",
    """Relay(KindGun, id, 6f);
Each(nb.body, mask, limb => {
TurretScript_Shoot_MultiplayerPatch.Stolen_ShootApplyDamageLimb(limb, null, false);
#if FULLGAME
if (limb.isHead) MultiplayerAchievements.TrackSurvival(nb.body, MPAchievement.AINTTHATAKICKTOTHEHEAD);
#endif
});
Publish(nb);""")

# 9) Crystals: 显现成就归属
rep('ScavPrototypeMP/Compatibility/Crystals.cs',
    """        if (!Net.IsRunning) return;
        var bgo = __instance.GetOrAddComponent<BodyGetterOverrider>();
        bgo.SetNearestBody(); // Just pick a nearest body
        CrystalSync.Get(__instance);""",
    """        if (!Net.IsRunning) return;
        var bgo = __instance.GetOrAddComponent<BodyGetterOverrider>();
        AchievementManifestationEvent.RememberSpawner(__instance);
        bgo.SetNearestBody(); // Just pick a nearest body
        CrystalSync.Get(__instance);""")

# 10) CrystalSync: EnemyTarget 辅助
rep('ScavPrototypeMP/Compatibility/CrystalSync.cs',
    """    internal static bool TryCrystal(knetid id, byte version, out CrystalBehaviour c) {""",
    """    internal static Body EnemyTarget(CrystalEnemy enemy) {
        var bgo = enemy.GetOrAddComponent<BodyGetterOverrider>();
        if (bgo.body == null || !bgo.body.alive) bgo.body = NetBody.GetNearestBodyPrioritizeAlive(enemy.transform.position).Item1?.body;
        return bgo.body;
    }

    internal static bool TryCrystal(knetid id, byte version, out CrystalBehaviour c) {""")

# 11) CharacterLobby: 入房就绪检查不再卡非服务器
rep('ScavPrototypeMP/Compatibility/CharacterLobby.cs',
    "        if (!Util.GameIsFull() || !Net.IsServer || Util.IsInWorld()) return 0;",
    "        if (!Util.GameIsFull() || Util.IsInWorld()) return 0;")

print('ALL PORT EDITS DONE')
