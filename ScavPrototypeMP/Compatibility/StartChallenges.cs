using System.Collections.Generic;
using UnityEngine;

namespace Together;

// Vanilla applies the layer-0 challenge settings in WorldGeneration.Start to
// PlayerCamera.main.body only. That is the host body in a listen server, and on
// a client the body may not exist yet. Re-apply the same settings to the bodies
// vanilla cannot see: remote mirrors on the host and the local body on a client.
internal static class StartChallenges {
#if FULLGAME
    internal sealed class Applied : MonoBehaviour { }

    internal static void Apply(ScavPlayer plr, Body body) {
        if (plr == null || body == null || body.gameObject == null)
            return;
        if (!Net.IsRunning)
            return;
        if (WorldGeneration.world == null || WorldGeneration.world.biomeDepth != 0)
            return;
        // The host's own body is the one vanilla already configured.
        if (Net.IsServer && plr.IsLocal)
            return;
        // Clients only need their own body; remote bodies are host-authored.
        if (Net.IsClient && !plr.IsLocal)
            return;
        if (body.GetComponent<Applied>() != null)
            return;
        // Until the host's settings have arrived, a client must not bake the
        // local defaults into its body and then block the real settings.
        if (Net.IsClient && !WorldMP.HostRunSettingsKnown)
            return;

        var settings = WorldMP.runSettings;
        if (settings == null)
            return;

        // permanentaddiction creates a world item and component state that need
        // separate item-sync handling; leave it for a dedicated pass.
        if (Get(settings, "mindwiped")) {
            if (body.GetComponent<MindwipeScript>() == null)
                body.gameObject.AddComponent<MindwipeScript>().active = true;
            if (body.skills != null) {
                body.skills.INT = 0;
                body.skills.expINT = 0f;
                body.skills.UpdateExpBoundaries();
            }
        }
        if (Get(settings, "zeroskills") && body.skills != null) {
            body.skills.STR = 0;
            body.skills.RES = 0;
            body.skills.INT = 0;
            body.skills.expSTR = 0f;
            body.skills.expRES = 0f;
            body.skills.expINT = 0f;
            body.skills.UpdateExpBoundaries();
        }
        if (Get(settings, "blind")) {
            body.eyeGone = true;
            body.bothEyesGone = true;
            var face = body.GetComponentInChildren<FacialExpression>();
            if (face != null)
                face.eyeTimeHealed = 500f;
        }
        if (Get(settings, "amputee") && body.limbs != null) {
            foreach (int root in new[] { 3, 6, 9, 12 }) {
                if (root < body.limbs.Length && body.limbs[root] != null &&
                    !body.limbs[root].prostheticInfo.hasProsthetic)
                    body.limbs[root].AttachProsthetic(Item.PegLimbInfo(), isLoad: true);
            }
        }

        body.gameObject.AddComponent<Applied>();
        log.l($"[challenge] applied layer0 start settings to {plr.playerName} local={plr.IsLocal} server={Net.IsServer}");
    }

    internal static void ApplyConnected() {
        foreach (var plr in ScavPlayer.ClientIdToPlayerDict.Values) {
            if (plr == null || plr.body == null)
                continue;
            Apply(plr, plr.body);
        }
    }

    static bool Get(Dictionary<string, object> settings, string key) {
        return settings.TryGetValue(key, out object value) && value is bool enabled && enabled;
    }
#else
    internal static void Apply(ScavPlayer plr, Body body) { }
    internal static void ApplyConnected() { }
#endif
}
