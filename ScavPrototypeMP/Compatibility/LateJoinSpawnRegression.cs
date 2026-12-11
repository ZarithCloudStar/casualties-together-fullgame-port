#if FULLGAME && TESTING
using CasualtiesTogetherUtils;
using HarmonyLib;
using LiteNetLib;
using Newtonsoft.Json;
using System;
using System.Collections;
using System.IO;
using System.Linq;
using UnityEngine;

namespace Together;

// Real sequential connections: HOST+FRIEND descend; FRIEND disconnects; a new
// identity joins; test the rule off, then reconnect the saved original identity.
internal static class LateJoinSpawnRegression {
    internal static bool Enabled => EndingTestPreferences.Enabled && Environment.GetCommandLineArgs().Contains("--mp-late-spawn-test");
    static bool Diagnosis => Environment.GetCommandLineArgs().Contains("--mp-diagnosis");
    static bool Layer10 => Environment.GetCommandLineArgs().Contains("--mp-layer10-spawn-test");
    static bool BlueprintXp => Environment.GetCommandLineArgs().Contains("--mp-blueprint-xp-test");
    static string Phase => Environment.GetCommandLineArgs().FirstOrDefault(x => x.StartsWith("--mp-late-phase="))?.Split('=')[1] ?? "initial";
    static string Folder => SavesystemPatch.mpsavefolder;
    static bool starting, running, returningProtected;
    static Vector2 initialSpawn, savedFriend;
    static void Signal(string name) => File.WriteAllText(Path.Combine(Folder, name), "ready");
    static void Check(bool ok, string message) {
        log.l($"[late-spawn-test] {(ok ? "PASS" : "FAIL")} {message}");
        if (!ok) { File.WriteAllText(Path.Combine(Folder, "failed"), message); throw new Exception(message); }
    }
    static IEnumerator Wait(string marker) {
        float end = Time.realtimeSinceStartup + 90;
        while (!File.Exists(Path.Combine(Folder, marker)) && Time.realtimeSinceStartup < end) yield return null;
        Check(File.Exists(Path.Combine(Folder, marker)), "signal " + marker);
    }
    static IEnumerator Disconnected() {
        float end = Time.realtimeSinceStartup + 30;
        while (ScavPlayer.ClientIdToPlayerDict.Count > 1 && Time.realtimeSinceStartup < end) yield return null;
        Check(ScavPlayer.ClientIdToPlayerDict.Count == 1, "previous client disconnected from actual server roster");
    }
    internal static void Tick() {
        if (!Enabled || !Net.IsRunning) return;
        SteamManager.disableAchievements = true;
        // Keep transport/placement measurements independent of gravity, body
        // collisions and background keyboard input during sequential joins.
        // The fixture never assigns the observed final body positions itself.
        if (Util.IsWorldGenerated()) foreach (var b in ScavPlayer.BodyToPlayerDict.Keys) {
            if (b.alive) b.ResetEntropy();
            b.rb.simulated = false;
            foreach (var limb in b.limbs) if (limb?.rb != null) limb.rb.simulated = false;
        }
        if (CharacterLobby.ShouldShowPanel) CharacterLobby.ConfirmPanel();
        if (Net.IsClient && !Util.IsInWorld() && CharacterLobby.LocalPlayerChosen && !CharacterLobby.LocalPlayerReady)
            CharacterLobby.ToggleReady();
        if (Net.IsServer && !Diagnosis && !returningProtected && File.Exists(Path.Combine(Folder, "join-saved"))) {
            var returning = ScavPlayer.ClientIdToPlayerDict.Values.FirstOrDefault(p => !p.IsLocal && p.playerName == "FRIEND");
            if (returning?.body != null && !returning.ServerPlayerState.spawn_placement_completed) {
                Check(JoinSpawnProtection.BlocksDamage(returning.body), "returning body is protected before placement");
                ProbeDamage(returning.body, protectedBody: true);
                returningProtected = true;
            }
        }
        if (Net.IsServer && !starting && PreRunScript.instance != null && !CharacterReadyGate.Blocked &&
            CharacterLobby.HostChosen && CharacterLobby.MissingReadyCount == 0 && ScavPlayer.ClientIdToPlayerDict.Count >= 2) {
            starting = true;
            Multiplayer.rules.SpawnOnPlayer = true;
            Multiplayer.rules.LateJoinSpectate = false;
            Multiplayer.rules.SavePlayerPosition = true;
            TogetherBugfixRegression.ConfigureStart(PreRunScript.instance);
            PreRunScript.instance.StartRun();
        }
        if (running || !Util.IsWorldGenerated() || ScavPlayer.LocalPlayer?.body == null) return;
        running = true;
        if (TogetherBugfixRegression.ChipTest) Util.StartCoroutine(Safe(Net.IsServer ? TogetherBugfixRegression.ChipServer() : TogetherBugfixRegression.ChipClient(Phase)));
        else if (Layer10) Util.StartCoroutine(Safe(Net.IsServer ? Layer10Server() : Layer10Client()));
        else Util.StartCoroutine(Safe(Net.IsServer ? Server() : Client()));
    }
    static IEnumerator Safe(IEnumerator routine) {
        while (true) {
            bool more; object current;
            try { more = routine.MoveNext(); current = routine.Current; }
            catch (Exception e) { File.WriteAllText(Path.Combine(Folder, "failed"), e.ToString()); log.error(e); yield break; }
            if (!more) yield break;
            yield return current;
        }
    }
    static void Room(Vector2 center) {
        var world = WorldGeneration.world;
        world.GenerateBlockCircle(center, 17, 3, 1, 0, autoUpdateChunk: true);
        world.GenerateBlockCircle(center, 11, 0, 1, 0, autoUpdateChunk: true);
        world.UpdateWorld();
    }
    static ScavPlayer Guest() => ScavPlayer.ClientIdToPlayerDict.Values.Single(p => !p.IsLocal);

