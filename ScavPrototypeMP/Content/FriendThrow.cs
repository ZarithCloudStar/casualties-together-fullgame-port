#if FULLGAME
using System.Collections.Generic;
using LiteNetLib;
using LiteNetLib.Utils;
using UnityEngine;

namespace Together;

internal static class FriendThrow {
    const string Msg = "together.throw-friend";
    const float InFront = 2.5f;
    const float BaseSpeed = 28.6356f;
    const float AimDown = -10f;
    const float AimUp = 60f;
    const float Cooldown = 0.75f;
    const float RagdollSeconds = 35f;
    const float StaminaCost = 4f;
    const float LooseFor = 2f;

    static readonly Dictionary<ushort, float> NextThrow = new Dictionary<ushort, float>();
    static readonly Dictionary<ushort, float> LooseUntil = new Dictionary<ushort, float>();

    internal static void Forget(ushort playerId) {
        NextThrow.Remove(playerId);
        LooseUntil.Remove(playerId);
    }
    static bool _registered;
    static int _throwFrame = -1;

    internal static void Tick() {
        Register();
        if (!Net.IsRunning || !Multiplayer.rules.ThrowFriends)
            return;
        if (Chat.CHAT_textbox_input_focused)
            return;
        if (!Input.GetKeyDown(KeyBinds.GetBind(CoopKeybinds.throwfriend)))
            return;

        ScavPlayer local = ScavPlayer.LocalPlayer;
        if (local == null || local.body == null)
            return;
        if (!local.body.TryGetNetBody(out NetBody self))
            return;
        if (!Held(self, out NetBody victim))
            return;

        _throwFrame = Time.frameCount;
        if (!TrustPermissions.Permit(self.plr, victim.plr, ConsentAction.Throw))
            return;
        float aim = AimDegrees(self.body);
        if (Net.IsClient && !Net.IsServer) {
            if (!Reserve(ThrowerId(self)))
                return;
            NetDataWriter writer = Multiplayer.CreateNamedWriter(Msg);
            writer.Put(victim.netId.id);
            writer.Put(aim);
            Net.Client_Send(DeliveryMethod.ReliableUnordered, writer);
            Launch(self, victim, aim);
            ClientMain.ForceCharacterSync();
            return;
        }
        TryApply(self, victim, aim);
    }

    internal static bool OwnsPushKey() {
        if (!Multiplayer.rules.ThrowFriends)
            return false;
        if (KeyBinds.GetBind(CoopKeybinds.throwfriend) != KeyBinds.GetBind(CoopKeybinds.push))
            return false;
        // The plugin may already have detached the victim earlier in this frame.
        if (_throwFrame == Time.frameCount)
            return true;
        ScavPlayer local = ScavPlayer.LocalPlayer;
        if (local == null || local.body == null)
            return false;
        if (!local.body.TryGetNetBody(out NetBody self))
            return false;
        return Held(self, out _);
    }

    internal static bool StaleCarry(NetBody nb) {
        if (nb == null || nb.syncBody == null || !LooseUntil.TryGetValue(nb.netId.id, out float until))
            return false;
        if (Time.unscaledTime > until) {
            LooseUntil.Remove(nb.netId.id);
            return false;
        }
        return true;
    }

    internal static void NoteServerReleased(NetBody nb) {
        if (nb == null || nb.syncBody == null)
            return;
        LooseUntil.Remove(nb.netId.id);
    }

    static void Register() {
        if (_registered)
            return;
        Multiplayer.RegisterCustomServerReceiver(Msg, OnRequest);
        _registered = true;
    }

    static void OnRequest(ScavPlayer sender, NetDataReader reader) {
        if (!Net.IsServer || !Multiplayer.rules.ThrowFriends)
            return;
        if (sender == null || sender.body == null || reader.AvailableBytes < sizeof(ushort) + sizeof(float))
            return;
        if (!NetBody.TryGetNetBodyFromId(new knetid(reader.GetUShort()), out NetBody victim))
            return;
        float aim = reader.GetFloat();
        if (float.IsNaN(aim) || float.IsInfinity(aim))
            return;
        if (!sender.body.TryGetNetBody(out NetBody self))
            return;
        TryApply(self, victim, aim);
    }

    static void TryApply(NetBody self, NetBody victim, float aim) {
        if (!Multiplayer.rules.ThrowFriends)
            return;
        if (!Held(self, out NetBody carried) || carried != victim)
            return;
        if (!TrustPermissions.Permit(self.plr, victim.plr, ConsentAction.Throw))
            return;
        if (!Reserve(ThrowerId(self)))
            return;
        Launch(self, victim, Mathf.Clamp(aim, AimDown, AimUp));
    }

    static bool Held(NetBody self, out NetBody victim) {
        victim = null;
        if (self == null || self.body == null || !self.body.conscious || !self.body.standing)
            return false;
        NetBody carried = self.carrying_person;
        if (carried == null || !carried.IsPlayer || carried.body == null || carried.syncBody == null || carried == self)
            return false;
        if (self.piggybacking_on == carried)
            return false;
        victim = carried;
        return true;
    }

    static void Launch(NetBody self, NetBody victim, float aimDegrees) {
        LooseUntil[victim.netId.id] = Time.unscaledTime + LooseFor;
        victim.StopPiggyback(true, keepPose: true);
        float facing = self.body.isRight ? 1f : -1f;
        victim.SetBodyPosition(self.pos + Vector2.right * facing * InFront);
        victim.body.Ragdoll();
        if (victim.body.shock < RagdollSeconds)
            victim.body.shock = RagdollSeconds;
        float rad = aimDegrees * Mathf.Deg2Rad;
        float speed = BaseSpeed * SpeciesScale(self.body);
        victim.body.SetVelocity(new Vector2(Mathf.Cos(rad) * facing, Mathf.Sin(rad)) * speed);
        victim.SetNetIgnoreTime(0.75f);
        if (Net.IsServer && !victim.IsLocal)
            victim.Server_RemindPlayersCurrentState(true);
        self.body.stamina -= StaminaCost;
    }

    static float AimDegrees(Body body) {
        float facing = body.isRight ? 1f : -1f;
        Vector2 look = (Vector2)body.targetLookPos - (Vector2)body.transform.position;
        float deg = Mathf.Atan2(look.y, look.x * facing) * Mathf.Rad2Deg;
        return Mathf.Clamp(deg, AimDown, AimUp);
    }

    static float SpeciesScale(Body body) {
        if (body.charType == 1)
            return 0.75f;
        if (body.charType == 2)
            return 1.25f;
        return 1f;
    }

    static ushort ThrowerId(NetBody self) {
        return self.plr?.playerId.id ?? 0;
    }

    static bool Reserve(ushort id) {
        float now = Time.unscaledTime;
        if (NextThrow.TryGetValue(id, out float until) && now < until)
            return false;
        NextThrow[id] = now + Cooldown;
        return true;
    }
}
#endif
