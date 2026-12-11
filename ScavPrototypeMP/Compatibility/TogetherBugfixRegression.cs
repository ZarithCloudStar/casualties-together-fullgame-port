#if FULLGAME && TESTING
using CasualtiesTogetherUtils;
using HarmonyLib;
using LiteNetLib;
using Newtonsoft.Json.Linq;
using System;
using System.Collections;
using System.IO;
using System.Linq;
using UnityEngine;
using Object = UnityEngine.Object;

namespace Together;

internal static class TogetherBugfixRegression {
    internal static bool Enabled => LateJoinSpawnRegression.Enabled && Flag("--mp-candidate-checks");
    internal static bool ChipTest => LateJoinSpawnRegression.Enabled && Flag("--mp-chip-sync-test");
    internal static bool Flag(string flag) => Environment.GetCommandLineArgs().Contains(flag);
    static string Folder => SavesystemPatch.mpsavefolder;
    static string At(string name) => Path.Combine(Folder, name);
    static void Signal(string name) => File.WriteAllText(At(name), "ready");
    static ScavPlayer Guest() => ScavPlayer.AllPlayers.Single(p => !p.IsLocal);

    internal static void Check(bool result, string message) {
        log.l($"[togetherbugfix-test] {(result ? "PASS" : "FAIL")} {message}");
        if (result) return;
        string dir = Environment.GetEnvironmentVariable("CT_ENDING_TEST_SAVE") ?? Folder;
        File.WriteAllText(Path.Combine(dir, "failed"), message);
        throw new InvalidOperationException(message);
    }

    static IEnumerator Until(Func<bool> condition, string message, int seconds = 45) {
        float end = Time.realtimeSinceStartup + seconds;
        while (!condition() && Time.realtimeSinceStartup < end)
            yield return null;
        Check(condition(), message);
    }

    internal static void ConfigureStart(PreRunScript setup) {
        if (!Enabled) return;
        foreach (string key in new[] { "mindwiped", "zeroskills", "blind", "amputee" })
            setup.runSettings[key] = true;
    }

    internal static void CheckFresh(ScavPlayer p) {
        if (!Enabled) return;
        var body = p.body;
        string side = Net.IsServer ? "server" : "client";
        Check(WorldGeneration.world.biomeDepth == 0 && body != null && body.IsMindwiped() &&
            body.bothEyesGone && body.eyeGone && body.skills.STR == 0 && body.skills.RES == 0 && body.skills.INT == 0 &&
            new[] { 3, 6, 9, 12 }.All(i => body.limbs[i].prostheticInfo.hasProsthetic),
            $"layer 0 {side} observes all fresh challenges for {p.playerName}: mindwipe={body?.IsMindwiped()} eyes={body?.bothEyesGone} STR={body?.skills.STR}");
    }

    static Item savedGear;
    internal static void ProbeGearRollback(ScavPlayer p) {
        var body = p.body;
        int slot = Array.FindIndex(body.slots, s => s != null && s.transform.childCount == 0 && s.canPickUp);
        Check(slot >= 0, "room for a checkpoint test item");
        savedGear = Utils.Create("bandage", p.pos, 0).GetComponent<Item>();
        body.PickUpItem(savedGear, slot, true);
        Check(body.GetItem(slot) == savedGear, "host seeded real slot gear");
        PlayerCheckpoint.WriteOne(p, false);
        string path = Path.Combine(Folder, p.GetPersistentId(), "save.sv");
        byte[] saved = File.ReadAllBytes(path);
        var damaged = JObject.Parse(SaveSystem.Unzip(saved));
        ((JArray)damaged["items"]).Add(new JObject { ["id"] = "MissingFixtureResource", ["slot"] = slot });
        ((JArray)damaged["itemComponents"]).Add(new JObject());
        byte[] damagedBytes = SaveSystem.Zip(damaged.ToString(Newtonsoft.Json.Formatting.None));
        File.WriteAllBytes(path, damagedBytes);
        try {
            Check(!PlayerCheckpoint.TryLoadBodyOnly(p) && body.GetItem(slot) == savedGear,
                "partially instantiated checkpoint rolls back and keeps the original item");
            PlayerCheckpoint.WriteOne(p, false);
            Check(File.ReadAllBytes(path).SequenceEqual(damagedBytes), "automatic checkpoint did not overwrite data pending recovery");
        } finally {
            File.WriteAllBytes(path, saved);
        }
        Check(PlayerCheckpoint.TryLoadBodyOnly(p) && !p.checkpointRestoreFailed &&
            body.GetComponentsInChildren<Item>(true).Count(i => i.id == "bandage") == 1,
            "retry loaded the recovered checkpoint with exactly one saved item");
    }