    static void CheckPodClearance(Body body, string player) {
        var pods = UnityEngine.Object.FindObjectsOfType<BuildingEntity>().Where(build => build.id == Layer10Spawn.PodId).ToArray();
        Check(pods.Length == 1, $"layer10 {player} sees one synced broken pod (count={pods.Length})");
        var pod = pods[0].GetComponent<PolygonCollider2D>();
        Physics2D.SyncTransforms();
        float feet = body.transform.position.y - body.origColSize.y * 0.5f - body.col.edgeRadius;
        float nativeFeet = pod.transform.position.y + 6f - body.origColSize.y * 0.5f - body.col.edgeRadius;
        Check(nativeFeet < pod.bounds.max.y, "vanilla six-unit lift would still overlap the pod's vertical bounds");
        Check(Mathf.Abs(body.transform.position.x - pod.transform.position.x) < 0.5f &&
            feet >= pod.bounds.max.y - 0.05f && feet <= pod.bounds.max.y + 2f,
            $"layer10 {player} cleared the real broken pod collider feet={feet:F3} top={pod.bounds.max.y:F3}");
    }

    static IEnumerator Layer10Server() {
        yield return Wait("initial.layer0");
        Multiplayer.rules.SpawnOnPlayer = false;
        var world = WorldGeneration.world;
        world.biomeDepth = 9;
        EndingFlow.State = new EndingSaveData { phase = EndingPhase.Cargo, cargoTaken = true, hasCargo = true, cargoOwner = Guest().GetPersistentId() };
        yield return world.RegenerateWorld();
        yield return Wait("initial.observed");
        Check(world.biomeDepth == 10 && EndingFlow.State.phase == EndingPhase.Cargo, "real layer10 generation retains cargo phase");
        CheckPodClearance(ScavPlayer.LocalPlayer.body, "host");
        CheckPodClearance(Guest().body, "server's connected guest");
        Signal("initial.leave");
        yield return Disconnected();
        Signal("join-new");
        yield return Wait("new.observed");
        CheckPodClearance(Guest().body, "server's late-joining guest");
        Signal("new.leave");
        yield return Disconnected();
        Signal("host.done");
    }

