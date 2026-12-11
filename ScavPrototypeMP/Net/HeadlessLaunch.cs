#if FULLGAME
using System;
using System.Collections;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using BepInEx.Configuration;
using CasualtiesTogetherUtils;
using UnityEngine;

namespace Together;

internal static class HeadlessLaunch {
    const string TokenVariable = "TOGETHER_OWNER_KEY";
    const string LaunchVariable = "TOGETHER_OWNER_LAUNCH";
    const string ParentVariable = "TOGETHER_OWNER_PARENT";
    const string SteamVariable = "TOGETHER_OWNER_STEAM";
    const string ChildSwitch = "--mp-owner-paired";
    static ConfigEntry<bool> showMenu;
    static ConfigEntry<string> launchProfile;
    static Process child;
    static BootConfigLease boot;
    static byte[] key;
    static string receipt;
    static double deadline;
    static OwnerPipe.Client connecting;
    static bool waiting, stopping;
    internal static bool HasRunningChild => child != null && !child.HasExited;

    internal static void Configure(ConfigFile config) {
        if (DedicatedServer.Active) return;
        showMenu = config.Bind("Dedicated", "ShowLaunchMenu", false, "Show the paired dedicated lobby button.");
        launchProfile = config.Bind("Dedicated", "LaunchProfile", "local", "Isolated dedicated profile used by the paired process.");
    }

    internal static void Draw() {
        if (showMenu?.Value != true || !Util.GameIsFull() || DedicatedServer.Active || Net.IsRunning || Util.IsInWorld()) return;
        bool enabled = GUI.enabled;
        try {
            GUI.enabled = enabled && !waiting && !stopping;
            if (GUILayout.Button(child == null ? "Launch dedicated lobby" : "Join local dedicated lobby")) Begin();
        } finally { GUI.enabled = enabled; }
        if (waiting) GUILayout.Label("Waiting for the dedicated lobby…");
    }