    internal static void SetSavedProgress(ScavPlayer p) {
        p.body.skills.STR = 3;
        p.body.skills.expSTR = 17f;
        p.body.skills.UpdateExpBoundaries();
        p.body.eyeGone = p.body.bothEyesGone = false;
        if (p.body.mindWipe != null) {
            Object.DestroyImmediate(p.body.mindWipe);
            p.body.mindWipe = null;
        }
    }

    internal static void RequireDiskRestore(ScavPlayer p) {
        // The sequential fixture's first player has disconnected. Discard only
        // its in-memory holder to force the legacy player file path at layer 0.
        string id = p.GetPersistentId();
        var state = ServerMain.Server_LastPlayerStates[id];
        state.Discard();
        ServerMain.Server_LastPlayerStates.Remove(id);
    }

    internal static void CheckSaved(ScavPlayer p) {
        var body = p.body;
        Check(body.skills.STR == 3 && Mathf.Abs(body.skills.expSTR - 17f) < 1f && !body.bothEyesGone && !body.IsMindwiped(),
            $"legacy player save retained layer-0 progress for {p.playerName}: STR={body.skills.STR} XP={body.skills.expSTR} eyes={body.bothEyesGone} wipe={body.IsMindwiped()}");
        int count = body.GetComponentsInChildren<Item>(true).Count(i => i.id == "bandage");
        Check(count == 1, $"saved bandage survived the rejoin exactly once, count={count}");
    }

    internal static void RelayHostJump(ScavPlayer host) {
        var packet = Net.CreateWriter(NetmsgId.CLIENT_PlayerJumpRelay);
        packet.Put(host.netBody.netId);
        Net.Server_SendTo(DeliveryMethod.ReliableOrdered, packet, Guest().playerId);
    }

    static bool jumpObserved;
    static Body jumpBody;
    static int poolMode;
    internal static void PrepareJump(Body body, int mode) {
        jumpBody = body; jumpObserved = false; poolMode = mode;
    }

    internal static IEnumerator VerifyJump(Body body) =>
        Until(() => jumpObserved, $"remote jump applies velocity without usable footstep audio body={body.name} mode={poolMode}");

    internal static IEnumerator ProbeClientJump(Body host) {
        PrepareJump(host, 1);
        Net.Client_Send(DeliveryMethod.ReliableOrdered, Net.CreateWriter(NetmsgId.SERVER_PlayerJump));
        Signal("guest-jump-sent");
        yield return VerifyJump(host);
    }

    [HarmonyPatch(typeof(Body), nameof(Body.Jump))]
    static class ObserveJump {
        static bool Prepare() => Enabled;
        static void Prefix(Body __instance, ref System.Collections.Generic.Dictionary<string, AudioClip[]> __state) {
            if (__instance != jumpBody) return;
            var world = WorldGeneration.world;
            __state = world.footstepDict;
            world.footstepDict = new();
            if (poolMode != 0) world.footstepDict.Add("Concrete", new AudioClip[] { null });
            __instance.currentClimbable = null;
            __instance.standingOn = null;
            __instance.grounded = true;
            __instance.jumpCooldown = 0;
            __instance.forceWalk = false;
            __instance.movingAllowed = true;
        }
        static Exception Finalizer(Body __instance, System.Collections.Generic.Dictionary<string, AudioClip[]> __state, Exception __exception) {
            if (__state != null) {
                WorldGeneration.world.footstepDict = __state;
                jumpObserved |= __exception == null && __instance.rb.velocity.y > 0 && __instance.jumpCooldown > 0;
            }
            return __exception;
        }
    }