    static IEnumerator Layer10Client() {
        if (Phase == "initial") Signal("initial.layer0");
        yield return new WaitUntil(() => WorldGeneration.world.biomeDepth == 10 && !SharedMain.LocalWorldIsGenerating && Util.IsWorldGenerated());
        yield return new WaitForSecondsRealtime(1f);
        CheckPodClearance(ScavPlayer.LocalPlayer.body, Phase + " client");
        Signal(Phase + ".observed");
        yield return Wait(Phase + ".leave");
        Signal(Phase + ".done");
        Multiplayer.ShutdownNetwork();
    }

    static void ProbeDamage(Body body, bool protectedBody) {
        var head = body.GetHead();
        float radiation = body.radiationSickness;
        float brain = body.brainHealth;
        var line = RadiationLine.line;
        var linePosition = line.transform.position;
        float timeGone = line.timeGone, mpTime = RadiationLine_Update_MultiplayerPatch.timeGone;
        bool active = line.active, frying = RadiationLine_Update_MultiplayerPatch.someone_is_getting_fried;
        try {
            line.active = true;
            line.timeGone = 1f;
            line.transform.position = body.transform.position + Vector3.down * 45f;
            RadiationLine_Update_MultiplayerPatch.Postfix(line);
            Check(protectedBody ? body.radiationSickness == radiation && body.brainHealth == brain : body.radiationSickness > radiation,
                protectedBody ? "radiation line leaves provisional body unchanged" : "radiation line damages the placed body after release");
        } finally {
            line.active = active;
            line.timeGone = timeGone;
            line.transform.position = linePosition;
            RadiationLine_Update_MultiplayerPatch.timeGone = mpTime;
            RadiationLine_Update_MultiplayerPatch.someone_is_getting_fried = frying;
        }

        float brainBeforeImpact = body.brainHealth, muscle = head.muscleHealth;
        float blood = body.bloodVolume, bleed = head.bleedAmount, skin = head.skinHealth, oxygen = body.bloodOxygen;
        try {
            head.skinHealth = 50f;
            head.bleedAmount = 30f;
            body.bloodOxygen = 10f;
            AccessTools.Method(typeof(Limb), "Update").Invoke(head, null);
            Check(protectedBody ? body.bloodVolume == blood : body.bloodVolume < blood,
                protectedBody ? "native bleeding is paused before placement" : "native bleeding resumes after release");
            if (protectedBody) {
                AccessTools.Method(typeof(Body), "Update").Invoke(body, null);
                Check(body.bloodOxygen == 10f && body.brainHealth == brainBeforeImpact && body.bloodVolume == blood,
                    "native low-oxygen and circulation tick leaves protected vitals unchanged");
            }
            Limb_ImpactDamage_MultiplayerPatch.Force(head, body.jumpSpeed * 4f, Vector2.up);
            Check(protectedBody ? head.muscleHealth == muscle && body.brainHealth == brainBeforeImpact : head.muscleHealth < muscle,
                protectedBody ? "direct impact leaves provisional body unchanged" : "direct impact damages the placed body after release");
        } finally {
            if (protectedBody) {
                head.skinHealth = skin;
                head.bleedAmount = bleed;
                body.bloodOxygen = oxygen;
            }
        }
    }
    static void Sample(string side, string phase, ScavPlayer guest, ScavPlayer host) {
        log.l($"[late-spawn-test] SAMPLE {side} phase={phase} player={guest.playerName} lateJoin={guest.LateJoin} spawnOn={Multiplayer.rules.SpawnOnPlayer} guest={guest.pos:F3} host={host.pos:F3} shared={Body_PlaceBody_MultiplayerPatch.SpawnLocation:F3} distance={Vector2.Distance(guest.pos, host.pos):F3}");
    }
    static IEnumerator Server() {
        yield return new WaitForSecondsRealtime(5);
        initialSpawn = Body_PlaceBody_MultiplayerPatch.SpawnLocation;
        var host = ScavPlayer.LocalPlayer;
        var first = Guest();
        TogetherBugfixRegression.CheckFresh(host);
        TogetherBugfixRegression.CheckFresh(first);
        var room1 = new Vector2(0, initialSpawn.y - 90);
        Room(room1);
        host.Server_TeleportCharacter(room1);
        first.Server_TeleportCharacter(room1 + Vector2.right * 3);
        yield return new WaitForSecondsRealtime(5);
        Sample("server", "initial", first, host);
        Check(Vector2.Distance(host.pos, initialSpawn) > 70, "party moved far below initial spawn");
        if (BlueprintXp) yield return ShareBlueprintXp(host, first);
        if (TogetherBugfixRegression.Enabled) {
            TogetherBugfixRegression.ProbeGearRollback(first);
            TogetherBugfixRegression.PrepareJump(first.body, 0);
        }
        Signal("party-descended");
        if (TogetherBugfixRegression.Enabled) {
            yield return TogetherBugfixRegression.VerifyJump(first.body);
            yield return Wait("guest-jump-sent");
            TogetherBugfixRegression.RelayHostJump(host);
        }
        yield return Wait("initial.observed");
        if (TogetherBugfixRegression.Enabled) {
            TogetherBugfixRegression.SetSavedProgress(first);
        }
        SessionCleanupRegression.Arm(first);
        savedFriend = first.pos;
        File.WriteAllText(Path.Combine(Folder, "saved-friend.json"), JsonConvert.SerializeObject(new[] { savedFriend.x, savedFriend.y }));
        Signal("initial.leave");
        yield return Disconnected();
        Check(ServerMain.Server_LastPlayerStates.Count > 0, "original FRIEND state retained on disconnect");
        if (TogetherBugfixRegression.Enabled) TogetherBugfixRegression.RequireDiskRestore(first);
        if (BlueprintXp) {
            float before = host.body.skills.expINT;
            host.body.UseItem(SpawnBlueprint(host, BlueprintRecipe()));
            CheckInt(host, before + 30f, "host consumes another copy while FRIEND is disconnected");
        }
        var room2 = new Vector2(80, WorldGeneration.world.halfHeight - 165);
        Room(room2); host.Server_TeleportCharacter(room2);
        yield return new WaitForSecondsRealtime(5);
        Signal("join-new");
        yield return Wait("new.observed");
        var newcomer = Guest();
        SessionCleanupRegression.CheckReplacement(newcomer);
        TogetherBugfixRegression.CheckFresh(newcomer);
        Sample("server", "new", newcomer, host);
        if (BlueprintXp) CheckInt(newcomer, 45f, "server backfills all three uses for new Dune");
        Check(newcomer.playerName == "FRIEND1" && newcomer.LateJoin, "new identity is a genuine late join");
        float distance = Vector2.Distance(newcomer.pos, host.pos);
        Check(Diagnosis ? distance > 50 : distance <= 2, Diagnosis ? "baseline reproduced fresh player spawning far from teammate" : "new identity spawned within two tiles of teammate on server");
        if (!Diagnosis) Check(!newcomer.ServerPlayerState.late_join_spawn_pending, "admission marker consumed after spawn");
        Signal("new.leave");
        yield return Disconnected();
        if (Diagnosis || SessionCleanupRegression.Only) { Signal("host.done"); yield break; }
        Multiplayer.rules.SpawnOnPlayer = false;
        Signal("join-off");
        yield return Wait("off.observed");
        var off = Guest(); Sample("server", "off", off, host);
        Check(Vector2.Distance(off.pos, initialSpawn) <= 2 && Vector2.Distance(off.pos, host.pos) > 50, "rule off retains initial spawn on server");
        Signal("off.leave");
        yield return Disconnected();
        Multiplayer.rules.SpawnOnPlayer = true;
        Signal("join-saved");
        yield return Wait("saved.observed");
        var returning = Guest(); Sample("server", "saved", returning, host);
        if (TogetherBugfixRegression.Enabled) TogetherBugfixRegression.CheckSaved(returning);
        if (BlueprintXp) CheckInt(returning, SavedGuestInt() + 45f, "server restores prior Dune XP and adds only the missed use");
        Check(returning.playerName == "FRIEND" && Vector2.Distance(returning.pos, savedFriend) <= 2 && Vector2.Distance(returning.pos, host.pos) > 40,
            $"saved position takes priority on server expected={savedFriend:F3} actual={returning.pos:F3}");
        Check(returningProtected, "tested protection on the returning identity before authoritative spawn");
        Check(!JoinSpawnProtection.BlocksDamage(returning.body), "protection released after placement and post-loading settle");
        ProbeDamage(returning.body, protectedBody: false);
        Signal("saved.leave");
        yield return Disconnected();
        var state = new Server_PlayerState(host) { late_join_spawn_pending = true };
        state.OnWorldgenStart();
        Check(!state.late_join_spawn_pending, "new layer resets pending admission instead of treating it as another late join");
        Signal("host.done");
    }
    static IEnumerator Client() {
        yield return new WaitForSecondsRealtime(5);
        var local = ScavPlayer.LocalPlayer;
        var host = ScavPlayer.ClientIdToPlayerDict.Values.Single(p => p.IsHost);
        if (BlueprintXp && Phase == "initial") yield return UseGuestBlueprint(local);
        if (BlueprintXp && (Phase == "new" || Phase == "saved")) yield return CheckBlueprintState(local);
        if (Phase == "initial") {
            TogetherBugfixRegression.CheckFresh(local);
            TogetherBugfixRegression.CheckFresh(host);
            yield return Wait("party-descended");
            if (TogetherBugfixRegression.Enabled) {
                yield return TogetherBugfixRegression.ProbeClientJump(host.body);
            }
            yield return new WaitForSecondsRealtime(2);
            Sample("client", Phase, local, host);
            Check(Vector2.Distance(local.pos, host.pos) <= 20 && Vector2.Distance(local.pos, Body_PlaceBody_MultiplayerPatch.SpawnLocation) > 70, "initial FRIEND descended with host");
        } else {
            Sample("client", Phase, local, host);
            float distance = Vector2.Distance(local.pos, host.pos);
            if (Phase == "new") Check(Diagnosis ? distance > 50 : distance <= 2, Diagnosis ? "baseline client reproduced wrong initial spawn" : "new identity sees itself within two tiles of host");
            if (Phase == "off") Check(Vector2.Distance(local.pos, Body_PlaceBody_MultiplayerPatch.SpawnLocation) <= 2 && distance > 50, "rule off client uses initial spawn");
            if (Phase == "new") TogetherBugfixRegression.CheckFresh(local);
            if (Phase == "saved") {
                if (TogetherBugfixRegression.Enabled) TogetherBugfixRegression.CheckSaved(local);
                var at = JsonConvert.DeserializeObject<float[]>(File.ReadAllText(Path.Combine(Folder, "saved-friend.json")));
                Check(Vector2.Distance(local.pos, new Vector2(at[0], at[1])) <= 2 && distance > 40, "saved FRIEND client restores its own position");
            }
        }
        Signal(Phase + ".observed");
        yield return Wait(Phase + ".leave");
        Signal(Phase + ".done");
        Multiplayer.ShutdownNetwork();
    }

