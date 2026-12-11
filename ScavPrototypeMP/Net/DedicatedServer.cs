using System;
using System.Collections;
using System.IO;
using System.Linq;
using CasualtiesTogetherUtils;
using Steamworks;
using UnityEngine;

namespace Together;

internal static class DedicatedServer {
    internal static bool Active { get; private set; }
    internal static string Profile { get; private set; }
    internal static string Root { get; private set; }
    internal static int SaveSlot { get; private set; } = 1;
    static FileStream instanceLock;
    static bool quitRequested, quitAllowed, saving;
    static double quitDeadline;
    static DedicatedSettings settings;
    static string requestedRun;
    static bool lobbyAttempted, wasReady;
#if FULLGAME
    static HeadlessLaunch.ChildContext paired;
#endif
    internal static bool AuthorizingRun { get; private set; }
    internal static bool Ready => Active && Net.IsRunning && Net.IsDedicatedServer && Net.ServerEntityManager != null &&
        KSteam.IS_IN_LOBBY && Net.Transport is TransportSteamworks steam && steam.listenSocket != HSteamListenSocket.Invalid;

    internal static string Arg(string[] args, string key) {
        int i = Array.LastIndexOf(args, key);
        if (i < 0) return null;
        if (i + 1 >= args.Length || args[i + 1].StartsWith("--", StringComparison.Ordinal))
            throw new ArgumentException($"Missing value for {key}.");
        return args[i + 1];
    }

    internal static bool Initialize(bool legacyDedicated) {
        var args = Environment.GetCommandLineArgs();
        Active = args.Contains("--mp-dedicated") || (legacyDedicated && Util.GameIsFull());
        if (!Active) return true;
        try {
#if FULLGAME
            if (!Util.GameIsFull()) throw new InvalidOperationException("Dedicated hosting requires Fullgame.");
#else
            throw new InvalidOperationException("Dedicated hosting requires Fullgame.");
#endif
            Profile = Arg(args, "--mp-profile") ?? "default";
            Root = GetProfilePath(Profile);
            Directory.CreateDirectory(Root);
            RequireRegularDirectory(Root);
            var lockPath = Path.Combine(Path.GetDirectoryName(Root), "instance.lock");
            if (File.Exists(lockPath) && (File.GetAttributes(lockPath) & FileAttributes.ReparsePoint) != 0)
                throw new IOException("Dedicated profile lock points outside the profile.");
            instanceLock = new FileStream(lockPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);

            var slot = Arg(args, "--mp-save-slot");
            if (slot != null) {
                if (!int.TryParse(slot, out int parsed) || parsed is < 1 or > 5)
                    throw new ArgumentException("--mp-save-slot must be 1–5.");
                SaveSlot = parsed;
            }
            if (args.Contains("--mp-new") && args.Contains("--mp-load"))
                throw new ArgumentException("Choose one of --mp-new and --mp-load.");
            requestedRun = args.Contains("--mp-new") ? "new" : args.Contains("--mp-load") ? "load" : null;
            var save = Path.Combine(Root, "mp_save");
            if (Directory.Exists(save)) {
                RequireRegularDirectory(save);
                var pending = new System.Collections.Generic.Stack<string>();
                pending.Push(save);
                while (pending.Count != 0) {
                    foreach (var entry in Directory.EnumerateFileSystemEntries(pending.Pop())) {
                        var attributes = File.GetAttributes(entry);
                        if ((attributes & FileAttributes.ReparsePoint) != 0)
                            throw new IOException("Dedicated save paths must be stored inside the profile.");
                        if ((attributes & FileAttributes.Directory) != 0) pending.Push(entry);
                    }
                }
            }
            SavesystemPatch.savedatapathreplacement = save;
            settings = DedicatedSettings.Read();
            ApplyHeadlessSettings();
#if FULLGAME
            paired = HeadlessLaunch.ChildContext.Read(args);
#endif
            Application.wantsToQuit += WantsToQuit;
            return true;
        } catch (Exception ex) {
            Plugin.Logger.LogError($"Dedicated profile could not start: {ex.Message}");
            Release();
            quitAllowed = true;
            Application.Quit(1);
            return false;
        }
    }

    internal static bool IsInstanceRunning() {
        var path = Path.Combine(Application.persistentDataPath, "mp_dedicated", "instance.lock");
        if (!File.Exists(path)) return false;
        try {
            using var probe = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            return false;
        } catch (IOException) { return File.Exists(path); }
        catch (UnauthorizedAccessException) { return true; }
    }

