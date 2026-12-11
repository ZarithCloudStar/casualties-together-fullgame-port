using BepInEx.Configuration;
using CasualtiesTogetherUtils;
using LiteNetLib;
using LiteNetLib.Utils;
using Newtonsoft.Json;
using Steamworks;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using UnityEngine;

namespace Together;

internal enum TrustLevel { Neutral, Trusted, Untrusted }
internal enum TrustAudience { Everyone, TrustedOnly, Nobody }

[Flags]
internal enum TrustAction : byte {
    Bite = 1, Throw = 2, Feed = 4, Carry = 8, Treatment = 16,
    All = Bite | Throw | Feed | Carry | Treatment,
}

internal static class TrustList {
    internal const int MaxEntries = 128;
    const string FileName = "mp_trustlist.json";
    static Dictionary<string, TrustLevel> entries = new(StringComparer.Ordinal);
    internal static IReadOnlyDictionary<string, TrustLevel> Entries => entries;
    internal static event Action Changed;

    internal static string IdFor(ScavPlayer player) {
        if (player == null)
            return null;
        return NormalizeId(player.SteamId != 0 ? SteamKey(player.SteamId) : player.GetPersistentId());
    }

    internal static string SteamKey(ulong id) => "STEAM_" + id.ToString(CultureInfo.InvariantCulture);

    internal static string NormalizeId(string value) {
        if (string.IsNullOrEmpty(value))
            return null;
        if (value.StartsWith("NAME_", StringComparison.OrdinalIgnoreCase)) {
            string hex = value.Substring(5);
            if (hex.Length is < 2 or > 192 || hex.Length % 2 != 0 || !hex.All(Uri.IsHexDigit))
                return null;
            return "NAME_" + hex.ToUpperInvariant();
        }
        string number = value.StartsWith("STEAM_", StringComparison.OrdinalIgnoreCase) ? value.Substring(6) : value;
        return ulong.TryParse(number, NumberStyles.None, CultureInfo.InvariantCulture, out ulong id) &&
            id != 0 && new CSteamID(id).IsValid() && new CSteamID(id).GetEAccountType() == EAccountType.k_EAccountTypeIndividual
            ? SteamKey(id) : null;
    }

    internal static bool Set(string identity, TrustLevel? level) {
        string id = NormalizeId(identity);
        if (id == null || (level.HasValue && !Enum.IsDefined(typeof(TrustLevel), level.Value)))
            return false;
        var update = new Dictionary<string, TrustLevel>(entries, StringComparer.Ordinal);
        if (level.HasValue)
            update[id] = level.Value;
        else
            update.Remove(id);
        if (update.Count > MaxEntries || !AccessPolicyFile.TryWrite(FileName, update))
            return false;
        entries = update;
        Changed?.Invoke();
        return true;
    }

    [CTPostInit]
    static void Init() {
        var saved = AccessPolicyFile.Read<Dictionary<string, TrustLevel>>(FileName);
        if (saved != null) {
            foreach (var row in saved) {
                string id = NormalizeId(row.Key);
                if (id != null && Enum.IsDefined(typeof(TrustLevel), row.Value) && entries.Count < MaxEntries)
                    entries[id] = row.Value;
            }
        }
        Con.localonly_commands.Add("trust");
        Con.RegisterCommandModern("trust", "Local trust. Use a SteamID, a persistent ID, or an exact online name.", (args, _) => {
            if (args[1] == "list") {
                ConsoleScript.instance?.LogToConsole(string.Join("\n", ScavPlayer.AllPlayers.Select(p => $"{IdFor(p)} {p.playerName}")
                    .Concat(entries.Select(p => $"{p.Key} {p.Value}"))));
                return;
            }
            string id = NormalizeId(args[1]);
            if (id == null) {
                var matches = ScavPlayer.AllPlayers.Where(p => p.playerName == args[1]).Take(2).ToArray();
                if (matches.Length == 1)
                    id = IdFor(matches[0]);
            }
            if (args[2] == "forget" && Set(id, null))
                return;
            if (Enum.TryParse(args[2], true, out TrustLevel level) && Set(id, level))
                return;
            throw new ArgumentException("Usage: trust list or trust <identity> <trusted|neutral|untrusted|forget>.");
        }, ("string", "list or identity", "list", null), ("string", "trust level", "", null));
    }
}

