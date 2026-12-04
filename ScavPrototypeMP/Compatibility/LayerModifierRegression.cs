#if FULLGAME && TESTING
using CasualtiesTogetherUtils;
using Newtonsoft.Json.Linq;
using System;
using System.Collections;
using System.IO;
using System.Linq;
using UnityEngine;
using Object = UnityEngine.Object;

namespace Together;

// Opt-in extension of the real two-process checkpoint fixture.
internal static class LayerModifierRegression {
    static readonly string[] args = Environment.GetCommandLineArgs();
    static readonly string option = args.FirstOrDefault(a => a.StartsWith("--mp-layer-modifier-test=", StringComparison.Ordinal));
    static readonly bool legacy = args.Contains("--mp-layer-modifier-legacy");
    static readonly bool descend = args.Contains("--mp-layer-modifier-descend");
    internal static bool Enabled => option != null;
    static int Index => int.Parse(option.Substring(option.IndexOf('=') + 1));
    static string Folder => SavesystemPatch.mpsavefolder;
    static bool started, scheduled;
    static bool Ready => Util.IsWorldGenerated() && WorldGeneration.world.worldExists && !SharedMain.LocalWorldIsGenerating && ScavPlayer.LocalPlayer?.body != null;
    static bool LobbyReady => !CharacterReadyGate.Blocked && CharacterLobby.HostChosen && CharacterLobby.MissingReadyCount == 0;
    static string Marker(string name) => Path.Combine(Folder, "modifier-" + name);
    static void Signal(string name) => File.WriteAllText(Marker(name), "PASS");
    static void Check(bool ok, string message) {
        log.l("[modifier-test] " + (ok ? "PASS " : "FAIL ") + message);
        if (ok) return;
        File.WriteAllText(Path.Combine(Folder, "failed"), message);
        throw new InvalidOperationException(message);
    }

    internal static void Tick() {
        SteamManager.disableAchievements = true;
        if (CharacterLobby.ShouldShowPanel) CharacterLobby.ConfirmPanel();
        if (Net.IsClient && !Util.IsInWorld() && CharacterLobby.LocalPlayerChosen && !CharacterLobby.LocalPlayerReady)
            CharacterLobby.ToggleReady();
        if (Net.IsServer && !Util.IsInWorld() && CharacterLobby.ShouldShowPanel && !CharacterLobby.HostChosen)
            CharacterLobby.ConfirmPanel();
        if (Net.IsServer && !started && PreRunScript.instance != null && LobbyReady && ScavPlayer.ClientIdToPlayerDict.Count >= 2) {
            started = true;
            Multiplayer.rules.sv_cheats = true;
            PreRunScript.instance.runSettings["layermodifierchance"] = 0f;
            PreRunScript.instance.runSettings["unchipped"] = false;
            PreRunScript.instance.StartRun();
        }
        if (!Ready || scheduled) return;
        scheduled = true;
        Directory.CreateDirectory(Folder);
        Util.StartCoroutine(Net.IsServer ? Host() : Guest());
    }

    static int ActiveIndex => WorldMP.GetLayerModifier()?.modifierIndex ?? -1;
    static SpiderHandler[] Crawlers() => Object.FindObjectsOfType<SpiderHandler>(true)
        .Where(s => s.gameObject.name.StartsWith("shadecrawler", StringComparison.OrdinalIgnoreCase)).ToArray();

    static void CheckEffect(string stage, int expected) {
        var world = WorldGeneration.world;
        string side = Net.IsServer ? "host" : "guest";
        Check(ActiveIndex == expected, $"{side} {stage} depth={world.biomeDepth} index={ActiveIndex} expected={expected}");
        if (expected is 1 or 2)
            Check(world.temperatureOffset == (expected == 1 ? 4f : 8f), $"{side} {stage} temperatureOffset={world.temperatureOffset}");
        if (expected == 10)
            Check(WorldGeneration.unchipped && ScavPlayer.LocalPlayer.unchipped && !ScavPlayer.LocalPlayer.modUnchipped,
                $"{side} {stage} solar flare temporarily disables the chip");
        log.l($"[modifier-test] {side} {stage} crawlers={Crawlers().Length} title={Locale.GetOther("layermodifier" + expected)}");
    }

