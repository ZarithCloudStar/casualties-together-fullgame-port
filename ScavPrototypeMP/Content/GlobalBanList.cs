using CasualtiesTogetherUtils;
using Newtonsoft.Json;
using Steamworks;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;

namespace Together;

internal static class GlobalBanList {
    const string FileName = "mp_globalbanlist.json";
    const int MaxEntries = 128;
    const int MaxHandoffBytes = 30000;

    internal sealed class BanReason {
        public string Text { get; }
        public BanReason(string text) => Text = text;
    }

    internal sealed class Entry {
        public ulong SteamId { get; }
        public string Name { get; }
        public BanReason Reason { get; }
        public DateTimeOffset CreatedUtc { get; }
        public string Source { get; }

        public Entry(ulong steamId, string name, BanReason reason, DateTimeOffset createdUtc, string source) {
            SteamId = steamId;
            Name = name;
            Reason = reason;
            CreatedUtc = createdUtc;
            Source = source;
        }
    }

    sealed class Handoff {
        public Entry[] Entries;
        public ulong[] Removed;
    }

    static Dictionary<ulong, Entry> local = new();
    static Dictionary<ulong, Entry> inherited = new();
    static readonly HashSet<ulong> removedInLobby = new();
    static ulong inheritedLobby;
    internal static event Action Changed;

    static ulong CurrentLobby => KSteam.Loaded && KSteam.IS_IN_LOBBY ? KSteam.LobbyId.m_SteamID : 0;
    static bool IsInheritedLobby => inheritedLobby != 0 && inheritedLobby == CurrentLobby;

    internal static bool TryGet(ulong id, out Entry entry) {
        entry = null;
        if (id == 0)
            return false;
        return local.TryGetValue(id, out entry) ||
            (IsInheritedLobby && !removedInLobby.Contains(id) && inherited.TryGetValue(id, out entry));
    }

    internal static bool TryGetRejection(ulong id, out string reason) {
        reason = null;
        if (!TryGet(id, out var entry))
            return false;
        reason = "Banned: " + entry.Reason.Text;
        return true;
    }

    internal static IReadOnlyList<Entry> Entries() {
        var entries = new Dictionary<ulong, Entry>();
        if (IsInheritedLobby) {
            foreach (var row in inherited)
                if (!removedInLobby.Contains(row.Key)) entries[row.Key] = row.Value;
        }
        foreach (var row in local)
            entries[row.Key] = row.Value;
        return entries.Values.OrderBy(e => e.SteamId).ToArray();
    }

    internal static bool CanManage(ScavPlayer caller) {
        if (Net.IsRunning && !Net.IsServer)
            return false;
        return caller == null || caller.IsLocal ||
            (Net.IsServer && !Con.removed_server_admins.Contains(caller.GetPersistentId()) &&
             (caller.ServerPlayerState?.admin_privilege == true || Con.server_admins.Contains(caller)));
    }

    internal static bool Add(ScavPlayer caller, ulong id, string name, BanReason reason) {
        if (!CanManage(caller) || !ValidId(id) || LobbyAuthorityState.IsFrozen)
            return false;
        if (Net.IsRunningSteam && Net.IsServer && ScavPlayer.LocalPlayer?.SteamId == id)
            return false;
        var entry = new Entry(id, PlainText(name, 48), new BanReason(PlainText(reason?.Text, 120)),
            DateTimeOffset.UtcNow, TrustList.IdFor(caller) ?? "local-console");
        if (!ValidEntry(entry))
            return false;
        var update = new Dictionary<ulong, Entry>(local) { [id] = entry };
        if (!Save(update))
            return false;
        if (IsInheritedLobby)
            removedInLobby.Remove(id);
        if (Net.IsServer && Net.TryGetSteamTransport(out var steam) && steam.connectionMapping.ContainsKey(id)) {
            steam.KickMember(new CSteamID(id), "Banned: " + entry.Reason.Text);
            steam.RemoveSteamUser(id);
        }
        Changed?.Invoke();
        return true;
    }

    internal static bool Remove(ScavPlayer caller, ulong id) {
        if (!CanManage(caller) || LobbyAuthorityState.IsFrozen || !TryGet(id, out _))
            return false;
        ulong lobby = CurrentLobby;
        bool canRemember = lobby != 0 && (!IsInheritedLobby || removedInLobby.Contains(id) || removedInLobby.Count < MaxEntries * 2);
        if (lobby != 0 && !canRemember)
            return false;
        if (local.ContainsKey(id)) {
            var update = new Dictionary<ulong, Entry>(local);
            update.Remove(id);
            if (!Save(update))
                return false;
        }
        if (canRemember) {
            UseLobby(lobby);
            inherited.Remove(id);
            removedInLobby.Add(id);
        }
        Changed?.Invoke();
        return true;
    }

    static bool Save(Dictionary<ulong, Entry> update) {
        if (update.Count > MaxEntries || !AccessPolicyFile.TryWrite(FileName, update.Values.ToArray()))
            return false;
        local = update;
        return true;
    }

    static void UseLobby(ulong lobby) {
        if (lobby == inheritedLobby)
            return;
        inheritedLobby = lobby;
        inherited.Clear();
        removedInLobby.Clear();
    }