internal static class TrustPermissions {
    const string Message = "together.trust-policy.v1";
    const int MaxWireBytes = 30000;
    const int MaxRows = 384;

    sealed class Policy {
        public TrustAction Default;
        public Dictionary<string, TrustAction> Rows = new(StringComparer.Ordinal);
        [JsonProperty(DefaultValueHandling = DefaultValueHandling.Ignore)] public uint Consent;
        [JsonProperty(NullValueHandling = NullValueHandling.Ignore)] public Dictionary<string, uint> ConsentRows;
        [JsonProperty(DefaultValueHandling = DefaultValueHandling.Ignore)] public ProfileSleep Sleep;
        [JsonProperty(NullValueHandling = NullValueHandling.Ignore)] public Dictionary<ushort, ProfileSleep> SleepRows;
        internal TrustAction For(string id) => id != null && Rows.TryGetValue(id, out var value) ? value : Default;
        internal uint ConsentFor(string id) => id != null && ConsentRows != null && ConsentRows.TryGetValue(id, out var value) ? value : Consent;

        internal void SetConsent(string id, uint choices) {
            if (choices != Consent)
                (ConsentRows ??= new(StringComparer.Ordinal))[id] = choices;
            else
                ConsentRows?.Remove(id);
        }

        internal void SetMask(string id, TrustAction mask) {
            if (mask != Default)
                Rows[id] = mask;
            else
                Rows.Remove(id);
        }
    }

    static readonly Dictionary<ScavPlayer, Policy> received = new();
    static readonly List<(TrustAction Action, ConfigEntry<TrustAudience> Setting)> settings = new();
    static ConfigEntry<bool> trustFriends, trustKnownPeople;
    static Policy local, view;
    static object transport;
    static string published;
    static bool viewsDirty;
    static float nextUpdate, republishAt;

    internal static bool IsInjection(Item item) {
        string id = item.id ?? "";
        return id.IndexOf("syringe", StringComparison.OrdinalIgnoreCase) >= 0 ||
            id.IndexOf("injector", StringComparison.OrdinalIgnoreCase) >= 0 ||
            id.IndexOf("combatpen", StringComparison.OrdinalIgnoreCase) >= 0 ||
            id.IndexOf("stimpen", StringComparison.OrdinalIgnoreCase) >= 0 ||
            id.IndexOf("medpen", StringComparison.OrdinalIgnoreCase) >= 0 ||
            id.EndsWith("shot", StringComparison.OrdinalIgnoreCase);
    }

    internal static ConsentAction? ForOfferedItem(Item item) {
        if (item.Stats.wearable)
            return null;
        if (IsInjection(item))
            return ConsentAction.Inject;
        return !item.IsEdible() && item.Stats.category != "water" && item.Stats.usableOnLimb
            ? ConsentAction.Topical : ConsentAction.Feed;
    }

    internal static ConsentAction ForLimbItem(Item item) =>
        Item_DoAmputate_MultiplayerPatch.IsAmputateTool(item) ? ConsentAction.Amputate :
        IsInjection(item) ? ConsentAction.Inject : ConsentAction.Topical;

    internal static bool AskBeforeOffer(ScavPlayer actor, ScavPlayer target, ConsentAction? action) {
        if (target == null || actor == target || target.body == null || !target.body.conscious)
            return false;
        var choice = action.HasValue ? ChoiceFor(actor, target, action.Value) : ConsentChoice.Existing;
        return choice == ConsentChoice.Prompt ||
            (choice == ConsentChoice.Existing && Multiplayer.rules.ConsentForFeeding);
    }

    static TrustAction LegacyAction(ConsentAction action) => action switch {
        ConsentAction.Pickup => TrustAction.Carry,
        ConsentAction.Feed => TrustAction.Feed,
        ConsentAction.Throw => TrustAction.Throw,
        ConsentAction.Bite => TrustAction.Bite,
        ConsentAction.Inject or ConsentAction.Topical or ConsentAction.Amputate => TrustAction.Treatment,
        _ => 0,
    };