    static IEnumerator Host() {
        yield return new WaitUntil(() => File.Exists(Marker("guest-ready")) && !DeferredPlayerSaveRestore.InProgress);
        var world = WorldGeneration.world;
        int depth = world.biomeDepth;
        int before = Crawlers().Length;
        Con.RunCommand("applylayermodifier " + Index);
        CheckEffect("before save", Index);
        if (Index == 8) Check(Crawlers().Length > before, $"infestation spawned crawlers before save {before}->{Crawlers().Length}");
        Check(SaveCurrentLayerExit.Request(), "current-layer Save and exit requested");
        yield return new WaitUntil(() => Util.IsInMainMenu() && !SaveCurrentLayerExit.IsSaving && PreRunScript.instance != null);
        string path = Path.Combine(Folder, SavesystemPatch.mpsaveheaderfile);
        var header = JObject.Parse(File.ReadAllText(path));
        Check(header.Value<bool>("LEVEL") && header.Value<int>("MODIFIER") == Index, $"saved LEVEL=true MODIFIER={Index}");
        if (legacy) { header.Remove("MODIFIER"); File.WriteAllText(path, header.ToString()); }
        Signal("saved");
        yield return new WaitUntil(() => LobbyReady);
        PreRunScript.instance.LoadRun();
        yield return new WaitUntil(() => Ready && WorldGeneration.world != world && !DeferredPlayerSaveRestore.InProgress);
        Check(WorldGeneration.world.biomeDepth == depth && WorldSnapshotTransfer.Applied, "host restored the same layer from terrain snapshot");
        CheckEffect("after load", legacy ? -1 : Index);
        if (Index == 8 && !legacy) {
            var crawlers = Crawlers();
            Check(crawlers.Length > before, $"host regenerated infestation crawlers: baseline={before} loaded={crawlers.Length}");
            var guest = ScavPlayer.ClientIdToPlayerDict.Values.Single(p => !p.IsLocal);
            var target = crawlers.OrderBy(c => Vector2.Distance(c.transform.position, guest.pos)).First();
            guest.Server_TeleportCharacter((Vector2)target.transform.position + new Vector2(4f, 3f));
        }
        yield return new WaitUntil(() => File.Exists(Marker("guest-loaded")));
        if (descend) {
            WorldGeneration.world.StartCoroutine("RegenerateWorld", false);
            yield return new WaitUntil(() => Ready && WorldGeneration.world.biomeDepth != depth);
            CheckEffect("next layer", -1);
            header = JObject.Parse(File.ReadAllText(path));
            Check(!header.Value<bool>("LEVEL") && header.Value<int>("MODIFIER") == -1, "transition checkpoint has no previous modifier");
            yield return new WaitUntil(() => File.Exists(Marker("guest-descended")));
        }
        File.WriteAllText(Path.Combine(Folder, "host.done"), "PASS");
    }

    static IEnumerator Guest() {
        var world = WorldGeneration.world;
        int depth = world.biomeDepth;
        Signal("guest-ready");
        yield return new WaitUntil(() => File.Exists(Marker("saved")) && Ready && WorldSnapshotTransfer.Applied);
        int expected = legacy ? -1 : Index;
        float until = Time.realtimeSinceStartup + 10f;
        while (ActiveIndex != expected && Time.realtimeSinceStartup < until) yield return null;
        Check(WorldGeneration.world.biomeDepth == depth && WorldGeneration.world != world, "guest restored the same layer from terrain snapshot");
        CheckEffect("after load", expected);
        if (expected == 8) {
            until = Time.realtimeSinceStartup + 15f;
            while (Crawlers().Length == 0 && Time.realtimeSinceStartup < until) yield return new WaitForSecondsRealtime(.25f);
            Check(Crawlers().Length > 0, "guest received host-generated infestation creatures");
        }
        Signal("guest-loaded");
        if (descend) {
            yield return new WaitUntil(() => Ready && WorldGeneration.world.biomeDepth != depth);
            CheckEffect("next layer", -1);
            Signal("guest-descended");
        }
    }
}
#endif