    internal static string GetProfilePath(string profile) {
        if (profile == null || profile.Length is < 1 or > 40 || profile.Any(c =>
            !(c is >= 'A' and <= 'Z' or >= 'a' and <= 'z' or >= '0' and <= '9' or '-' or '_')))
            throw new ArgumentException("Use 1–40 ASCII letters, digits, dashes or underscores for --mp-profile.");
        var profiles = Path.Combine(Application.persistentDataPath, "mp_dedicated");
        Directory.CreateDirectory(profiles);
        RequireRegularDirectory(profiles);
        var root = Path.Combine(profiles, "profile-" + profile.ToLowerInvariant());
        if (Directory.Exists(root)) RequireRegularDirectory(root);
        return root;
    }

    static void RequireRegularDirectory(string path) {
        if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
            throw new IOException("Dedicated profile directories must reside inside the dedicated save root.");
    }

    static bool WantsToQuit() {
        if (quitAllowed) return true;
        RequestShutdown();
        return false;
    }

    internal static void RequestShutdown() {
        if (quitRequested || quitAllowed) return;
        quitRequested = true;
        quitDeadline = Time.realtimeSinceStartupAsDouble + 20;
        Plugin.Logger.LogInfo("Dedicated shutdown requested.");
    }

    internal static bool Stopping => quitRequested;

    internal static IEnumerator Start() {
        DedicatedConsole.Open();
        ApplyHeadlessSettings();
        double deadline = Time.realtimeSinceStartupAsDouble + 30;
        while (PreRunScript.instance == null && !Stopping && Time.realtimeSinceStartupAsDouble < deadline)
            yield return null;
        if (Stopping) yield break;
        if (PreRunScript.instance == null) {
            Plugin.Logger.LogError("Dedicated menu did not initialize. Use 'lobby' to retry once the menu is ready.");
            yield break;
        }
        Plugin.SkipMainMenuIntro();
        PrepareScenePresentation(UnityEngine.SceneManagement.SceneManager.GetActiveScene());
        StartLobby();
    }

    static void StartLobby() {
        if (!Plugin.SUCCESFULLY_INITIALIZED || PreRunScript.instance == null || Stopping || Net.IsRunning)
            throw new InvalidOperationException("The dedicated menu must be ready and offline before opening a lobby.");
        lobbyAttempted = true;
        settings.Apply();
        if (!KSteam.Loaded) KSteam.CheckSteam();
        if (!TransportSteamworks.OnWantToHostLobby(Net.NetType.DedicatedServer, settings.LobbyType))
            Plugin.Logger.LogError("Dedicated Steam lobby could not start. Use 'lobby' to retry.");
    }

    internal static void ApplyHeadlessSettings() {
        if (!Active || settings == null) return;
        if (AudioListener.volume != 0f) AudioListener.volume = 0f;
        if (!AudioListener.pause) AudioListener.pause = true;
        if (QualitySettings.vSyncCount != 0) QualitySettings.vSyncCount = 0;
        if (Application.targetFrameRate != settings.Fps) Application.targetFrameRate = settings.Fps;
    }

    internal static void PrepareScenePresentation(UnityEngine.SceneManagement.Scene scene) {
        if (!Active) return;
        foreach (var root in scene.GetRootGameObjects()) {
            foreach (var camera in root.GetComponentsInChildren<Camera>(true)) {
                // Stock simulation still resolves Camera.main. Keep the scene
                // reference while excluding every render layer from it.
                camera.cullingMask = 0;
                if (!camera.CompareTag("MainCamera")) camera.enabled = false;
            }
            foreach (var canvas in root.GetComponentsInChildren<Canvas>(true)) canvas.enabled = false;
        }
    }

    internal static void Tick() {
        if (!Active || settings == null || quitAllowed) return;
        DedicatedConsole.Tick();
#if FULLGAME
        paired?.Tick();
#endif
        TickShutdown();
        if (Stopping || quitAllowed) return;
        MpSkinSync.Tick();
        bool ready = Ready;
        if (ready && !wasReady)
            Plugin.Logger.LogInfo($"Dedicated READY profile={Profile} lobby={KSteam.LobbyId.m_SteamID} fps={settings.Fps}.");
        if (!ready && wasReady) Plugin.Logger.LogWarning("Dedicated Steam lobby is no longer ready.");
        wasReady = ready;
#if FULLGAME
        if (ready && requestedRun != null && PreRunScript.instance != null && !Util.IsInWorld() &&
            !WorldMP.IsMenuLoadPending && !CharacterReadyGate.Blocked && CharacterLobby.MissingReadyCount == 0 &&
            ScavPlayer.ClientIdToPlayerDict.Count >= Multiplayer.rules.AutoMinPlrsToStart) {
            string mode = requestedRun;
            requestedRun = null;
            AuthorizingRun = true;
            try {
                if (mode == "load") {
                    SaveSlots.PrepareDedicatedLoad(SaveSlot);
                    PreRunScript.instance.LoadRun();
                } else {
                    if (SaveSlots.Store.Read(SaveSlot) != null)
                        throw new IOException("The selected dedicated slot already holds a save. Use load or select an empty slot.");
                    PreRunScript.instance.runSettings = WorldMP.GetNormalRunSettings();
                    PreRunScript.instance.StartRun();
                }
            } catch (Exception ex) {
                SaveSlots.CancelLoad();
                Plugin.Logger.LogError($"Dedicated {mode} request failed: {ex.Message}");
            } finally { AuthorizingRun = false; }
        }
#endif
    }