    internal static IEnumerator ChipServer() {
        yield return Until(() => File.Exists(At("chip-client-ready")), "connected client ready for chip layer transitions");
        var world = WorldGeneration.world;
        world.isMercRun = true;
        yield return world.RegenerateWorld();
        yield return PublishChip("1");
        string previous = WorldSnapshotTransfer.Token;
        var chip = world.chip.GetComponent<Item>();
        var guest = Guest();
        int slot = Array.FindIndex(guest.body.slots, s => s != null && s.transform.childCount == 0 && s.canPickUp);
        Check(slot >= 0, "guest has a free chip slot");
        guest.body.PickUpItem(chip, slot, true);
        Check(guest.body.GetItem(slot) == chip, "host observed real chip pickup");
        yield return Until(() => File.Exists(At("chip-picked")), "client cleared depth indicator after pickup");
        yield return world.RegenerateWorld();
        yield return PublishChip("2");
        var stale = Multiplayer.CreateNamedWriter("TogetherChipSite");
        stale.Put(2); stale.Put(previous); stale.Put(1); stale.Put(0u);
        stale.Put(true); stale.Put(500f); stale.Put(500f);
        Net.Server_SendTo(DeliveryMethod.ReliableOrdered, stale, Guest().playerId);
        Signal("chip-stale-sent");
        yield return Until(() => File.Exists(At("chip-stale-checked")), "client kept the second layer site after stale reply");
        Object.Destroy(world.chip.gameObject);
        yield return Until(() => File.Exists(At("chip-destroyed")), "client cleared depth indicator after destruction");
        Signal("initial.leave");
        yield return Until(() => ScavPlayer.AllPlayers.Count() == 1, "initial chip client disconnected");
        Signal("join-new");
        yield return Until(() => File.Exists(At("chip-late-cleared")), "late join on layer 2 sees no destroyed chip");
        Signal("new.leave");
        yield return Until(() => ScavPlayer.AllPlayers.Count() == 1, "late chip client disconnected");
        Signal("host.done");
    }

    static IEnumerator PublishChip(string phase) {
        var world = WorldGeneration.world;
        yield return Until(() => world.chip != null && Util.IsWorldGenerated(), "host generated chip site at layer " + phase);
        Vector2 position = world.chip.position;
        File.WriteAllText(At("chip-pos-" + phase), $"{position.x:R},{position.y:R}");
        yield return Until(() => File.Exists(At("chip-seen-" + phase)), "client sees chip from layer " + phase);
    }

    static Vector2 Site(string phase) {
        var coords = File.ReadAllText(At("chip-pos-" + phase)).Split(',');
        return new Vector2(float.Parse(coords[0]), float.Parse(coords[1]));
    }

    internal static IEnumerator ChipClient(string phase) {
        if (phase == "initial") {
            Signal("chip-client-ready");
            foreach (string layer in new[] { "1", "2" }) {
                yield return Until(() => File.Exists(At("chip-pos-" + layer)), "host sent layer " + layer + " site");
                Vector2 site = Site(layer);
                yield return Until(() => PlayerCamera.main.chipHeight is Vector2 actual && Vector2.Distance(actual, site) < .02f,
                    "client depth indicator and scanner input match host layer " + layer);
                yield return CheckScannerLine(site);
                Signal("chip-seen-" + layer);
                if (layer == "1") {
                    yield return Until(() => !PlayerCamera.main.chipHeight.HasValue, "picked chip clears client marker");
                    Signal("chip-picked");
                }
            }
            yield return Until(() => File.Exists(At("chip-stale-sent")), "host injected previous-generation reply");
            yield return null;
            Check(PlayerCamera.main.chipHeight is Vector2 current && Vector2.Distance(current, Site("2")) < .02f,
                "stale chip response cannot replace current site");
            Signal("chip-stale-checked");
            yield return Until(() => !PlayerCamera.main.chipHeight.HasValue, "destroyed chip clears client marker");
            Signal("chip-destroyed");
        } else {
            Check(WorldGeneration.world.biomeDepth == 2 && !PlayerCamera.main.chipHeight.HasValue, "late join reports no destroyed chip");
            Signal("chip-late-cleared");
        }
        yield return Until(() => File.Exists(At(phase + ".leave")), "server released chip fixture client");
        Signal(phase + ".done");
        Multiplayer.ShutdownNetwork();
    }

    static Talker scannerTalker;
    static string scannerLine;
    static IEnumerator CheckScannerLine(Vector2 site) {
        var slot = ScavPlayer.LocalPlayer.body.slots.First(s => s != null && s.transform.childCount == 0);
        var world = WorldGeneration.world;
        var go = Object.Instantiate(Resources.Load<GameObject>("nanotechscanner"), site + Vector2.up * 10f, Quaternion.identity);
        scannerTalker = go.GetComponent<Talker>();
        scannerLine = null;
        go.transform.SetParent(slot.transform, true);
        try {
            float distance = world.totalTraveled + (world.halfHeight - site.y) * .3f;
            string expected = Locale.GetOther("nanotechdepthinitial" + (site.x > 0 ? "right" : "left"))
                .Replace("<>", Mathf.RoundToInt(Units.ConvertDistance(distance)) + Units.DistanceUnit());
            yield return Until(() => scannerLine == expected, $"native NanoTechScanner line used the host depth and direction at layer {world.biomeDepth}", 5);
        } finally {
            scannerTalker = null;
            Object.Destroy(go);
        }
    }