    static string[] BlueprintFixture() => File.ReadAllLines(Path.Combine(Folder, "blueprint-fixture"));
    static int BlueprintRecipe() => int.Parse(BlueprintFixture()[0]);
    static float SavedGuestInt() => float.Parse(BlueprintFixture()[2], System.Globalization.CultureInfo.InvariantCulture);

    static void CheckInt(ScavPlayer player, float expected, string message) {
        float actual = player.body.skills.expINT;
        Check(Mathf.Abs(actual - expected) < 0.01f, $"blueprint XP {message} expected={expected} actual={actual}");
    }

    static Item SpawnBlueprint(ScavPlayer player, int recipe) {
        var blueprint = Utils.Create("blueprint", player.pos, 0f);
        blueprint.GetComponent<BlueprintScript>().recipeIndex = recipe;
        var item = blueprint.GetComponent<Item>();
        item.condition = 1f;
        item.rb.gravityScale = 0f;
        NetObjectRegistry.Server_EnsureItemIsNetworkRegistered(blueprint);
        return item;
    }

    static IEnumerator ShareBlueprintXp(ScavPlayer host, ScavPlayer guest) {
        int recipe = Recipes.recipes.FindIndex(r => r != null && r.INT > 0 && r.result.id != "mercscarf");
        Check(recipe >= 0 && Skills.xpGainMult == 1f && host.body.skills.INTGainMult == 1f &&
            guest.body.charType == 2 && guest.body.skills.INTGainMult == 0.5f, "blueprint XP fixture has a locked recipe and stock host and Dune multipliers");
        float hostBefore = host.body.skills.expINT;
        float guestBefore = guest.body.skills.expINT;
        var first = SpawnBlueprint(host, recipe);
        host.body.UseItem(first);
        host.body.UseItem(first);
        Check(first.condition == 0f && Recipes.recipes[recipe].INT == 0, "host item is consumed and recipe unlocks");
        CheckInt(host, hostBefore + 30f, "host gains one grant even after retrying the same item");
        CheckInt(guest, guestBefore + 15f, "Dune gets half from host use");

        var second = SpawnBlueprint(guest, recipe);
        Check(ItemSync.TryGetSyncInfo(second, out var sync), "registered a second physical item for the same recipe");
        var path = Path.Combine(Folder, "blueprint-fixture");
        File.WriteAllLines(path + ".tmp", new[] { recipe.ToString(), sync.syncId.id.ToString(), guestBefore.ToString("R", System.Globalization.CultureInfo.InvariantCulture) });
        File.Move(path + ".tmp", path);
        yield return Wait("blueprint-client-used");
        yield return new WaitForSecondsRealtime(2f);
        Check(second == null || second.condition == 0f, "guest request consumed the second item");
        CheckInt(host, hostBefore + 60f, "host gains XP from the guest's duplicate-recipe blueprint");
        CheckInt(guest, guestBefore + 30f, "Dune's use request and replay grant XP once on the server");
        Signal("blueprint-server-checked");
    }

