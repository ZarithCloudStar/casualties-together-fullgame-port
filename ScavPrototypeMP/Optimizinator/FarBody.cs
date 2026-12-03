#if FULLGAME
using CasualtiesTogetherUtils;
using System.Collections.Generic;
using Together;
using UnityEngine;

namespace KrokV5Optimization;

internal static class FarBody {
    const float Band = 8f;
    const string SlowUpdate = "SlowerUpdate";

    sealed class State {
        public readonly List<Behaviour> Visuals = new();
        public readonly HashSet<Rigidbody2D> Bodies = new();
        public Vector2 Position;
        public bool SlowPaused;
        public bool WasStanding;
    }

    static readonly Dictionary<NetBody, State> Held = new();
    static readonly List<NetBody> Waking = new();

    internal static bool Hold(NetBody nb, Vector2 position, bool carryingInSnapshot) {
        bool held = Held.TryGetValue(nb, out State state);
        if (!Net.IsRunning || !CanHold(nb, carryingInSnapshot) ||
            ClientViewRange.Contains(position, held ? -Band : Band)) {
            if (held)
                Release(nb);
            return false;
        }

        if (!held) {
            state = new State { WasStanding = nb.body.standing };
            Held.Add(nb, state);

            // Body, Limb, NetBody and their gameplay components keep running.
            PauseVisual(state, nb.body.bodyAnimator);
            PauseVisual(state, nb.body.armsAnimator);
            PauseVisual(state, nb.visual);
            foreach (IKHandle ik in nb.GetComponentsInChildren<IKHandle>(true))
                PauseVisual(state, ik);
            PausePhysics(nb, state);
        }

        state.Position = position;
        MoveRoot(nb, position);
        return true;
    }

    static bool CanHold(NetBody nb, bool carryingInSnapshot) {
        return nb != null && nb.isActiveAndEnabled && nb.syncBody != null && !nb.syncBody.IsDestroyed &&
            nb.syncBody.ClientManager == Net.ClientEntityManager &&
            nb.body != null && nb.body.limbs != null && nb.body.alive &&
            nb.IsPlayer && !nb.plr.IsLocal && !nb.IsBodyLocal() &&
            !carryingInSnapshot && nb.carrying_person == null && nb.piggybacking_on == null &&
            (!UIInGame.SpectatorModeActive || UIInGame.SpectatorCurrentTarget != nb.body.transform) &&
            ScavPlayer.LocalPlayer?.WoundviewTargetNetBodyId != nb.netId && !FriendThrow.StaleCarry(nb);
    }

    static void MoveRoot(NetBody nb, Vector2 at) {
        // The Shift arrow reads the NetBody (body root) transform. Move the
        // whole character root instead of only the body root: the limbs, held
        // items and world-space text (nametag / Talker lines) live beside the
        // body under chara and otherwise stay at the parking spot while the
        // body root moves. Moving the parent keeps the frozen pose intact.
        Transform root = nb.transform;
        Vector3 current = root.position;
        Vector3 target = new Vector3(at.x, at.y, current.z);
        if ((Vector2)current == at)
            return;
        Transform visualRoot = root.parent;
        if (visualRoot != null)
            visualRoot.position += target - current;
        else
            root.position = target;
    }

    static void PauseVisual(State state, Behaviour behaviour) {
        if (behaviour == null || !behaviour.enabled)
            return;
        state.Visuals.Add(behaviour);
        behaviour.enabled = false;
    }

    static void PausePhysics(NetBody nb, State state) {
        if (nb.IsInvoking(SlowUpdate)) {
            nb.CancelInvoke(SlowUpdate);
            state.SlowPaused = true;
        }

        UpdateStandingState(nb.body, state);
        PauseRigidbody(state, nb.body.rb);
        foreach (Limb limb in nb.body.limbs) {
            if (limb == null || limb.rb == null)
                continue;
            if (!limb.dismembered) {
                PauseRigidbody(state, limb.rb);
            } else if (state.Bodies.Remove(limb.rb)) {
                limb.rb.simulated = true;
            }
        }
    }