    internal static ConsentChoice ChoiceFor(ScavPlayer actor, ScavPlayer target, ConsentAction action) {
        if (!Net.IsRunning || actor == null || target == null || actor == target)
            return ConsentChoice.Existing;
        EnsureSession();
        uint choices = 0;
        if (target.IsLocal)
            choices = ProfilePreferences.For(LevelFor(actor));
        else if (Net.IsServer && received.TryGetValue(target, out var policy))
            choices = policy.ConsentFor(TrustList.IdFor(actor));
        else if (!Net.IsServer && actor.IsLocal && view != null)
            choices = view.ConsentFor(TrustList.IdFor(target));
        return ProfilePreferences.Get(choices, action);
    }

    internal static bool Permit(Body actor, Body target, ConsentAction? action, bool alert = true) =>
        Permit(PlayerFor(actor), PlayerFor(target), action, alert);

    internal static bool Permit(ScavPlayer actor, ScavPlayer target, ConsentAction? action, bool alert = true) {
        if (!action.HasValue)
            return true;
        var choice = ChoiceFor(actor, target, action.Value);
        if (choice == ConsentChoice.Existing)
            return Permit(actor, target, LegacyAction(action.Value), alert);
        if (ProfilePreferences.Matches(choice, target.body))
            return true;
        if (alert)
            Deny(actor);
        return false;
    }

    internal static bool SleepAllowed(Body body) => SleepAllowed(PlayerFor(body));

    internal static bool SleepAllowed(ScavPlayer player) {
        ProfileSleep setting = ProfileSleep.HostDecision;
        if (Net.IsRunning && player != null) {
            EnsureSession();
            if (player.IsLocal)
                setting = ProfilePreferences.Sleep;
            else if (Net.IsServer && received.TryGetValue(player, out var policy))
                setting = policy.Sleep;
            else if (!Net.IsServer && view?.SleepRows != null)
                view.SleepRows.TryGetValue(player.playerId.id, out setting);
        }
        return setting == ProfileSleep.Enabled || (setting == ProfileSleep.HostDecision && !Multiplayer.rules.DisableSleep);
    }

    internal static bool Permit(Body actor, Body target, TrustAction action, bool alert = true) =>
        Permit(PlayerFor(actor), PlayerFor(target), action, alert);

    static ScavPlayer PlayerFor(Body body) =>
        body != null && ScavPlayer.BodyToPlayerDict.TryGetValue(body, out var player) ? player : null;

    internal static bool Permit(ScavPlayer actor, ScavPlayer target, TrustAction action, bool alert = true) {
        if (action == 0 || !Net.IsRunning || actor == null || target == null || actor == target)
            return true;
        EnsureSession();
        TrustAction allowed = TrustAction.All;
        if (target.IsLocal)
            allowed = Mask(LevelFor(actor));
        else if (Net.IsServer && received.TryGetValue(target, out var policy))
            allowed = policy.For(TrustList.IdFor(actor));
        else if (Net.IsServer && LobbyHostTransfer.RequiresTrustRepublish)
            allowed = 0;
        else if (!Net.IsServer && actor.IsLocal && view != null)
            allowed = view.For(TrustList.IdFor(target));
        if ((allowed & action) == action)
            return true;
        if (alert)
            Deny(actor);
        return false;
    }

    static void Deny(ScavPlayer actor) {
        if (actor.IsLocal)
            Util.DoAlert(Lang.Get("deny_refuse"));
        else if (Net.IsServer)
            actor.Server_DoAlertSingle(Lang.MarkMsgAsLocaleKey("deny_refuse"));
    }

    static TrustAction Mask(TrustLevel level) {
        if (level == TrustLevel.Untrusted)
            return 0;
        if (settings.Count == 0)
            return TrustAction.All;
        TrustAction mask = 0;
        foreach (var (action, setting) in settings) {
            if (setting.Value == TrustAudience.Everyone ||
                (setting.Value == TrustAudience.TrustedOnly && level == TrustLevel.Trusted))
                mask |= action;
        }
        return mask;
    }