    static void Begin() {
        try {
            if (!KSteam.Loaded) throw new InvalidOperationException("Start the game with Steam before launching a paired lobby.");
            if (UIMainMenu.USERINPUT_NAME.Length < 3 || UIMainMenu.USERINPUT_NAME != Multiplayer.SanitizeTextInput(UIMainMenu.USERINPUT_NAME))
                throw new ArgumentException("A valid local player name is required.");
            if (child == null) {
                if (DedicatedServer.IsInstanceRunning())
                    throw new InvalidOperationException("A dedicated server is already running for this Windows user.");
                string profile = launchProfile.Value;
                string root = DedicatedServer.GetProfilePath(profile);
                string launch = Guid.NewGuid().ToString("N");
                receipt = Path.Combine(root, $"owner-{launch}.ready");
                key = OwnerPipe.RandomBytes();
                boot = new BootConfigLease(Path.Combine(Application.dataPath, "boot.config"));
                using var parent = Process.GetCurrentProcess();
                string parentIdentity = FormattableString.Invariant($"{parent.Id}:{parent.StartTime.ToUniversalTime().Ticks}");
                string steamId = KSteam.GetLocalUserSteamID().m_SteamID.ToString(CultureInfo.InvariantCulture);
                string executable = BepInEx.Paths.ExecutablePath;
                var env = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) {
                    [TokenVariable] = Convert.ToBase64String(key), [LaunchVariable] = launch,
                    [ParentVariable] = parentIdentity, [SteamVariable] = steamId
                };
                // The child writes its own Player.log. Keep it away from the parent Unity log.
                string logFile = Path.Combine(root, $"unity-{launch}.log");
                Directory.CreateDirectory(root);
                child = StartProcess(executable, $"-batchmode -logFile \"{logFile}\" --mp-dedicated {ChildSwitch} --mp-profile {profile}", env);
            }
            waiting = true;
            deadline = Time.realtimeSinceStartupAsDouble + 90;
        } catch (Exception ex) {
            RestoreBoot();
            Multiplayer.DoMultiplayerStatusMessageError($"Dedicated lobby did not launch: {ex.Message}");
        }
    }

    internal static void Tick() {
        if (child == null) return;
        try {
            if (child.HasExited) {
                if (waiting) Multiplayer.DoMultiplayerStatusMessageError("The dedicated child exited before becoming ready.");
                ReleaseChild();
                return;
            }
            if (connecting != null) {
                if (connecting.Accepted) {
                    Multiplayer.DoMultiplayerStatusMessageLog("Joined the local dedicated lobby. Choose a character and ready up.");
                    connecting = null;
                } else if (!ReferenceEquals(Net.Transport, connecting)) connecting = null;
            }
            if (!waiting) return;
            if (Time.realtimeSinceStartupAsDouble >= deadline) {
                if (boot != null) StopChild();
                throw new IOException("The dedicated lobby did not signal readiness.");
            }
            if (Net.IsRunning || Util.IsInWorld()) {
                waiting = false;
                if (boot != null) StopChild();
                RestoreBoot();
                return;
            }
            if (!TryReadReady(out int port)) return;
            waiting = false;
            RestoreBoot();
            Net.ShutdownReset();
            var transport = new OwnerPipe.Client(port, key);
            try {
                Net.TransportCreated(Net.NetType.Client, false);
                Net.Transport = connecting = transport;
            } catch {
                transport.Shutdown();
                Net.ShutdownReset();
                throw;
            }
        } catch (Exception ex) {
            waiting = false;
            RestoreBoot();
            Multiplayer.DoMultiplayerStatusMessageError($"Could not join the dedicated lobby: {ex.Message}");
        }
    }

    static bool TryReadReady(out int port) {
        port = 0;
        if (!File.Exists(receipt)) return false;
        string text = ReadSmallFile(receipt);
        var parts = text.Split('|');
        if (parts.Length != 4 || !int.TryParse(parts[0], out int pid) || pid != child.Id ||
            !int.TryParse(parts[1], out port) || port is < 1 or > 65535 || !ulong.TryParse(parts[2], out ulong lobby) || lobby == 0)
            return false;
        byte[] expected = OwnerPipe.Sign(key, (byte)'R', Encoding.UTF8.GetBytes(string.Join("|", parts.Take(3))));
        return CryptographicOperations.FixedTimeEquals(expected, Convert.FromBase64String(parts[3]));
    }

    static void StopChild() {
        if (child == null || child.HasExited) return;
        stopping = true;
        try {
            var data = Encoding.UTF8.GetBytes(child.Id.ToString(CultureInfo.InvariantCulture));
            Publish(receipt + ".stop", Convert.ToBase64String(OwnerPipe.Sign(key, (byte)'Q', data)));
        } catch (Exception ex) { Plugin.Logger.LogWarning($"Dedicated stop request could not be delivered: {ex.Message}"); }
    }

    internal static void Close() {
        if (boot != null) StopChild();
        ReleaseChild();
    }

    static void ReleaseChild() {
        RestoreBoot();
        if (child?.HasExited == true && receipt != null) {
            TryDelete(receipt);
            TryDelete(receipt + ".stop");
        }
        child?.Dispose();
        child = null;
        key = null;
        receipt = null;
        connecting = null;
        waiting = stopping = false;
    }

    static void RestoreBoot() {
        var lease = boot;
        boot = null;
        try { lease?.Dispose(); }
        catch (Exception ex) { Plugin.Logger.LogError($"Could not restore boot.config: {ex.Message}"); }
    }

    static void Publish(string path, string text) {
        string stage = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try {
            File.WriteAllText(stage, text, new UTF8Encoding(false));
            if (File.Exists(path)) File.Replace(stage, path, null);
            else File.Move(stage, path);
        } finally { TryDelete(stage); }
    }

    static string ReadSmallFile(string path) {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        if (stream.Length > 512) throw new IOException("Invalid paired launch file size.");
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }

    static void TryDelete(string path) {
        try { File.Delete(path); }
        catch (Exception ex) { Plugin.Logger.LogWarning($"Could not clean up {Path.GetFileName(path)}: {ex.Message}"); }
    }

    internal sealed class ChildContext : IDisposable {
        readonly Process parent;
        readonly byte[] key;
        readonly ulong steamId;
        readonly string receipt;
        TransportSteamworks bound;
        ulong lobby;
        bool stopSeen, failed, published;

        ChildContext(Process parent, byte[] key, ulong steamId, string receipt) {
            this.parent = parent;
            this.key = key;
            this.steamId = steamId;
            this.receipt = receipt;
        }

        internal static ChildContext Read(string[] args) {
            if (!args.Contains(ChildSwitch)) return null;
            var secret = Convert.FromBase64String(Environment.GetEnvironmentVariable(TokenVariable) ?? "");
            var launch = Environment.GetEnvironmentVariable(LaunchVariable);
            var identity = (Environment.GetEnvironmentVariable(ParentVariable) ?? "").Split(':');
            if (secret.Length != 32 || !Guid.TryParseExact(launch, "N", out _) || identity.Length != 2 ||
                !int.TryParse(identity[0], out int pid) || !long.TryParse(identity[1], out long started) ||
                !ulong.TryParse(Environment.GetEnvironmentVariable(SteamVariable), out ulong steamId) || steamId == 0)
                throw new IOException("Invalid paired dedicated launch identity.");
            var parent = Process.GetProcessById(pid);
            if (parent.HasExited || parent.StartTime.ToUniversalTime().Ticks != started) {
                parent.Dispose();
                throw new IOException("The paired dedicated parent no longer exists.");
            }
            foreach (var variable in new[] { TokenVariable, LaunchVariable, ParentVariable, SteamVariable })
                Environment.SetEnvironmentVariable(variable, null);
            return new ChildContext(parent, secret, steamId, Path.Combine(DedicatedServer.Root, $"owner-{launch}.ready"));
        }

        internal void Tick() {
            try {
                if (!stopSeen && parent.HasExited) {
                    stopSeen = true;
                    try { BootConfigLease.Recover(Path.Combine(Application.dataPath, "boot.config")); }
                    catch (Exception ex) { Plugin.Logger.LogWarning($"Paired boot.config recovery: {ex.Message}"); }
                    DetachOwner();
                    if (!published) DedicatedServer.RequestShutdown();
                }
                if (!stopSeen && WasStopRequested()) {
                    stopSeen = true;
                    DedicatedServer.RequestShutdown();
                }
                if (failed || stopSeen || DedicatedServer.Stopping) return;
                var current = DedicatedServer.Ready ? Net.Transport as TransportSteamworks : null;
                if (current == null) {
                    if (bound != null) {
                        bound.OwnerConnection?.Dispose();
                        bound.OwnerConnection = null;
                        bound = null;
                        TryDelete(receipt);
                    }
                    return;
                }
                if (steamId != KSteam.GetLocalUserSteamID().m_SteamID)
                    throw new IOException("The parent and dedicated child use different Steam accounts.");
                if (bound != current || current.OwnerConnection == null || lobby != KSteam.LobbyId.m_SteamID) {
                    bound?.OwnerConnection?.Dispose();
                    if (bound != null) bound.OwnerConnection = null;
                    current.OwnerConnection = new OwnerPipe.Host(key, steamId);
                    bound = current;
                    lobby = KSteam.LobbyId.m_SteamID;
                    using var self = Process.GetCurrentProcess();
                    string ready = FormattableString.Invariant($"{self.Id}|{current.OwnerConnection.Port}|{lobby}");
                    string signature = Convert.ToBase64String(OwnerPipe.Sign(key, (byte)'R', Encoding.UTF8.GetBytes(ready)));
                    Publish(receipt, ready + "|" + signature);
                    published = true;
                }
                current.OwnerConnection.Tick();
            } catch (Exception ex) {
                if (!failed) Plugin.Logger.LogError($"Paired dedicated server could not open its owner pipe: {ex.Message}");
                failed = true;
                DetachOwner();
            }
        }

        bool WasStopRequested() {
            string path = receipt + ".stop";
            if (!File.Exists(path)) return false;
            try {
                using var self = Process.GetCurrentProcess();
                byte[] data = Encoding.UTF8.GetBytes(self.Id.ToString(CultureInfo.InvariantCulture));
                return CryptographicOperations.FixedTimeEquals(OwnerPipe.Sign(key, (byte)'Q', data),
                    Convert.FromBase64String(ReadSmallFile(path)));
            } catch (Exception) { return false; }
        }

        void DetachOwner() {
            bound?.OwnerConnection?.Dispose();
            if (bound != null) bound.OwnerConnection = null;
            bound = null;
            TryDelete(receipt);
        }

        public void Dispose() {
            DetachOwner();
            parent.Dispose();
            TryDelete(receipt + ".stop");
        }
    }

    sealed class BootConfigLease : IDisposable {
        readonly string path, original, modified;
        readonly FileStream lease;

        internal BootConfigLease(string path, bool recoverOnly = false) {
            this.path = path;
            original = path + ".together-p7.original";
            modified = path + ".together-p7.modified";
            lease = new FileStream(path + ".together-p7.lock", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
            try {
                Restore();
                if (recoverOnly || !File.Exists(path)) return;
                byte[] before = File.ReadAllBytes(path);
                var utf8 = new UTF8Encoding(false, true);
                string text = utf8.GetString(before);
                string after = Regex.Replace(text, @"(?m)^(\uFEFF?)single-instance=[^\r\n]*(?:\r?\n|$)", "$1");
                if (after == text) return;
                byte[] applied = utf8.GetBytes(after);
                WriteNew(original, before);
                WriteNew(modified, applied);
                Replace(applied);
            } catch {
                try { Restore(); }
                finally { lease.Dispose(); }
                throw;
            }
        }

        internal static void Recover(string path) {
            if (!File.Exists(path + ".together-p7.original")) return;
            using var recovery = new BootConfigLease(path, true);
        }

        static void WriteNew(string path, byte[] bytes) {
            using var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
            stream.Write(bytes, 0, bytes.Length);
            stream.Flush(true);
        }

        void Replace(byte[] contents) {
            string stage = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try {
                WriteNew(stage, contents);
                File.Replace(stage, path, null);
            } finally { TryDelete(stage); }
        }

        void Restore() {
            if (!File.Exists(original)) return;
            byte[] prior = File.ReadAllBytes(original);
            byte[] present = File.ReadAllBytes(path);
            if (!present.SequenceEqual(prior)) {
                if (!File.Exists(modified) || !present.SequenceEqual(File.ReadAllBytes(modified)))
                    throw new IOException($"boot.config changed externally. Original retained at {original}.");
                Replace(prior);
            }
            File.Delete(modified);
            File.Delete(original);
        }

        public void Dispose() {
            try { Restore(); }
            finally { lease.Dispose(); }
        }
    }

    static Process StartProcess(string exe, string arguments, Dictionary<string, string> overrides) {
        var env = new SortedDictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (DictionaryEntry entry in Environment.GetEnvironmentVariables()) {
            string name = (string)entry.Key;
            if (name.Equals("DOORSTOP_DISABLE", StringComparison.OrdinalIgnoreCase) ||
                name.Equals("DOORSTOP_INITIALIZED", StringComparison.OrdinalIgnoreCase)) continue;
            env[name] = (string)entry.Value;
        }
        foreach (var pair in overrides) env[pair.Key] = pair.Value;
        string block = string.Join("\0", env.Select(pair => pair.Key + "=" + pair.Value)) + "\0\0";
        IntPtr environment = Marshal.StringToHGlobalUni(block);
        var startup = new StartupInfo { size = Marshal.SizeOf<StartupInfo>() };
        try {
            var command = new StringBuilder($"\"{exe}\" {arguments}");
            if (!CreateProcessW(exe, command, IntPtr.Zero, IntPtr.Zero, false, 0x400, environment,
                Path.GetDirectoryName(exe), ref startup, out var process))
                throw new Win32Exception(Marshal.GetLastWin32Error());
            try { return Process.GetProcessById(process.pid); }
            finally { CloseHandle(process.thread); CloseHandle(process.process); }
        } finally { Marshal.FreeHGlobal(environment); }
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct StartupInfo {
        internal int size;
        internal string reserved, desktop, title;
        internal int x, y, xSize, ySize, xCount, yCount, fill, flags;
        internal short showWindow, reservedSize;
        internal IntPtr reserved2, stdin, stdout, stderr;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct ProcessInfo {
        internal IntPtr process, thread;
        internal int pid, tid;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true, ExactSpelling = true)]
    static extern bool CreateProcessW(string app, StringBuilder command, IntPtr processAttributes,
        IntPtr threadAttributes, bool inherit, uint flags, IntPtr environment,
        string workingDirectory, ref StartupInfo startup, out ProcessInfo process);

    [DllImport("kernel32.dll")]
    static extern bool CloseHandle(IntPtr handle);
}
#endif