    static void UpdateStandingState(Body body, State state) {
        if (body.standing && !state.WasStanding && body.limbs != null) {
            // Stand has disabled these rigidbodies itself.
            foreach (Limb limb in body.limbs) {
                if (limb != null && limb.rb != body.rb)
                    state.Bodies.Remove(limb.rb);
            }
        }
        state.WasStanding = body.standing;
    }

    static void PauseRigidbody(State state, Rigidbody2D rb) {
        if (rb == null || !rb.simulated)
            return;
        state.Bodies.Add(rb);
        rb.simulated = false;
    }

    internal static void Tick() {
        if (Held.Count == 0)
            return;
        if (OptimizerMain.FarBodyEnabled.Value == false || !Net.IsRunning || !Net.IsClient || Net.IsServer) {
            ReleaseAll();
            return;
        }

        foreach (var pair in Held) {
            NetBody nb = pair.Key;
            State state = pair.Value;
            bool carried = nb != null && nb.syncBody != null && nb.syncBody._isPiggyback.Value;
            if (!CanHold(nb, carried) || ClientViewRange.Contains(state.Position, -Band)) {
                Waking.Add(nb);
                continue;
            }
            // Ragdoll transitions can re-enable limb simulation while the body is held.
            PausePhysics(nb, state);
            MoveRoot(nb, state.Position);
        }
        foreach (NetBody nb in Waking)
            Release(nb);
        Waking.Clear();
    }

    static void Release(NetBody nb) {
        State state = Held[nb];
        Held.Remove(nb);
        Restore(nb, state);
    }

    static void Restore(NetBody nb, State state) {
        if (nb != null && nb.body != null)
            UpdateStandingState(nb.body, state);
        foreach (Rigidbody2D rb in state.Bodies) {
            if (rb != null)
                rb.simulated = true;
        }
        foreach (Behaviour behaviour in state.Visuals) {
            if (behaviour != null)
                behaviour.enabled = true;
        }
        if (nb != null && state.SlowPaused && !nb.IsInvoking(SlowUpdate))
            nb.InvokeRepeating(SlowUpdate, 0.1f, 0.1f);
    }

    internal static void ReleaseAll() {
        foreach (var pair in Held)
            Restore(pair.Key, pair.Value);
        Held.Clear();
    }
}

internal static class ClientViewRange {
    static int _frame = -1;
    static bool _hasBody;
    static bool _hasCamera;
    static Vector2 _bodyPosition;
    static Vector2 _cameraPosition;
    static float _radius;

    internal static bool Contains(Vector2 point, float margin = 0f) {
        int frame = Time.frameCount;
        if (_frame != frame) {
            _frame = frame;
            Body body = ScavPlayer.LocalPlayer?.body;
            if (body == null)
                body = Util.GetLocalBodyNullable();
            Camera camera = Camera.main;
            _hasBody = body != null;
            _hasCamera = camera != null && camera.orthographic;
            if (_hasBody)
                _bodyPosition = body.transform.position;
            if (_hasCamera)
                _cameraPosition = camera.transform.position;

            float halfHeight = _hasCamera && camera.orthographicSize >= 1f ? camera.orthographicSize : 40f;
            float aspect = _hasCamera && camera.aspect >= 0.5f ? camera.aspect : 21f / 9f;
            float halfWidth = halfHeight * aspect;
            _radius = Mathf.Sqrt(halfWidth * halfWidth + halfHeight * halfHeight) * 1.5f;
        }

        float radius = Mathf.Max(0f, _radius + margin);
        float squared = radius * radius;
        return (!_hasBody && !_hasCamera) ||
            (_hasBody && (point - _bodyPosition).sqrMagnitude <= squared) ||
            (_hasCamera && (point - _cameraPosition).sqrMagnitude <= squared);
    }
}
#endif