    static TrustLevel LevelFor(ScavPlayer actor) {
        string id = TrustList.IdFor(actor);
        if (id != null && TrustList.Entries.TryGetValue(id, out var level))
            return level;
        if (Net.IsRunningSteam && actor.SteamId != 0 &&
            ((trustKnownPeople?.Value == true && KnownPersons.IsSteamUserPrivileged(actor.SteamId)) ||
             (trustFriends?.Value == true && !Net.IsDedicatedServer && KSteam.Loaded &&
              SteamFriends.HasFriend(new CSteamID(actor.SteamId), EFriendFlags.k_EFriendFlagImmediate))))
            return TrustLevel.Trusted;
        return TrustLevel.Neutral;
    }

    static void EnsureSession() {
        if (ReferenceEquals(transport, Net.Transport))
            return;
        transport = Net.Transport;
        received.Clear();
        local = view = null;
        published = null;
        viewsDirty = true;
        nextUpdate = republishAt = 0;
    }

    static Policy Read(NetDataReader reader) {
        if (reader.AvailableBytes > MaxWireBytes)
            return null;
        try {
            var policy = JsonConvert.DeserializeObject<Policy>(reader.GetString(MaxWireBytes));
            if (!reader.EndOfData || policy?.Rows == null || policy.Rows.Count > MaxRows ||
                (policy.Default & ~TrustAction.All) != 0 ||
                policy.Rows.Any(p => p.Key != TrustList.NormalizeId(p.Key) || (p.Value & ~TrustAction.All) != 0) ||
                !ProfilePreferences.Valid(policy.Consent) || !ProfilePreferences.IsSleepChoice(policy.Sleep) ||
                (policy.ConsentRows != null && (policy.ConsentRows.Count > MaxRows || policy.ConsentRows.Any(p =>
                    p.Key != TrustList.NormalizeId(p.Key) || !ProfilePreferences.Valid(p.Value)))) ||
                (policy.SleepRows != null && (policy.SleepRows.Count > MaxRows ||
                    policy.SleepRows.Values.Any(value => !ProfilePreferences.IsSleepChoice(value)))))
                return null;
            return policy;
        } catch (Exception e) when (e is JsonException or ArgumentException or IndexOutOfRangeException) {
            return null;
        }
    }

    static void ReceivePolicy(ScavPlayer player, NetDataReader reader) {
        if (!Net.IsServer || player == null || player.IsLocal)
            return;
        EnsureSession();
        if (player.ServerPlayerState == null || !player.ServerPlayerState.Cooldown(Message, 0.3f))
            return;
        var policy = Read(reader);
        if (policy == null || policy.SleepRows != null)
            return;
        if (received.TryGetValue(player, out var previous) && previous.Default == policy.Default &&
            previous.Consent == policy.Consent && previous.Sleep == policy.Sleep &&
            SameRows(previous.Rows, policy.Rows) && SameRows(previous.ConsentRows, policy.ConsentRows))
            return;
        received[player] = policy;
        viewsDirty = true;
    }

    static bool SameRows<T>(Dictionary<string, T> first, Dictionary<string, T> second) =>
        first == null || second == null ? first == second :
        first.Count == second.Count && first.All(row => second.TryGetValue(row.Key, out var value) &&
            EqualityComparer<T>.Default.Equals(row.Value, value));

    static TrustAction LegacyProjection(TrustAction mask, uint choices) {
        // v1 peers can represent the four discrete actions. Keep generic treatment intact
        // because it also covers CPR and wound-special actions outside the whitelist.
        foreach (var action in ProfilePreferences.Actions) {
            TrustAction legacy = LegacyAction(action);
            if (legacy == TrustAction.Treatment || legacy == 0)
                continue;
            var choice = ProfilePreferences.Get(choices, action);
            if (choice == ConsentChoice.Never)
                mask &= ~legacy;
            else if (choice != ConsentChoice.Existing)
                mask |= legacy;
        }
        return mask;
    }

    static NetDataWriter Writer(string data) {
        if (Encoding.UTF8.GetByteCount(data) + 2 > MaxWireBytes)
            return null;
        var writer = Multiplayer.CreateNamedWriter(Message);
        writer.Put(data);
        return writer;
    }