    static IEnumerator UseGuestBlueprint(ScavPlayer guest) {
        yield return Wait("blueprint-fixture");
        var data = BlueprintFixture();
        int recipe = int.Parse(data[0]);
        knetid itemId = (knetid)ushort.Parse(data[1]);
        float before = float.Parse(data[2], System.Globalization.CultureInfo.InvariantCulture);
        float deadline = Time.realtimeSinceStartup + 15f;
        SyncInfo sync = null;
        while ((!ItemSync.TryGetItemSyncInfo(itemId, out sync) || sync?.item == null ||
            Mathf.Abs(guest.body.skills.expINT - before - 15f) >= 0.01f) && Time.realtimeSinceStartup < deadline)
            yield return null;
        Check(sync?.item != null && Recipes.recipes[recipe].INT == 0, "guest received the item and authoritative recipe unlock");
        CheckInt(guest, before + 15f, "guest sees host's grant in the health snapshot");
        guest.body.UseItem(sync.item);
        CheckInt(guest, before + 15f, "guest use applies no local XP prediction");
        Multiplayer.Client_SendSimpleMessageToServer((byte)NetmsgId.SERVER_RequestUseItem, itemId, guest.netBody.netId, true);
        Signal("blueprint-client-used");
        yield return Wait("blueprint-server-checked");
        CheckInt(guest, before + 30f, "guest sees one Dune grant for its own use in the health snapshot");
    }

    static IEnumerator CheckBlueprintState(ScavPlayer guest) {
        int recipe = BlueprintRecipe();
        float expected = Phase == "saved" ? SavedGuestInt() + 45f : 45f;
        Check(Recipes.recipes[recipe].INT == 0, "late or returning Dune receives the blueprint list");
        CheckInt(guest, expected, "late or returning Dune sees exactly three grants in total");
        for (int i = 0; i < 3; i++)
            Net.Client_Send(DeliveryMethod.ReliableOrdered, Net.CreateWriter(NetmsgId.SERVER_RequestRecipeState));
        yield return new WaitForSecondsRealtime(2f);
        CheckInt(guest, expected, "recipe state requests do not award XP again");
    }
}
[HarmonyPatch(typeof(Plugin), "Update")]
internal static class LateJoinSpawnRegressionTick { static void Postfix() => LateJoinSpawnRegression.Tick(); }
[HarmonyPatch(typeof(EndingFlowTests), nameof(EndingFlowTests.Tick))]
internal static class LateJoinSpawnRegressionSkipEnding { static bool Prefix() => !LateJoinSpawnRegression.Enabled; }
#endif