    [HarmonyPatch(typeof(Talker), nameof(Talker.Talk), typeof(string), typeof(Limb), typeof(bool), typeof(bool))]
    static class ObserveScannerLine {
        static bool Prepare() => ChipTest;
        static void Prefix(Talker __instance, string __0) {
            if (__instance == scannerTalker) scannerLine = __0;
        }
    }

    internal static void PlacePumpPair(Vector2 spawn) {
        if (!Flag("--mp-pump-snapshot-check")) return;
        var pod = Resources.Load<GameObject>("Lifepod");
        var prefab = pod.transform.Cast<Transform>().FirstOrDefault(t => t.GetComponentInChildren<LifepodPump>(true) != null);
        Check(prefab != null, "lifepod template contains the real pump");
        var world = WorldGeneration.world;
        float edge = world.halfWidth - WorldGeneration.CHUNKSIZE;
        var remote = new[] { new Vector2(-edge, spawn.y - 20), new Vector2(edge, spawn.y - 20) }
            .OrderByDescending(point => Mathf.Abs(point.x - spawn.x)).First();
        Check(!SharedMain.PositionIsInSimulatedChunk(remote), "pump fixture is outside the host and guests' simulation chunks");
        var positions = new[] { remote, spawn + new Vector2(-45, -20) };
        for (int i = 0; i < positions.Length; i++) {
            GameObject root = null;
            for (int attempt = 0; attempt < 40; attempt++) {
                root = Object.Instantiate(prefab.gameObject, positions[i], Quaternion.identity, WorldGeneration.world.worldGrid.transform);
                if (LifepodPumpSync.HasPump(root) == (i == 0)) break;
                Object.Destroy(root);
                root = null;
            }
            Check(root != null, i == 0 ? "host Awake roll kept a real pump" : "host Awake roll removed a real pump");
        }
        File.WriteAllText(At("pump-fixture"), Newtonsoft.Json.JsonConvert.SerializeObject(positions.Select(p => new[] { p.x, p.y })));
    }

    internal static void CheckPumpSnapshot(WorldObjectDocument doc) {
        if (!Flag("--mp-pump-snapshot-check")) return;
        var expected = Newtonsoft.Json.JsonConvert.DeserializeObject<float[][]>(File.ReadAllText(At("pump-fixture")));
        for (int i = 0; i < expected.Length; i++) {
            var point = new Vector2(expected[i][0], expected[i][1]);
            var record = doc.backgrounds.Single(b => Vector2.Distance(point, new Vector2(b.matrix[3], b.matrix[7])) < .1f);
            Check(record.hasPump == (i == 0), $"snapshot encoded host pump presence {i == 0} at {point}");
            var root = Object.FindObjectsOfType<WorldSnapshotRestored>(true).Single(m => m.networkKey == record.networkKey);
            var pump = root.GetComponentInChildren<LifepodPump>(true);
            Check((pump != null) == (i == 0), $"snapshot restored pump presence {i == 0}, client={Net.IsClient}");
            if (pump != null) {
                var world = WorldGeneration.world;
                Vector2 pumpPosition = pump.transform.position;
                Check(pump.pumpMin == world.WorldToBlockPos(pumpPosition + new Vector2(-8.5f, -.5f)) &&
                      pump.pumpMax == world.WorldToBlockPos(pumpPosition + new Vector2(.5f, -.5f)) &&
                      pump.pumpOut == world.WorldToBlockPos(pumpPosition + new Vector2(2.5f, -2.5f)),
                    $"restored pump bounds initialized, client={Net.IsClient}");
                Check(pump.PumpLoop().MoveNext() == Net.IsServer, $"only host runs the restored pump loop, client={Net.IsClient}");
            }
        }
    }