    internal static void Tick() {
        EnsureSession();
        if (!Net.IsConnected || Time.unscaledTime < nextUpdate)
            return;
        nextUpdate = Time.unscaledTime + 0.5f;
        var players = ScavPlayer.AllPlayers.Where(p => p != null).OrderBy(p => p.playerId.id).ToArray();
        if (ScavPlayer.LocalPlayer != null) {
            var policy = new Policy {
                Default = Mask(TrustLevel.Neutral),
                Consent = ProfilePreferences.For(TrustLevel.Neutral),
                Sleep = ProfilePreferences.Sleep,
            };
            foreach (var row in TrustList.Entries) {
                policy.SetMask(row.Key, Mask(row.Value));
                policy.SetConsent(row.Key, ProfilePreferences.For(row.Value));
            }
            foreach (var player in players) {
                string id = TrustList.IdFor(player);
                if (id == null)
                    continue;
                TrustLevel level = LevelFor(player);
                policy.SetMask(id, Mask(level));
                policy.SetConsent(id, ProfilePreferences.For(level));
            }
            string json = JsonConvert.SerializeObject(policy);
            if (json != published || (!Net.IsServer && Time.unscaledTime >= republishAt)) {
                if (Net.IsServer) {
                    local = policy;
                    viewsDirty = true;
                    published = json;
                } else if (Writer(json) is NetDataWriter writer) {
                    Net.Client_Send(DeliveryMethod.ReliableOrdered, writer);
                    published = json;
                    republishAt = Time.unscaledTime + 5f;
                }
            }
        }

        if (!Net.IsServer || !viewsDirty)
            return;
        viewsDirty = false;
        foreach (var actor in players) {
            if (actor.IsLocal)
                continue;
            var permissions = new Policy { Default = TrustAction.All };
            string actorId = TrustList.IdFor(actor);
            foreach (var target in players) {
                if (target == actor)
                    continue;
                string targetId = TrustList.IdFor(target);
                Policy policy = target.IsLocal ? local : received.GetValueOrDefault(target);
                if (policy != null && policy.Sleep != ProfileSleep.HostDecision)
                    (permissions.SleepRows ??= new())[target.playerId.id] = policy.Sleep;
                TrustAction mask = policy?.For(actorId) ?? (LobbyHostTransfer.RequiresTrustRepublish ? 0 : TrustAction.All);
                if (targetId != null) {
                    uint choices = policy?.ConsentFor(actorId) ?? 0;
                    permissions.SetMask(targetId, LegacyProjection(mask, choices));
                    permissions.SetConsent(targetId, choices);
                }
            }
            if (Writer(JsonConvert.SerializeObject(permissions)) is NetDataWriter writer)
                Net.Server_SendToClients(DeliveryMethod.ReliableOrdered, writer, actor.playerId);
        }
    }

    [CTPostInit]
    static void Init() {
        foreach (var action in new[] { TrustAction.Bite, TrustAction.Throw, TrustAction.Feed, TrustAction.Carry, TrustAction.Treatment })
            settings.Add((action, Plugin.main.Config.Bind("Trust permissions", action.ToString(), TrustAudience.Everyone,
                "Which players may perform this interaction on you. Explicitly untrusted players are always denied.")));
        trustFriends = Plugin.main.Config.Bind("Trust permissions", "TrustSteamFriends", true,
            "Treat Steam friends without an explicit trust entry as trusted.");
        trustKnownPeople = Plugin.main.Config.Bind("Trust permissions", "TrustPrivilegedKnownPersons", false,
            "Treat privileged KnownPersons without an explicit trust entry as trusted.");
        Multiplayer.RegisterCustomServerReceiver(Message, ReceivePolicy);
        Multiplayer.RegisterCustomClientReceiver(Message, reader => {
            if (Net.IsServer)
                return;
            EnsureSession();
            view = Read(reader) ?? view;
        });
        ScavPlayer.OnPlayerJoined += _ => { viewsDirty = true; published = null; };
        ScavPlayer.OnPlayerLeft += player => { received.Remove(player); viewsDirty = true; published = null; };
    }
}
