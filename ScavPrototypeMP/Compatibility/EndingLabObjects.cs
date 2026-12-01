#if FULLGAME
using HarmonyLib;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace Together;

internal sealed class EndingLabBakedObject : MonoBehaviour { internal bool critical; }

// EndLabScript holds direct references into this prefab. Replacing a baked
// scientist/device with a loose Resources clone severs those references (some
// fullgame lab objects do not even have a standalone Resources prefab).
internal static class EndingLabObjects {
    static readonly List<GameObject> baked = new();
    internal static void Capture(EndLabScript lab) {
        baked.Clear();
        var root = lab.transform.root;
        var references = new List<Transform>();
        foreach (var component in new Component[] { lab.scientistAnim, lab.scientist, lab.surgicalDevice, lab.injector,
            lab.surgeryDoor, lab.doorJoint, lab.endGuardSpawner, lab.turret })
            if (component != null) references.Add(component.transform);
        if (lab.removedHeart != null) references.Add(lab.removedHeart.transform);
        references.AddRange(root.GetComponentsInChildren<LampScript>(true).Select(l => l.transform));
        foreach (var go in root.GetComponentsInChildren<BuildingEntity>(true).Select(b => b.gameObject)
            .Concat(root.GetComponentsInChildren<Item>(true).Select(i => i.gameObject)).Distinct()) {
            var marker = go.GetComponent<EndingLabBakedObject>() ?? go.AddComponent<EndingLabBakedObject>();
            marker.critical = go.GetComponent<GuardScript>() == null && references.Any(t => t == go.transform || t.IsChildOf(go.transform));
            baked.Add(go);
        }
        log.l($"[ending] retained laboratory scene bindings root={root.name} objects={baked.Count}");
    }
    internal static bool Keep(GameObject go) => EndingFlow.Active && go != null && go.GetComponent<EndingLabBakedObject>()?.critical == true;
    internal static bool SceneCritical(GameObject go) => Keep(go);
    internal static GameObject Bind(string resource, Vector2 position) {
        if (!EndingFlow.Active || !Net.IsClient || WorldGeneration.world == null || WorldGeneration.world.biomeDepth != 11) return null;
        return baked.FirstOrDefault(go => Keep(go) && !NetObjectRegistry.IsRegistered(go) &&
            SyncInfo.GetItemID(go) == resource && Vector2.Distance(go.transform.position, position) < .5f);
    }

    // A checkpoint client skips seed generation, so vanilla WorldGenerateTerrain
    // never runs GenerateEntityAtPos(Vector2.one * .5f, "Special/EndLab") there.
    // The snapshot restores Item/BuildingEntity children; the DOSPAWN scene
    // (EndLabScript, scientist, doors, surgical device) has to be spawned here.
    internal static IEnumerator SpawnCheckpointScene(WorldGeneration world) {
        if (!EndingFlow.Active || !Net.IsClient || world == null || world.biomeDepth != 11 ||
            EndLabScript.instance != null) yield break;
        GameObject prefab = Resources.Load<GameObject>("Special/EndLab");
        if (prefab == null) {
            log.warn("[ending] checkpoint scene missing Special/EndLab");
            yield break;
        }
        int spawned = 0;
        foreach (Transform child in prefab.transform) {
            if (child == null || child.name != "DOSPAWN") continue;
            Object.Instantiate(child.gameObject, child.localPosition, child.localRotation);
            spawned++;
        }
        if (spawned == 0) {
            log.warn("[ending] checkpoint scene has no DOSPAWN");
            yield break;
        }
        yield return null; // EndLabScript.Start runs before the escape state is applied
        log.l($"[ending] checkpoint client spawned laboratory scene lab={EndLabScript.instance != null} dos={spawned}");
    }
}
[HarmonyPatch(typeof(EndLabScript), "Awake")]
internal static class Ending_LabBindingsPatch {
    static void Postfix(EndLabScript __instance) { if (EndingFlow.Active) EndingLabObjects.Capture(__instance); }
}
#endif