    internal static IEnumerator CheckPumpFluid() {
        if (!Flag("--mp-pump-snapshot-check")) yield break;
        var expected = Newtonsoft.Json.JsonConvert.DeserializeObject<float[][]>(File.ReadAllText(At("pump-fixture")));
        Vector2 location = new(expected[0][0], expected[0][1]);
        var root = Object.FindObjectsOfType<WorldSnapshotRestored>(true)
            .Single(m => Vector2.Distance(m.transform.position, location) < .1f &&
                m.TryGetComponent<BuildingEntity>(out var building) && building.id.Contains("SNAP:Lifepod|"));
        var pump = root.GetComponentInChildren<LifepodPump>(true);
        Check(pump != null, "host can operate the restored pump");
        Check(root.gameObject.activeInHierarchy && pump.isActiveAndEnabled && !ChunkSleep.IsSleeping(root.gameObject) &&
            !SharedMain.PositionIsInSimulatedChunk(location), "restored pump stays active outside the simulation chunks before anyone approaches");
        Vector2Int input = pump.pumpMin;
        Vector2Int output = pump.pumpOut;
        var fluids = FluidManager.main;
        byte oldIn = fluids.GetLiquid(input.x, input.y), oldOut = fluids.GetLiquid(output.x, output.y);
        try {
            fluids.SetLiquid(input.x, input.y, 7);
            fluids.SetLiquid(output.x, output.y, 0);
            yield return Until(() => fluids.GetLiquid(input.x, input.y) == 0 && fluids.GetLiquid(output.x, output.y) == 7,
                "the restored pump coroutine drained its inlet while the host remained far away", 10);
            Check(root.gameObject.activeInHierarchy && !ChunkSleep.IsSleeping(root.gameObject) &&
                !SharedMain.PositionIsInSimulatedChunk(location), "the pump drained with its building still active and far away");
            File.WriteAllText(At("pump-fluid-cells"), $"{input.x},{input.y},{output.x},{output.y}");
            WorldChunkSync.Server_SendFluidChunk(WorldChunkSync.BlockPosToSyncchunkCoordinate(input), Guest(), true);
            WorldChunkSync.Server_SendFluidChunk(WorldChunkSync.BlockPosToSyncchunkCoordinate(output), Guest(), true);
            yield return Until(() => File.Exists(At("pump-fluid-received")), "client applied the real host fluid chunk for the pump");
        } finally {
            fluids.SetLiquid(input.x, input.y, oldIn);
            fluids.SetLiquid(output.x, output.y, oldOut);
        }
    }

    [HarmonyPatch(typeof(WorldChunkSync), "ClientReceiver_WorldFluidTilemapChunk")]
    static class ObservePumpChunk {
        static bool done;
        static bool Prepare() => Flag("--mp-pump-snapshot-check");
        static void Postfix() {
            if (done || !File.Exists(At("pump-fluid-cells"))) return;
            var cells = File.ReadAllText(At("pump-fluid-cells")).Split(',').Select(int.Parse).ToArray();
            var fluids = FluidManager.main;
            if (fluids == null || fluids.GetLiquid(cells[0], cells[1]) != 0 || fluids.GetLiquid(cells[2], cells[3]) != 7)
                return;
            done = true;
            Check(true, "observed pump inlet and outlet values in received liquid grid");
            Signal("pump-fluid-received");
        }
    }

    [HarmonyPatch(typeof(Plugin), "Update")]
    static class VerifyAudio {
        static bool done;
        static bool Prepare() => Flag("--mp-verify-headless-audio") || Flag("--mp-verify-audio-engine");
        static void Postfix() {
            if (done) return;
            done = true;
            var disabled = AccessTools.Property(typeof(AudioSettings), "unityAudioDisabled");
            bool engineDisabled = disabled != null && (bool)disabled.GetValue(null);
            if (Flag("--mp-verify-audio-engine")) {
                int rate = AudioSettings.outputSampleRate;
                log.l($"[audio-test] batch={Application.isBatchMode} unityAudioDisabled={engineDisabled} outputSampleRate={rate}");
                Check(Application.isBatchMode && disabled != null && !engineDisabled && rate > 0,
                    "Unity audio engine remains enabled with a usable output sample rate");
                return;
            }
            AudioListener.volume = 0f;
            log.l($"[silent-test] batch={Application.isBatchMode} unityAudioDisabled={engineDisabled} volume={AudioListener.volume}");
            Check(Application.isBatchMode && engineDisabled, "headless fixture verified Unity audio engine disabled");
        }
    }
}
#endif