    internal static void RunCommand(string line) {
        if (line.Length == 0) return;
        int separator = line.IndexOf(' ');
        string command = (separator < 0 ? line : line.Substring(0, separator)).ToLowerInvariant();
        switch (command) {
            case "status":
                DedicatedConsole.Write($"ready={Ready} lobbyRequested={lobbyAttempted} lobby={KSteam.LobbyId.m_SteamID} players={ScavPlayer.ClientIdToPlayerDict.Count} fps={ServerMain.CURRENT_FPS} run={requestedRun ?? "none"}");
                break;
            case "lobby": StartLobby(); break;
            case "new":
            case "load":
                if (Stopping || Util.IsInWorld() || WorldMP.IsMenuLoadPending)
                    throw new InvalidOperationException("A run can only be requested from the dedicated lobby.");
                requestedRun = command;
                DedicatedConsole.Write($"Requested {command} in slot {SaveSlot}. Waiting for players to ready up.");
                break;
            case "save":
                SaveCheckpoint();
                DedicatedConsole.Write($"Saved dedicated slot {SaveSlot}.");
                break;
            case "say":
                if (!Ready || separator < 0 || !Chat.ValidateChatMessage(line.Substring(separator + 1)))
                    throw new ArgumentException("Enter a valid message while the lobby is ready.");
                Chat.Server_ChatAnnouncement(line.Substring(separator + 1));
                break;
            case "net-main":
                if (Net.Transport is TransportSteamworks steam) steam.FallBackToMainThreadReceive();
                break;
            case "stop": RequestShutdown(); break;
            default: DedicatedConsole.Write("Commands: status, lobby, new, load, save, say <message>, net-main, stop"); break;
        }
    }

    internal static void TickShutdown() {
        if (!Active || quitAllowed) return;
        if (!quitRequested) return;
        if (WorldMP.IsMenuLoadPending && !Util.IsInWorld() && Time.realtimeSinceStartupAsDouble < quitDeadline) return;
        if (Net.IsRunning && Util.IsInWorld()) {
            if (!Util.IsWorldGenerated() || WorldGeneration.world.generatingWorld || WorldGeneration.world.doingRegen
#if FULLGAME
                || DeferredPlayerSaveRestore.InProgress || SaveSlots.Busy
#endif
                ) {
                if (Time.realtimeSinceStartupAsDouble < quitDeadline) return;
                CancelShutdown("The world or checkpoint did not settle before the shutdown deadline.");
                return;
            }
            try { SaveCheckpoint(); }
            catch (Exception ex) { CancelShutdown(ex.Message); return; }
        }
        MultiplayerQuit.StopTransport();
        quitAllowed = true;
        DedicatedConsole.Close();
        Application.Quit();
    }

    static void CancelShutdown(string reason) {
        quitRequested = false;
        Plugin.Logger.LogError($"Dedicated shutdown cancelled. Save could not complete: {reason}");
    }

    internal static void SaveCheckpoint() {
#if FULLGAME
        if (saving) throw new InvalidOperationException("A dedicated checkpoint is already in progress.");
        if (!Net.IsDedicatedServer || !Util.IsWorldGenerated() || WorldGeneration.world == null)
            throw new InvalidOperationException("Wait for a generated dedicated world before saving.");
        saving = true;
        try {
            var world = WorldGeneration.world;
            SaveSlots.WithTarget(SaveSlot, null, () => SaveSlots.Commit(() => SaveCurrentLayerExit.WriteAndValidate(world, world.biomeDepth)));
        } finally { saving = false; }
#endif
    }

    internal static void Release() {
        if (!Active) return;
        Application.wantsToQuit -= WantsToQuit;
#if FULLGAME
        paired?.Dispose();
        paired = null;
#endif
        DedicatedConsole.Close();
        instanceLock?.Dispose();
        instanceLock = null;
    }
}