    static string Capture(ulong lobby) {
        var state = new Handoff {
            Entries = Entries().ToArray(),
            Removed = lobby != 0 && lobby == inheritedLobby
                ? removedInLobby.OrderBy(id => id).ToArray() : Array.Empty<ulong>(),
        };
        string json = JsonConvert.SerializeObject(state);
        if (state.Entries.Length > MaxEntries * 2 || Encoding.UTF8.GetByteCount(json) > MaxHandoffBytes)
            throw new InvalidOperationException("The lobby moderation snapshot is too large to transfer.");
        return json;
    }

    static object Decode(string json) {
        if (Encoding.UTF8.GetByteCount(json) > MaxHandoffBytes)
            throw new InvalidOperationException("Invalid lobby moderation snapshot size.");
        var state = JsonConvert.DeserializeObject<Handoff>(json);
        if (state?.Entries == null || state.Removed == null || state.Entries.Length > MaxEntries * 2 ||
            state.Removed.Length > MaxEntries * 2 || state.Entries.Any(e => !ValidEntry(e)) ||
            state.Entries.Select(e => e.SteamId).Distinct().Count() != state.Entries.Length ||
            state.Removed.Any(id => !ValidId(id)))
            throw new InvalidOperationException("Invalid lobby moderation snapshot.");
        return state;
    }

    static Action Receive(ulong lobby, object data) {
        if (lobby == 0 || data is not Handoff state)
            throw new InvalidOperationException("Invalid lobby moderation handoff.");
        ulong previousLobby = inheritedLobby;
        var previousEntries = new Dictionary<ulong, Entry>(inherited);
        var previousRemoved = removedInLobby.ToArray();
        var transferred = state.Entries.ToDictionary(e => e.SteamId);
        UseLobby(lobby);
        inherited = transferred;
        removedInLobby.Clear();
        removedInLobby.UnionWith(state.Removed);
        Changed?.Invoke();
        return () => {
            inheritedLobby = previousLobby;
            inherited = previousEntries;
            removedInLobby.Clear();
            removedInLobby.UnionWith(previousRemoved);
            Changed?.Invoke();
        };
    }

    static bool ValidId(ulong id) => id != 0 && new CSteamID(id).IsValid() &&
        new CSteamID(id).GetEAccountType() == EAccountType.k_EAccountTypeIndividual;

    static bool ValidEntry(Entry e) => e != null && ValidId(e.SteamId) && e.Name != null &&
        e.Name == PlainText(e.Name, 48) && !string.IsNullOrEmpty(e.Reason?.Text) &&
        e.Reason.Text == PlainText(e.Reason.Text, 120) && e.CreatedUtc != default &&
        !string.IsNullOrEmpty(e.Source) && e.Source == PlainText(e.Source, 220);

    static string PlainText(string value, int limit) {
        if (string.IsNullOrWhiteSpace(value))
            return "";
        string result = new string(value.Where(c => !char.IsControl(c) && c != '<' && c != '>').Take(limit).ToArray());
        return result.Trim();
    }

    [CTPostInit]
    static void Init() {
        foreach (var e in AccessPolicyFile.Read<Entry[]>(FileName) ?? Array.Empty<Entry>()) {
            if (ValidEntry(e) && local.Count < MaxEntries)
                local[e.SteamId] = e;
        }
        LobbyAuthorityState.Capture = Capture;
        LobbyAuthorityState.Decode = Decode;
        LobbyAuthorityState.Apply = Receive;
        Con.RegisterCommandModern("globalban", "Ban a SteamID on this host, including after lobby handoff.", (args, _) => {
            if (!ulong.TryParse(args[1], NumberStyles.None, CultureInfo.InvariantCulture, out ulong id))
                throw new ArgumentException("Expected a SteamID64.");
            var player = ScavPlayer.AllPlayers.FirstOrDefault(p => p.SteamId == id);
            var caller = Con.GetCommandCallerPlayer();
            if (!Add(caller, id, player?.playerName ?? args[3], new BanReason(args[2].Replace('_', ' '))))
                throw new InvalidOperationException("Global ban refused. Check the SteamID, reason and administrator permissions.");
            log.l($"Global ban recorded for {id}.");
        }, ("string", "SteamID64", null, null), ("string", "reason, use underscores for spaces", null, null),
            ("string", "offline display name", "", null));
        Con.RegisterCommandModern("globalunban", "Remove a global ban by SteamID64.", (args, _) => {
            if (!ulong.TryParse(args[1], NumberStyles.None, CultureInfo.InvariantCulture, out ulong id) ||
                !Remove(Con.GetCommandCallerPlayer(), id))
                throw new InvalidOperationException("Could not remove the global ban.");
            log.l($"Global ban removed for {id}.");
        }, ("string", "SteamID64", null, null));
        Con.RegisterCommandModern("globalbanlist", "List the global bans in effect.", (_, _) => {
            if (!CanManage(Con.GetCommandCallerPlayer()))
                throw new InvalidOperationException("Administrator access required.");
            log.l(string.Join("\n", Entries().Select(e => $"{e.SteamId} {e.Name} {e.CreatedUtc:O} {e.Source} {e.Reason.Text}")));
        });
    }
}
