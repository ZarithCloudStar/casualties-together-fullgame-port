using System;
using UnityEngine;

namespace Together;

internal enum ConsentAction { Pickup, Feed, Inject, Topical, Push, Throw, Bite, Hug, Pat, Amputate }
internal enum ConsentChoice { Existing, Always, UnconsciousOnly, InfectedOnly, Never, Prompt }
internal enum ProfileSleep { HostDecision, Enabled, Disabled }

internal static class ProfilePreferences {
    const string FileName = "mp_profile_preferences.json";
    internal const int ActionCount = 10;
    internal static readonly ConsentAction[] Actions = (ConsentAction[])Enum.GetValues(typeof(ConsentAction));

    sealed class Preferences {
        public uint Strangers;
        public uint Trusted;
        public ProfileSleep Sleep;
    }

    static Preferences local = new();
    internal static ProfileSleep Sleep => local.Sleep;

    [CTPostInit]
    static void Load() {
        var saved = AccessPolicyFile.Read<Preferences>(FileName);
        if (saved != null && Valid(saved.Strangers) && Valid(saved.Trusted) && IsSleepChoice(saved.Sleep))
            local = saved;
    }

    internal static bool IsSleepChoice(ProfileSleep value) => value is >= ProfileSleep.HostDecision and <= ProfileSleep.Disabled;

    internal static ConsentChoice Get(uint choices, ConsentAction action) =>
        (ConsentChoice)((choices >> ((int)action * 3)) & 7);

    internal static uint Put(uint choices, ConsentAction action, ConsentChoice choice) {
        int shift = (int)action * 3;
        return (choices & ~(7u << shift)) | ((uint)choice << shift);
    }

    internal static bool Supports(ConsentAction action, ConsentChoice choice) => choice switch {
        ConsentChoice.Existing or ConsentChoice.Always or ConsentChoice.Never => true,
        ConsentChoice.UnconsciousOnly => action != ConsentAction.Push && action != ConsentAction.Hug,
        ConsentChoice.InfectedOnly => action == ConsentAction.Amputate,
        ConsentChoice.Prompt => action is ConsentAction.Feed or ConsentAction.Hug or ConsentAction.Bite,
        _ => false,
    };

    internal static bool Valid(uint choices) {
        if ((choices >> (ActionCount * 3)) != 0)
            return false;
        foreach (var action in Actions)
            if (!Supports(action, Get(choices, action)))
                return false;
        return true;
    }

    internal static uint For(TrustLevel level) {
        if (level == TrustLevel.Trusted)
            return local.Trusted;
        if (level != TrustLevel.Untrusted)
            return local.Strangers;
        uint denied = 0;
        foreach (var action in Actions) {
            if (Get(local.Strangers, action) != ConsentChoice.Existing || Get(local.Trusted, action) != ConsentChoice.Existing)
                denied = Put(denied, action, ConsentChoice.Never);
        }
        return denied;
    }

    internal static bool Set(ConsentAction action, bool trusted, ConsentChoice choice) =>
        Save(new Preferences {
            Strangers = trusted ? local.Strangers : Put(local.Strangers, action, choice),
            Trusted = trusted ? Put(local.Trusted, action, choice) : local.Trusted,
            Sleep = local.Sleep,
        });

    internal static bool SetSleep(ProfileSleep sleep) =>
        Save(new Preferences { Strangers = local.Strangers, Trusted = local.Trusted, Sleep = sleep });

    static bool Save(Preferences next) {
        if (!AccessPolicyFile.TryWrite(FileName, next))
            return false;
        local = next;
        return true;
    }

    internal static bool Matches(ConsentChoice choice, Body body) => choice switch {
        ConsentChoice.Never => false,
        ConsentChoice.UnconsciousOnly => body != null && (!body.conscious || body.sleeping || body.consciousness <= 30f),
        ConsentChoice.InfectedOnly => body != null && (body.sicknessAmount >= 15f || body.septicShock >= 5f ||
            (body.limbs != null && Array.Exists(body.limbs, limb => limb != null && !limb.dismembered && limb.infectionAmount >= 20f))),
        _ => true,
    };
}
