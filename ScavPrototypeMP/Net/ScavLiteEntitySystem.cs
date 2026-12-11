using BepInEx;
using CasualtiesTogetherUtils;
using LiteEntitySystem;
using LiteEntitySystem.Extensions;
using LiteEntitySystem.Internal;
using LiteEntitySystem.Transport;
using LiteNetLib;
using System;
using System.Collections.Generic;
using System.Linq;
using Unity.VisualScripting;
using UnityEngine;
using UnityEngine.Tilemaps;
using static GunScript;
using KrokV5Optimization;

namespace Together;



public class LiteEntitySystemLogger : LiteEntitySystem.ILogger {
    //public const string name = "LiteEntitySystem";
    public const string name = "LES";
    public const string prefix1 = (name + ": ");
    public BepInEx.Logging.ManualLogSource Logger = BepInEx.Logging.Logger.CreateLogSource(name);

    public void Log(string log) {
        if (Together.log.verbose) {
            Logger.LogInfo(log);

            if (Together.log.con) {
                Together.log.con.LogToConsole(prefix1 + log);
            }
        }
    }

    public void LogError(string log) {
        Logger.LogError(log);

        if (Together.log.con) {
            Together.log.con.LogToConsole($"<color=red>{name} ERROR: {log}</color>");
        }
    }

    public void LogWarning(string log) {
        if (Together.log.verbose) {
            Logger.LogWarning(log);

            if (Together.log.con) {
                Together.log.con.LogToConsole($"<color=yellow>{name} WARN: {log}</color>");
            }
        }
    }
}




public sealed class ScavEntityTypesMap : EntityTypesMap {
    public ScavEntityTypesMap Register<TEntity>(ushort id, EntityConstructor<TEntity> constructor) where TEntity : InternalEntity {
        if (id == 0) {
            throw new ArgumentNullException("id");
        }
        EntityClassInfo<TEntity>.ClassId = id;
        RegisteredTypes.Add(typeof(TEntity), new RegisteredTypeInfo(id, id.ToString(), constructor));
        MaxId = Math.Max(MaxId, id);
        return this;
    }

    public static EntityTypesMap CreateTypesMap() {
        ushort entityId = 2;
        return new ScavEntityTypesMap()
            .Register(entityId++, e => new BasePlayer(e))
            .Register(entityId++, e => new BasePlayerController(e))
            .Register(entityId++, e => new SyncBody(e))
            .Register(entityId++, e => new SyncInfo(e))
            .Register(entityId++, e => new ServerWorldStateSingleton(e))
            ;
    }



    [ServerReceiver((byte)NetmsgId.LiteEntitySystem)]
    static void ServerReceiver__LiteEntitySystem(knetid clientId, LiteNetLib.Utils.NetDataReader reader) {
        var plr = Net.ServerEntityManager.GetPlayer((byte)clientId);
        if (plr != null) {
            reader.SkipBytes(-sizeof(byte));
            var bytes = reader.GetRemainingBytes();
            var result = Net.ServerEntityManager.Deserialize(plr, bytes) ;
        }
    }

    static float nextLesDiagnostic;
#if FULLGAME
    static ClientEntityManager rejectedClientManager;

    internal static void ClearRejectedLesState() => rejectedClientManager = null;

    internal static bool DisconnectAfterRejectedLesState() {
        var rejected = rejectedClientManager;
        if (rejected == null || !ReferenceEquals(rejected, Net.ClientEntityManager)) return false;
        try { Multiplayer.ShutdownNetwork(); }
        finally {
            // ShutdownNetwork asks Unity to return to the menu before invoking
            // ShutdownReset. A missing scene object must not leave LES live.
            if (ReferenceEquals(rejected, Net.ClientEntityManager)) Net.ShutdownReset();
            Multiplayer.DoMultiplayerStatusMessageError("世界实体同步数据异常，请重新连接。 / Invalid world entity state. Please reconnect.");
        }
        return true;
    }
#endif

    [ClientReceiver((byte)NetmsgId.LiteEntitySystem)]
    static void ClientReceiver__LiteEntitySystem(knetid _, LiteNetLib.Utils.NetDataReader reader) {
        reader.SkipBytes(-sizeof(byte));
        var bytes = reader.GetRemainingBytes();
#if FULLGAME
        if (LoadReconnect.DeferLes(bytes)) return;
#endif
        ReceiveLesBytes(bytes);
    }

    internal static void ReceiveLesBytes(byte[] bytes) {
        var manager = Net.ClientEntityManager;
        if (manager == null || bytes.Length < 2) return;
#if FULLGAME
        if (ReferenceEquals(rejectedClientManager, manager)) return;
        DeserializeResult result;
        try { result = manager.Deserialize(bytes); }
        catch (InvalidLesStateException ex) {
            rejectedClientManager = manager;
            log.warn($"[LES receive] rejected state {ex.Message} packetBytes={bytes.Length} serverTick={manager.ServerTick} entities={manager.EntitiesCount}; reconnect required");
            return;
        }
#else
        var result = manager.Deserialize(bytes);
#endif
        if (result != DeserializeResult.Done && Time.realtimeSinceStartup >= nextLesDiagnostic) {
            nextLesDiagnostic = Time.realtimeSinceStartup + 2f;
            log.warn($"[LES receive] result={result} bytes={bytes.Length} tick={manager.ServerTick} entities={manager.EntitiesCount} loading={SharedMain.LocalWorldIsGenerating} body={ScavPlayer.LocalPlayer?.body != null}");
        }
    }



}

public struct BodyKnockbackPacket : INetSerializeByMemcpy {
    public Vector2 Velocity;
    public bool CloseUI;
}

public struct BodyTeleportPacket : INetSerializeByMemcpy {
    public Vector2 Position;
    public Vector2 Velocity;
    public float RagdollTime;
    public bool IsRight;
    public bool IsPiggyback;
    public knetid Piggyback;
    public bool IsStanding;

    public BodyTeleportPacket(NetBody nb) {
        Position = nb.GetPosition();
        Velocity = nb.body.GetVelocity();
        RagdollTime = nb.body.shock;
        IsRight = nb.body.isRight;
        IsStanding = nb.body.standing;
        var carrier = nb.piggybacking_on;
        IsPiggyback = carrier != null && carrier.syncBody != null;
        if (IsPiggyback) {
            Piggyback = carrier.netId;
        }
    }
}

//public struct BodyInputPacket {
//    public Vector2 Move;
//    public Vector2 LookPos;
//}

[EntityFlags(EntityFlags.UpdateOnClient)]
public class SyncBody : PredictableEntityLogic {
    public NetBody nb;
    public SyncVar<byte> characterSelected;

    [SyncVarFlags(SyncFlags.Interpolated | SyncFlags.LagCompensated | SyncFlags.AlwaysRollback)]
    internal SyncVar<Vector2> _position;
    private SyncVar<Vector2_4byte_200> _velocity;

    private SyncVar<SByteScalarVec2> _moveDir;
    [SyncVarFlags(SyncFlags.Interpolated | SyncFlags.LagCompensated)]
    private SyncVar<Vector2> _targetLookPos;
    private SyncVar<bool> _isRight;
    private SyncVar<bool> _crouching;
    private SyncVar<bool> _offHand;

    internal SyncVar<bool  > _standing;
    internal SyncVar<bool  > _isPiggyback;
    private SyncVar<knetid> _piggyback;
    internal SyncVar<bool> _climbing;
    internal float ClimbVelocity => ((Vector2)_velocity.Value).y;

    [SyncVarFlags(SyncFlags.AlwaysRollback)]
    public SyncVar<int> drng_attackCounter; // Melee, Guns
    [SyncVarFlags(SyncFlags.AlwaysRollback)]
    public SyncVar<int> drng_useCounter; // UseItem
    [SyncVarFlags(SyncFlags.AlwaysRollback)]
    public SyncVar<int> drng_damageCounter; // Limb Impacts and Spider bites

    public SyncVar<bool> Unchipped;

    #region RagdollThing

    [SyncVarFlags(SyncFlags.Interpolated | SyncFlags.SyncGroup3)]
    private SyncVar<Vector2_4byte_512> _ragdoll_limb0_pos;
    [SyncVarFlags(SyncFlags.Interpolated | SyncFlags.SyncGroup3)]
    private SyncVar<FloatAngle> _ragdoll_limb0_rot;
    [SyncVarFlags(SyncFlags.Interpolated | SyncFlags.SyncGroup3)]
    private SyncVar<Vector2_4byte_200> _ragdoll_limb0_vel;
    [SyncVarFlags(SyncFlags.Interpolated | SyncFlags.SyncGroup3)]
    private SyncVar<short> _ragdoll_limb0_angvel;

    [SyncVarFlags(SyncFlags.Interpolated | SyncFlags.SyncGroup3)]
    private SyncVar<Vector2_4byte_512> _ragdoll_limb1_pos;
    [SyncVarFlags(SyncFlags.Interpolated | SyncFlags.SyncGroup3)]
    private SyncVar<FloatAngle> _ragdoll_limb1_rot;
    [SyncVarFlags(SyncFlags.Interpolated | SyncFlags.SyncGroup3)]
    private SyncVar<Vector2_4byte_200> _ragdoll_limb1_vel;
    [SyncVarFlags(SyncFlags.Interpolated | SyncFlags.SyncGroup3)]
    private SyncVar<short> _ragdoll_limb1_angvel;

    [SyncVarFlags(SyncFlags.Interpolated | SyncFlags.SyncGroup3)]
    private SyncVar<Vector2_4byte_512> _ragdoll_limb2_pos;
    [SyncVarFlags(SyncFlags.Interpolated | SyncFlags.SyncGroup3)]
    private SyncVar<FloatAngle> _ragdoll_limb2_rot;
    [SyncVarFlags(SyncFlags.Interpolated | SyncFlags.SyncGroup3)]
    private SyncVar<Vector2_4byte_200> _ragdoll_limb2_vel;
    [SyncVarFlags(SyncFlags.Interpolated | SyncFlags.SyncGroup3)]
    private SyncVar<short> _ragdoll_limb2_angvel;

    [SyncVarFlags(SyncFlags.Interpolated | SyncFlags.SyncGroup3)]
    private SyncVar<Vector2_4byte_512> _ragdoll_limb3_pos;
    [SyncVarFlags(SyncFlags.Interpolated | SyncFlags.SyncGroup3)]
    private SyncVar<FloatAngle> _ragdoll_limb3_rot;
    [SyncVarFlags(SyncFlags.Interpolated | SyncFlags.SyncGroup3)]
    private SyncVar<Vector2_4byte_200> _ragdoll_limb3_vel;
    [SyncVarFlags(SyncFlags.Interpolated | SyncFlags.SyncGroup3)]
    private SyncVar<short> _ragdoll_limb3_angvel;

    [SyncVarFlags(SyncFlags.Interpolated | SyncFlags.SyncGroup3)]
    private SyncVar<Vector2_4byte_512> _ragdoll_limb4_pos;
    [SyncVarFlags(SyncFlags.Interpolated | SyncFlags.SyncGroup3)]
    private SyncVar<FloatAngle> _ragdoll_limb4_rot;
    [SyncVarFlags(SyncFlags.Interpolated | SyncFlags.SyncGroup3)]
    private SyncVar<Vector2_4byte_200> _ragdoll_limb4_vel;
    [SyncVarFlags(SyncFlags.Interpolated | SyncFlags.SyncGroup3)]
    private SyncVar<short> _ragdoll_limb4_angvel;

    [SyncVarFlags(SyncFlags.Interpolated | SyncFlags.SyncGroup3)]
    private SyncVar<Vector2_4byte_512> _ragdoll_limb5_pos;
    [SyncVarFlags(SyncFlags.Interpolated | SyncFlags.SyncGroup3)]
    private SyncVar<FloatAngle> _ragdoll_limb5_rot;
    [SyncVarFlags(SyncFlags.Interpolated | SyncFlags.SyncGroup3)]
    private SyncVar<Vector2_4byte_200> _ragdoll_limb5_vel;
    [SyncVarFlags(SyncFlags.Interpolated | SyncFlags.SyncGroup3)]
    private SyncVar<short> _ragdoll_limb5_angvel;

    [SyncVarFlags(SyncFlags.Interpolated | SyncFlags.SyncGroup3)]
    private SyncVar<Vector2_4byte_512> _ragdoll_limb6_pos;
    [SyncVarFlags(SyncFlags.Interpolated | SyncFlags.SyncGroup3)]
    private SyncVar<FloatAngle> _ragdoll_limb6_rot;
    [SyncVarFlags(SyncFlags.Interpolated | SyncFlags.SyncGroup3)]
    private SyncVar<Vector2_4byte_200> _ragdoll_limb6_vel;
    [SyncVarFlags(SyncFlags.Interpolated | SyncFlags.SyncGroup3)]
    private SyncVar<short> _ragdoll_limb6_angvel;

    [SyncVarFlags(SyncFlags.Interpolated | SyncFlags.SyncGroup3)]
    private SyncVar<Vector2_4byte_512> _ragdoll_limb7_pos;
    [SyncVarFlags(SyncFlags.Interpolated | SyncFlags.SyncGroup3)]
    private SyncVar<FloatAngle> _ragdoll_limb7_rot;
    [SyncVarFlags(SyncFlags.Interpolated | SyncFlags.SyncGroup3)]
    private SyncVar<Vector2_4byte_200> _ragdoll_limb7_vel;
    [SyncVarFlags(SyncFlags.Interpolated | SyncFlags.SyncGroup3)]
    private SyncVar<short> _ragdoll_limb7_angvel;

    [SyncVarFlags(SyncFlags.Interpolated | SyncFlags.SyncGroup3)]
    private SyncVar<Vector2_4byte_512> _ragdoll_limb8_pos;
    [SyncVarFlags(SyncFlags.Interpolated | SyncFlags.SyncGroup3)]
    private SyncVar<FloatAngle> _ragdoll_limb8_rot;
    [SyncVarFlags(SyncFlags.Interpolated | SyncFlags.SyncGroup3)]
    private SyncVar<Vector2_4byte_200> _ragdoll_limb8_vel;
    [SyncVarFlags(SyncFlags.Interpolated | SyncFlags.SyncGroup3)]
    private SyncVar<short> _ragdoll_limb8_angvel;

    [SyncVarFlags(SyncFlags.Interpolated | SyncFlags.SyncGroup3)]
    private SyncVar<Vector2_4byte_512> _ragdoll_limb9_pos;
    [SyncVarFlags(SyncFlags.Interpolated | SyncFlags.SyncGroup3)]
    private SyncVar<FloatAngle> _ragdoll_limb9_rot;
    [SyncVarFlags(SyncFlags.Interpolated | SyncFlags.SyncGroup3)]
    private SyncVar<Vector2_4byte_200> _ragdoll_limb9_vel;
    [SyncVarFlags(SyncFlags.Interpolated | SyncFlags.SyncGroup3)]
    private SyncVar<short> _ragdoll_limb9_angvel;

    [SyncVarFlags(SyncFlags.Interpolated | SyncFlags.SyncGroup3)]
    private SyncVar<Vector2_4byte_512> _ragdoll_limb10_pos;
    [SyncVarFlags(SyncFlags.Interpolated | SyncFlags.SyncGroup3)]
    private SyncVar<FloatAngle> _ragdoll_limb10_rot;
    [SyncVarFlags(SyncFlags.Interpolated | SyncFlags.SyncGroup3)]
    private SyncVar<Vector2_4byte_200> _ragdoll_limb10_vel;
    [SyncVarFlags(SyncFlags.Interpolated | SyncFlags.SyncGroup3)]
    private SyncVar<short> _ragdoll_limb10_angvel;

    [SyncVarFlags(SyncFlags.Interpolated | SyncFlags.SyncGroup3)]
    private SyncVar<Vector2_4byte_512> _ragdoll_limb11_pos;
    [SyncVarFlags(SyncFlags.Interpolated | SyncFlags.SyncGroup3)]
    private SyncVar<FloatAngle> _ragdoll_limb11_rot;
    [SyncVarFlags(SyncFlags.Interpolated | SyncFlags.SyncGroup3)]
    private SyncVar<Vector2_4byte_200> _ragdoll_limb11_vel;
    [SyncVarFlags(SyncFlags.Interpolated | SyncFlags.SyncGroup3)]
    private SyncVar<short> _ragdoll_limb11_angvel;

    [SyncVarFlags(SyncFlags.Interpolated | SyncFlags.SyncGroup3)]
    private SyncVar<Vector2_4byte_512> _ragdoll_limb12_pos;
    [SyncVarFlags(SyncFlags.Interpolated | SyncFlags.SyncGroup3)]
    private SyncVar<FloatAngle> _ragdoll_limb12_rot;
    [SyncVarFlags(SyncFlags.Interpolated | SyncFlags.SyncGroup3)]
    private SyncVar<Vector2_4byte_200> _ragdoll_limb12_vel;
    [SyncVarFlags(SyncFlags.Interpolated | SyncFlags.SyncGroup3)]
    private SyncVar<short> _ragdoll_limb12_angvel;

    [SyncVarFlags(SyncFlags.Interpolated | SyncFlags.SyncGroup3)]
    private SyncVar<Vector2_4byte_512> _ragdoll_limb13_pos;
    [SyncVarFlags(SyncFlags.Interpolated | SyncFlags.SyncGroup3)]
    private SyncVar<FloatAngle> _ragdoll_limb13_rot;
    [SyncVarFlags(SyncFlags.Interpolated | SyncFlags.SyncGroup3)]
    private SyncVar<Vector2_4byte_200> _ragdoll_limb13_vel;
    [SyncVarFlags(SyncFlags.Interpolated | SyncFlags.SyncGroup3)]
    private SyncVar<short> _ragdoll_limb13_angvel;

    [SyncVarFlags(SyncFlags.Interpolated | SyncFlags.SyncGroup3)]
    private SyncVar<Vector2_4byte_512> _ragdoll_limb14_pos;
    [SyncVarFlags(SyncFlags.Interpolated | SyncFlags.SyncGroup3)]
    private SyncVar<FloatAngle> _ragdoll_limb14_rot;
    [SyncVarFlags(SyncFlags.Interpolated | SyncFlags.SyncGroup3)]
    private SyncVar<Vector2_4byte_200> _ragdoll_limb14_vel;
    [SyncVarFlags(SyncFlags.Interpolated | SyncFlags.SyncGroup3)]
    private SyncVar<short> _ragdoll_limb14_angvel;

    static float _RAGDOLL_DIST_MARGIN = 0.05f * 0.05f;
    static float _RAGDOLL_ANGVEL_QUANTIZE = 100;
    internal void WriteRagdollData() {
        var limbs = nb.body.limbs;
        Limb limb;



        limb = nb.body.limbs[0];
        _ragdoll_limb0_pos.Value = limb.GetPosition();
        _ragdoll_limb0_rot.Value = limb.rb.rotation;
        _ragdoll_limb0_vel.Value = limb.rb.velocity;
        _ragdoll_limb0_angvel.Value = Util_MPExtensions.QuantizeFloatToShort(limb.rb.angularVelocity, _RAGDOLL_ANGVEL_QUANTIZE);


        limb = nb.body.limbs[1];
        _ragdoll_limb1_pos.Value = limb.GetPosition();
        _ragdoll_limb1_rot.Value = limb.rb.rotation;
        _ragdoll_limb1_vel.Value = limb.rb.velocity;
        _ragdoll_limb1_angvel.Value = Util_MPExtensions.QuantizeFloatToShort(limb.rb.angularVelocity, _RAGDOLL_ANGVEL_QUANTIZE);


        limb = nb.body.limbs[2];
        _ragdoll_limb2_pos.Value = limb.GetPosition();
        _ragdoll_limb2_rot.Value = limb.rb.rotation;
        _ragdoll_limb2_vel.Value = limb.rb.velocity;
        _ragdoll_limb2_angvel.Value = Util_MPExtensions.QuantizeFloatToShort(limb.rb.angularVelocity, _RAGDOLL_ANGVEL_QUANTIZE);


        limb = nb.body.limbs[3];
        _ragdoll_limb3_pos.Value = limb.GetPosition();
        _ragdoll_limb3_rot.Value = limb.rb.rotation;
        _ragdoll_limb3_vel.Value = limb.rb.velocity;
        _ragdoll_limb3_angvel.Value = Util_MPExtensions.QuantizeFloatToShort(limb.rb.angularVelocity, _RAGDOLL_ANGVEL_QUANTIZE);


        limb = nb.body.limbs[4];
        _ragdoll_limb4_pos.Value = limb.GetPosition();
        _ragdoll_limb4_rot.Value = limb.rb.rotation;
        _ragdoll_limb4_vel.Value = limb.rb.velocity;
        _ragdoll_limb4_angvel.Value = Util_MPExtensions.QuantizeFloatToShort(limb.rb.angularVelocity, _RAGDOLL_ANGVEL_QUANTIZE);


        limb = nb.body.limbs[5];
        _ragdoll_limb5_pos.Value = limb.GetPosition();
        _ragdoll_limb5_rot.Value = limb.rb.rotation;
        _ragdoll_limb5_vel.Value = limb.rb.velocity;
        _ragdoll_limb5_angvel.Value = Util_MPExtensions.QuantizeFloatToShort(limb.rb.angularVelocity, _RAGDOLL_ANGVEL_QUANTIZE);


        limb = nb.body.limbs[6];
        _ragdoll_limb6_pos.Value = limb.GetPosition();
        _ragdoll_limb6_rot.Value = limb.rb.rotation;
        _ragdoll_limb6_vel.Value = limb.rb.velocity;
        _ragdoll_limb6_angvel.Value = Util_MPExtensions.QuantizeFloatToShort(limb.rb.angularVelocity, _RAGDOLL_ANGVEL_QUANTIZE);


        limb = nb.body.limbs[7];
        _ragdoll_limb7_pos.Value = limb.GetPosition();
        _ragdoll_limb7_rot.Value = limb.rb.rotation;
        _ragdoll_limb7_vel.Value = limb.rb.velocity;
        _ragdoll_limb7_angvel.Value = Util_MPExtensions.QuantizeFloatToShort(limb.rb.angularVelocity, _RAGDOLL_ANGVEL_QUANTIZE);


        limb = nb.body.limbs[8];
        _ragdoll_limb8_pos.Value = limb.GetPosition();
        _ragdoll_limb8_rot.Value = limb.rb.rotation;
        _ragdoll_limb8_vel.Value = limb.rb.velocity;
        _ragdoll_limb8_angvel.Value = Util_MPExtensions.QuantizeFloatToShort(limb.rb.angularVelocity, _RAGDOLL_ANGVEL_QUANTIZE);


        limb = nb.body.limbs[9];
        _ragdoll_limb9_pos.Value = limb.GetPosition();
        _ragdoll_limb9_rot.Value = limb.rb.rotation;
        _ragdoll_limb9_vel.Value = limb.rb.velocity;
        _ragdoll_limb9_angvel.Value = Util_MPExtensions.QuantizeFloatToShort(limb.rb.angularVelocity, _RAGDOLL_ANGVEL_QUANTIZE);


        limb = nb.body.limbs[10];
        _ragdoll_limb10_pos.Value = limb.GetPosition();
        _ragdoll_limb10_rot.Value = limb.rb.rotation;
        _ragdoll_limb10_vel.Value = limb.rb.velocity;
        _ragdoll_limb10_angvel.Value = Util_MPExtensions.QuantizeFloatToShort(limb.rb.angularVelocity, _RAGDOLL_ANGVEL_QUANTIZE);


        limb = nb.body.limbs[11];
        _ragdoll_limb11_pos.Value = limb.GetPosition();
        _ragdoll_limb11_rot.Value = limb.rb.rotation;
        _ragdoll_limb11_vel.Value = limb.rb.velocity;
        _ragdoll_limb11_angvel.Value = Util_MPExtensions.QuantizeFloatToShort(limb.rb.angularVelocity, _RAGDOLL_ANGVEL_QUANTIZE);


        limb = nb.body.limbs[12];
        _ragdoll_limb12_pos.Value = limb.GetPosition();
        _ragdoll_limb12_rot.Value = limb.rb.rotation;
        _ragdoll_limb12_vel.Value = limb.rb.velocity;
        _ragdoll_limb12_angvel.Value = Util_MPExtensions.QuantizeFloatToShort(limb.rb.angularVelocity, _RAGDOLL_ANGVEL_QUANTIZE);


        limb = nb.body.limbs[13];
        _ragdoll_limb13_pos.Value = limb.GetPosition();
        _ragdoll_limb13_rot.Value = limb.rb.rotation;
        _ragdoll_limb13_vel.Value = limb.rb.velocity;
        _ragdoll_limb13_angvel.Value = Util_MPExtensions.QuantizeFloatToShort(limb.rb.angularVelocity, _RAGDOLL_ANGVEL_QUANTIZE);


        limb = nb.body.limbs[14];
        _ragdoll_limb14_pos.Value = limb.GetPosition();
        _ragdoll_limb14_rot.Value = limb.rb.rotation;
        _ragdoll_limb14_vel.Value = limb.rb.velocity;
        _ragdoll_limb14_angvel.Value = Util_MPExtensions.QuantizeFloatToShort(limb.rb.angularVelocity, _RAGDOLL_ANGVEL_QUANTIZE);


    }
    bool _RagdollReadIndividualLimb(Limb limb, ref SyncVar<Vector2_4byte_512> syncpos, ref SyncVar<FloatAngle> syncrot, ref SyncVar<Vector2_4byte_200> syncvel, ref SyncVar<short> syncangvel) {
        Vector2 position = syncpos.InterpolatedValue;
        if (limb == null || limb.dismembered || limb.rb == null) return true;
        if (!limb.rb.isKinematic) {
            limb.rb.velocity = Vector2.zero;
            limb.rb.angularVelocity = 0f;
            limb.rb.isKinematic = true;
        }
        limb.transform.position = position;
        limb.rb.rotation = syncrot.InterpolatedValue;
        return true;
    }

    static void ReleaseRemoteLimbs(Body body) {
        if (body == null || body.limbs == null) return;
        foreach (Limb limb in body.limbs) {
            if (limb != null && limb.rb != null && limb.rb.isKinematic)
                limb.rb.isKinematic = false;
        }
    }

    internal void ReadRagdollData() {


        if (!_RagdollReadIndividualLimb(nb.body.limbs[0], ref _ragdoll_limb0_pos, ref _ragdoll_limb0_rot, ref _ragdoll_limb0_vel, ref _ragdoll_limb0_angvel)) return;

        if (!_RagdollReadIndividualLimb(nb.body.limbs[1], ref _ragdoll_limb1_pos, ref _ragdoll_limb1_rot, ref _ragdoll_limb1_vel, ref _ragdoll_limb1_angvel)) return;

        if (!_RagdollReadIndividualLimb(nb.body.limbs[2], ref _ragdoll_limb2_pos, ref _ragdoll_limb2_rot, ref _ragdoll_limb2_vel, ref _ragdoll_limb2_angvel)) return;

        if (!_RagdollReadIndividualLimb(nb.body.limbs[3], ref _ragdoll_limb3_pos, ref _ragdoll_limb3_rot, ref _ragdoll_limb3_vel, ref _ragdoll_limb3_angvel)) return;

        if (!_RagdollReadIndividualLimb(nb.body.limbs[4], ref _ragdoll_limb4_pos, ref _ragdoll_limb4_rot, ref _ragdoll_limb4_vel, ref _ragdoll_limb4_angvel)) return;

        if (!_RagdollReadIndividualLimb(nb.body.limbs[5], ref _ragdoll_limb5_pos, ref _ragdoll_limb5_rot, ref _ragdoll_limb5_vel, ref _ragdoll_limb5_angvel)) return;

        if (!_RagdollReadIndividualLimb(nb.body.limbs[6], ref _ragdoll_limb6_pos, ref _ragdoll_limb6_rot, ref _ragdoll_limb6_vel, ref _ragdoll_limb6_angvel)) return;

        if (!_RagdollReadIndividualLimb(nb.body.limbs[7], ref _ragdoll_limb7_pos, ref _ragdoll_limb7_rot, ref _ragdoll_limb7_vel, ref _ragdoll_limb7_angvel)) return;

        if (!_RagdollReadIndividualLimb(nb.body.limbs[8], ref _ragdoll_limb8_pos, ref _ragdoll_limb8_rot, ref _ragdoll_limb8_vel, ref _ragdoll_limb8_angvel)) return;

        if (!_RagdollReadIndividualLimb(nb.body.limbs[9], ref _ragdoll_limb9_pos, ref _ragdoll_limb9_rot, ref _ragdoll_limb9_vel, ref _ragdoll_limb9_angvel)) return;

        if (!_RagdollReadIndividualLimb(nb.body.limbs[10], ref _ragdoll_limb10_pos, ref _ragdoll_limb10_rot, ref _ragdoll_limb10_vel, ref _ragdoll_limb10_angvel)) return;

        if (!_RagdollReadIndividualLimb(nb.body.limbs[11], ref _ragdoll_limb11_pos, ref _ragdoll_limb11_rot, ref _ragdoll_limb11_vel, ref _ragdoll_limb11_angvel)) return;

        if (!_RagdollReadIndividualLimb(nb.body.limbs[12], ref _ragdoll_limb12_pos, ref _ragdoll_limb12_rot, ref _ragdoll_limb12_vel, ref _ragdoll_limb12_angvel)) return;

        if (!_RagdollReadIndividualLimb(nb.body.limbs[13], ref _ragdoll_limb13_pos, ref _ragdoll_limb13_rot, ref _ragdoll_limb13_vel, ref _ragdoll_limb13_angvel)) return;

        if (!_RagdollReadIndividualLimb(nb.body.limbs[14], ref _ragdoll_limb14_pos, ref _ragdoll_limb14_rot, ref _ragdoll_limb14_vel, ref _ragdoll_limb14_angvel)) return;

    }

    #endregion


    //public static RemoteCall<BodyTeleportPacket> _teleportRPC;


    public SyncBody(EntityParams entityParams) : base(entityParams) { _standing.Value = true; }

    protected override void OnConstructed() {
        CreateCharacter();
#if !RELEASE 
        log.l($"CREATED SyncBody: {nb} owner:{OwnerId}");
#endif 
    }

    private bool CreateCharacter() {
        if (nb == null) {

            if (Util.IsInMainMenu()) {
                return false;
            }
            if (nb == null) {
                var parent = GetParent<BasePlayer>();
                if (parent != null && parent.player != null) {
                    if (parent.player.IsLocal) {
                        ScavPlayer.TryGetLocalNetBody(out nb);
                        var sb = this;
                        NetBody._Internal_RegisterLiteNetLib(nb, parent.player, ref sb);
                    } else {
                        nb = NetBody.CreateNewPlayerCharacter(parent.player, this);
                    }
                } else {
                    nb = NetBody.CreateNewNPC(_position.Value, null, this);
                }
            }

            if (nb != null) {
                nb.syncBody = this;
                return true;
            } else {
                return false;
            }
        }
        return true;
    }

    protected override void RegisterRPC(ref RPCRegistrator r) {
        base.RegisterRPC(ref r);

        r.BindOnChange(this, ref _velocity, (e) => { OnVelocityUpdate(); }, BindOnChangeFlags.ExecuteOnSync);
        r.BindOnChange(this, ref _moveDir, (e) => { OnMoveDirUpdate(); }, BindOnChangeFlags.ExecuteOnSync);
        r.BindOnChange(this, ref Unchipped, (e) => { OnUnchippedChange(); }, BindOnChangeFlags.ExecuteOnSync);
        
    }

    void OnUnchippedChange() {
        if (nb != null) {
            nb.SetUnchipped(Unchipped.Value);
        }
    }

    public void ApplyBodyTeleportPacket(BodyTeleportPacket data) {
#if FULLGAME
        if (data.IsPiggyback && FriendThrow.StaleCarry(nb))
            return;
#endif
        if (CreateCharacter()) {
#if DEBUG
            if (log.verbose) log.devevent($"BodyTeleportPacket SB {nb}", data.Position);
#endif

            _position.Value = (data.Position);
            _velocity.Value = (data.Velocity);
            _isRight.Value = (data.IsRight);
            _standing.Value = data.IsStanding;
            _isPiggyback.Value = (data.IsPiggyback);
            _piggyback.Value = (data.Piggyback);

            ApplyBodyTeleportPacket(nb, data);
        }
    }
    public static void ApplyBodyTeleportPacket(NetBody nb, BodyTeleportPacket data) {
#if FULLGAME
        if (data.IsPiggyback && FriendThrow.StaleCarry(nb))
            return;
        if (!data.IsPiggyback)
            FriendThrow.NoteServerReleased(nb);
#endif
        log.devevent($"BodyTeleportPacket NB {nb}", data.Position);

        // Clear the carry before applying the supplied pose. Normal dismount also
        // stands and moves the rider, which would overwrite a throw's teleport.
        if (!data.IsPiggyback && nb.piggybacking_on != null)
            nb.StopPiggyback(true, keepPose: true);

        bool wantStand = data.IsStanding && nb.body.hasLegs && !data.IsPiggyback;
        if (nb.body.standing != wantStand) {
            if (wantStand)
                nb.body.ForceStand();
            else
                nb.body.Ragdoll();
        }

        nb.SetBodyPosition(data.Position);
        if (nb.IsBodyLocal() && ConsoleScript.instance != null) ConsoleScript.instance.noClipPos = data.Position;
        nb.body.SetVelocity(data.Velocity);
        nb.body.shock = data.RagdollTime;

        if (nb.body.standing) {
            nb.body.ForceSwitchDir(data.IsRight);
        }

        if (data.IsPiggyback) {
            if (NetBody.TryGetNetBodyFromId(data.Piggyback, out var target_nb)) {
                nb.StartPiggyback(target_nb, false, true);
            }
        }
    }

    private void OnVelocityUpdate() {
        if (Util.IsWorldGenerated() && CreateCharacter()) {
            if (!nb.IsLocal) {
                var newVelocity = Vector2.Lerp(nb.body.GetVelocity(), _velocity.Value, 0.7f);
                if (nb.body.standing) {
                    nb.body.rb.velocity = newVelocity;
                } else {
                    //nb.body.SetVelocity(newVelocity); // Done by ragdoll sync 
                }
            }
        }
    }
    private void OnMoveDirUpdate() {
        //if (CreateCharacter()) {
        //    if (!nb.is_local) {
        //        nb.last_sync_packet.compressedmoveDir = _moveDir.Value;
        //        nb.body.moveDir = (Vector2)_moveDir.Value;
        //        if (Time.realtimeSinceStartupAsDouble > nb._last_sync_packet_receive_time) {
        //            nb._last_sync_packet_receive_time = Time.realtimeSinceStartupAsDouble;
        //        }
        //    }
        //}
    }

    protected override void OnDestroy() {
#if !RELEASE 
        log.l($"OnDestroy SyncBody: {nb?.ToString()} owner:{OwnerId}");
#endif
        NetBody.DestroyNPC(nb);
    }


    protected override void Update() {
        base.Update();

        if (IsServer) {
            if (CreateCharacter() && nb.IsLocal) {
                WriteBodyData();
            }
        }
    }

    protected override void VisualUpdate() {
        if (CreateCharacter()) {
            if (!nb.IsBodyLocal()) {
                ApplyDataToBody();
            }
        }
    }

    internal void WriteBodyData(bool? climbing = null) {
        var p = nb.GetPosition();
        _position.Value = p;
        _velocity.Value = nb.rb.velocity;

        if (nb.IsBodyLocal()) {
            _moveDir.Value = (SByteScalarVec2)nb.moveDir;
        }
        _targetLookPos.Value = nb.body.targetLookPos;
        _isRight.Value = nb.body.isRight;
        _crouching.Value = nb.body.crouching;
        _offHand.Value = nb.body.handSlot != 0;
        _standing.Value = nb.body.standing;
        // Ragdoll syncgroup is handled in Player.SlowButFastUpdate 

        //if (!_standing.Value) 
        { // Write the ragdoll data
            WriteRagdollData();
        }

        var carrier = nb.piggybacking_on;
        _isPiggyback.Value = carrier != null && carrier.syncBody != null;
        _climbing.Value = _standing.Value && !_isPiggyback.Value &&
            (climbing ?? (nb.IsBodyLocal() ? nb.body.currentClimbable != null : _climbing.Value));
        if (_isPiggyback.Value) {
            _piggyback.Value = carrier.netId;
        }
    }

    public override string ToString() {
        if (nb != null) {
            return nb.ToString();
        }
        return $"SyncBody(Id: {Id})";
    }
    internal void ApplyDataToBody() {
#if FULLGAME
        // The carry snapshot also contains pre-throw limb poses and velocity.
        if (_isPiggyback.Value && FriendThrow.StaleCarry(nb))
            return;
#endif
        var body = nb.body;
#if FULLGAME
        if (OptimizerMain.FarBodyEnabled?.Value == true && Net.IsClient && !Net.IsServer &&
            FarBody.Hold(nb, _standing.Value ? _position.InterpolatedValue : _position.Value, _isPiggyback.Value)) {
            return;
        }
#endif

        // match bugfix2: smooth the remote look target. The raw value made the
        // upper body/aim snap at packet rate on stairs.
        body.targetLookPos = _targetLookPos.InterpolatedValue;
        body.moveDir = (Vector2)_moveDir.Value;
        body.crouching = _crouching.Value;
        body.handSlot = _offHand.Value ? 1 : 0;


        if (_isPiggyback.Value) {
            if (NetBody.TryGetNetBodyFromId(_piggyback.Value, out var target_nb)) {
                nb.StartPiggyback(target_nb, false, true);
            }
        } else {
#if FULLGAME
            FriendThrow.NoteServerReleased(nb);
#endif
            if (nb.IsPiggybacking()) {
                if (_standing.Value && body.hasLegs)
                    nb.StopPiggyback();
                else
                    nb.StopPiggyback(true, keepPose: true);
            }

            if (Net.IsServer || SharedMain.PositionIsInSimulatedChunk(nb.position)) {
                if (nb.body.standing) {
                    Vector2 interp = _position.InterpolatedValue;
                    nb.SetBodyPosition(interp);
                    EnemyMoveProbe.Note(this, EnemyMoveProbe.Interp, interp);
                    body.ForceSwitchDir(_isRight.Value);
                } else {
                    if (!KM.DistanceCheck(body.transform.position, _position.Value, 10)) {
                        Vector2 raw = _position.Value;
                        nb.SetBodyPosition(raw);
                        EnemyMoveProbe.Note(this, EnemyMoveProbe.RagdollSnap, raw);
                        //if (log.verbose) log.devevent($"BODY RAGDOLL POS CORRECTION {this.ToString()}", _position.Value);
                    } else {
                        EnemyMoveProbe.Note(this, EnemyMoveProbe.RagdollHold, body.transform.position);
                    }
                }

                if (body.IsBodyLocal() && body.alive) {
                    ConsoleScript.instance.noClipPos = body.transform.position;
                    //ConsoleScript.instance.freecamPos = pack.pos;
                    if (Util.IsGeneratingWorld() && !Con._DEV_FREECAM) {
                        PlayerCamera.main.transform.position = body.transform.position;
                    }
                }

                {
                    bool wantStand = _standing.Value && body.hasLegs;
                    if (wantStand) {
                        body.shock = 0; // ensure that he will not get ragdolled later imidietly
                    } else {
                        body.shock = 100;
                    }
                    if (body.standing != wantStand) {
                        if (wantStand) {
                            ReleaseRemoteLimbs(body);
                            body.ForceStand(); // force Stand
                        } else {
                            body.Ragdoll(); // ragdoll is guranteed to work
                        }
                    }
                }

                // fix the randomass jitter when on a rope
                if (body.currentClimbable != null && !body.grounded) {
                    var grabInfo = body.currentClimbable.GetGrabInfo(body.transform.position);
                    if (grabInfo.distanceToPlayer < 1) {
                        float climbVelocity = ClimbVelocity;
                        var predictedProgress = body.climbableProgress + (climbVelocity * 0.1f);
                        // idk why im doing this, i thought i could maybe make the rope jitter less noticable but idk if everything here is necessary 
                        if (predictedProgress >= body.currentClimbable.totalLength) {
                            body.climbableProgress = body.currentClimbable.totalLength - 0.0001f;
                            body.climbVelocity = 0f;
                        } else if (predictedProgress <= 0f) {
                            body.climbVelocity = 0f;
                        } else {
                            body.climbVelocity = climbVelocity;
                            body.climbableProgress = grabInfo.pathDistance;
                        }
                    } else if (grabInfo.distanceToPlayer > 2) {
                        body.StopClimbing();
                    }
                }

            } else {
                Vector2 raw = _position.Value;
                ReleaseRemoteLimbs(nb.body);
                if (body.hasLegs)
                    nb.body.ForceStand();
                nb.SetBodyPosition(raw);
                EnemyMoveProbe.Note(this, EnemyMoveProbe.SimOut, raw);
            }

        }

        // The carry flag can arrive before the client can resolve the carrier.
        readingRagdollData = !Net.IsServer && IsSyncGroupEnabled(SyncGroup.SyncGroup3) &&
            !body.standing && !_isPiggyback.Value && !nb.IsPiggybacking();
        if (readingRagdollData) {
            ReadRagdollData();
        }


        if (!body.IsBodyLocal() && body.sleeping && body.moveDir != Vector2.zero) { // if theyre sleeping and moving, they probably woke up
            body.sleeping = false;
        }
    }

    internal bool readingRagdollData = false;
    private ushort? lastRagdollPoseTick;

    internal bool AcceptRagdollPose(ushort tick) {
        if (lastRagdollPoseTick is ushort last && LiteEntitySystem.Utils.SequenceDiff(tick, last) <= 0) return false;
        lastRagdollPoseTick = tick;
        return true;
    }
}





public struct LiquidStackPart {
    public byte LiquidId;
    public float LiquidMl;

    // craft receipts still travel as whole millilitres. the live stack keeps the float.
    public static ushort Pack(float amount) {
        if (amount <= 0f) {
            return 0;
        }
        if (amount < 1f) {
            return 1;
        }
        int ml = Mathf.RoundToInt(amount);
        if (ml < 1) {
            ml = 1;
        }
        if (ml > ushort.MaxValue) {
            ml = ushort.MaxValue;
        }
        return (ushort)ml;
    }

    public override bool Equals(object obj) {
        var o = (LiquidStackPart)obj;
        return o.LiquidId == LiquidId && o.LiquidMl == LiquidMl;
    }
    public override int GetHashCode() {
        return System.HashCode.Combine(LiquidId, LiquidMl);
    }
}


internal static class SyncQuant {
    internal static float Condition(float v) {
        if (v <= 0f) {
            return 0f;
        }

        float rounded = Mathf.Round(v * 100f) * 0.01f;
        return rounded < 0.005f ? 0f : rounded;
    }

    internal static float Building(ref float peak, float hp) {
        if (hp > peak) {
            peak = hp;
        }

        float scale = peak > 1.5f ? peak : 1f;
        float step = scale * 0.01f;
        if (step < 0.0001f) {
            step = 0.01f;
        }
        return Mathf.Round(hp / step) * step;
    }
}

[EntityFlags(EntityFlags.UpdateOnClient)]
public class SyncInfo : PredictableEntityLogic {
    public SyncInfo(EntityParams entityParams) : base(entityParams) {
        _scale.Value = Vector2.zero;
        condition.Value = 1;
    }



    public double lastPositionUpdateTime = 0;
    // set when a position sample arrives. cleared by the pose tick that sees it.
    bool poseFresh;
    // the loose byte can land while _position is still the pre-release sample.
    bool poseHold;
    // first loose pose after a held byte: do not glide from the old ground pose.
    bool poseReset;
    bool poseSeen;
    byte posePrevData;

    void NotePositionSync() {
        lastPositionUpdateTime = Time.realtimeSinceStartupAsDouble;
        NotePoseSync();
    }

    void NotePoseSync() {
        poseFresh = true;
        poseHold = false;
    }

    // client pose glide. one server state is a single tick, so a slower write
    // used to finish in ~33ms and then hold. the span below is the ticks since
    // the previous sample, divided by the server rate.
    bool _poseGlide;
    ushort _poseTick;
    Vector2 _poseFrom;
    Vector2 _poseTo;
    float _poseFromAng;
    float _poseToAng;
    float _poseStart;
    float _poseDur;


#if FULLGAME
    public SyncVar<int> checkpointKey;
    public SyncVar<byte> lifepodPump;
#endif
    public readonly SyncString resourceId = new();

    [SyncVarFlags(SyncFlags.Interpolated | SyncFlags.AlwaysRollback)]
    public SyncVar<Vector2_4byte_512> _position;
    [SyncVarFlags(SyncFlags.Interpolated)]
    public SyncVar<FloatAngle> _rotation;

    public SyncVar<Vector2_4byte_200> _velocity;

    private readonly SyncList<LiquidStackPart> _liquidStack = new();

    [SyncVarFlags(SyncFlags.AlwaysRollback)]
    public SyncVar<byte> container_data1; // is 0 when no container
    [SyncVarFlags(SyncFlags.AlwaysRollback)]
    public SyncVar<knetid> container_netId;
    // LES reuses the id and bumps Version. this is the Version from the write, so a later occupant is not this container.
    [SyncVarFlags(SyncFlags.AlwaysRollback)]
    public SyncVar<byte> container_ver;
    public SyncVar<bool> rb_dynamic;
    public SyncVar<bool> itemLock;

    public SyncVar<Vector2> _scale; // default is 1,1

    // RB2DSyncPacket
    private const float angvel_to_short = 1f / 200f * (float)short.MaxValue;
    public SyncVar<short> angvel_quantized; // make it max 200
                                   // both Item and building
    public float angvel {
        get { return (float)angvel_quantized / angvel_to_short; }
        set { angvel_quantized.Value = (short)Mathf.Clamp(value * angvel_to_short, short.MinValue, short.MaxValue); }
    }

    [SyncVarFlags(SyncFlags.AlwaysRollback)]
    public SyncVar<float> condition; // aka health for buildings
    float _conditionPeak;

    // Item stuff
    public SyncVar<byte> compressedboughtitemtime;
    public float boughtitemtime { get { return compressedboughtitemtime.Value / 0.85f; } set { compressedboughtitemtime.Value = (byte)(Mathf.Clamp(value, 0, 300f) * 0.85f); } }  // cuz its 0 to 300 

    public SyncVar<byte> compressedwetTime;
    public float wetTime { get { return compressedwetTime.Value / 255f * 125f; } set { compressedwetTime.Value = (byte)(Mathf.Clamp(value, 0, 125f) / 125f * 255f); } }  // cuz its 0 to 120 

    public SyncVar<bool> freshitemdrop;
    public SyncVar<byte> freshDropTenths;
    // the gold slot. save already writes item.favourited. this is what other machines see.
    public SyncVar<bool> favourited;
#if FULLGAME
    public SyncVar<byte> itemSwatch;
    public readonly SyncString itemLabel = new();
#endif

    public enum CurrentBattery : byte {
        None,
        smallbattery,
        mediumbattery,
        largebattery
    }
    public SyncVar<byte> current_battery;

    //  Plush index or the building special_value
    public SyncVar<byte> specialdata1;
    public SyncVar<float> specialdata2; // data0 for customitembehavior thing
    public SyncVar<byte> rounds;


    //SpiderSyncPacket  
    public SyncVar<Vector2_4byte_512> spider_target;
    public SyncVar<float> spider_biteCooldown;
    public SyncVar<float> spider_stunTime;

    //Trader  
    public SyncVar<Vector2_4byte_512> trader_desiredpos;

    // GunSyncPacket  
    public SyncVar<bool> gun_racked;
    public SyncVar<bool> gun_safe;
    public SyncVar<bool> gun_hasMag;
    public SyncVar<bool> gun_roundInChamber;
    public SyncVar<bool> gun_roundInChamber_is_casing;

    // NonDescCanSyncPacket
    public SyncVar<float> nondesc_water;
    public SyncVar<float> nondesc_fat;
    public SyncVar<float> nondesc_food;
    public SyncVar<float> nondesc_happiness;
    public SyncVar<float> nondesc_sickness;
    private readonly SyncList<LiquidStackPart> nondesc_liquids = new();
    
    // BuildingSyncPacket:  
    public SyncVar<bool> building_backgroundified;

    [SyncVarFlags(SyncFlags.Interpolated)]
    public SyncVar<Vector2_4byte_512> grabberplant_tipPos;

    //public SyncVar<Color24> lightColor;





    protected override void OnConstructed() {
        NetObjectRegistry.NetIdToSyncInfoDict[Id] = this;
        CreateObject();
#if !RELEASE
        log.l($"CREATED SyncInfo: resourceId: {resourceId.Value} \tId:{Id} Owner:{OwnerId}");
#endif
        if (go == null) {
            if (String.IsNullOrEmpty(resourceId.Value)) {
                if (Net.IsServer) {
                    Destroy();
                }
            }
            // construct already tried. next try waits, so we don't hammer CreateObject this frame.
            if (Net.IsClient)
                nullGoRetryAt = Time.unscaledTime + NullGoRetryDelay;
        } else {
            if (Net.IsServer) {
                WriteObjectIntoPacket();
            }
        }
        lastUpdateTick = (ushort)((IsClient ? ClientManager.ServerTick : Net.ServerTick) - 1);
        useIgnoreArmed = false;
    }

    // A container ID can outlive its GameObject while a child still names it.
    private const byte MissingObject = 5;
    private bool clientItemRetired;
    internal bool HasLostObject => container_data1.Value == MissingObject;
    internal bool ItemUnavailable => IsDestroyed || clientItemRetired || HasLostObject ||
        container_data1.Value == ItemSync.OfflineStored;

    public bool CreateObject() {
        if (IsClient) {
            if (ItemUnavailable || ClientManager != Net.ClientEntityManager) return false;
            // Scene unload clears the object registries while remote LES entities
            // survive. Reindex a replica before its children try to resolve it.
            if (!NetObjectRegistry.NetIdToSyncInfoDict.TryGetValue(Id, out var indexed) || !ReferenceEquals(indexed, this))
                NetObjectRegistry.NetIdToSyncInfoDict[Id] = this;
        }
#if FULLGAME
        if (WorldSnapshotTransfer.BlockClientObjects) return false;
        WorldSnapshotTransfer.Adopt(this);
        if (Net.IsClient && go != null) {
            WorldSnapshotTransfer.MarkNetworkInstance(go, checkpointKey.Value);
            ApplyLifepodPump(go);
        }
#endif
        // the slot mesh can still be registered after go was cleared. returning here
        // used to leave go null, so the container byte and the destroy never touched it.
        if (go == null)
            RebindMesh();
        if (tracker != null && go == null && tracker.gameObject != null && ReferenceEquals(tracker.syncInfo, this))
            go = tracker.gameObject;
        if (tracker != null && go != null) {
            tracker.syncId = Id;
            objectWasSpawned = true;
            if (!NetObjectRegistry.SyncRegistry.TryGetValue(go, out SyncInfo listed) || !ReferenceEquals(listed, this))
                NetObjectRegistry.SyncRegistry[go] = this;
            return true;
        }
        // far drop unhooked this tracker and kept the mesh. spawning another would duplicate it.
        if (tracker != null && tracker.gameObject != null)
            return false;
        if (go == null) {
            if (!Net.IsServer && TrapClaim.GlassBlocked(Id)) return false;
            // A carried item has no current world pose. Do not create a dynamic
            // loose replica at its stale pose while its owner is still loading.
            // RetryNullObject retries this same entity; no provisional mesh/id.
            if (Net.IsClient && container_data1.Value != 0 && !CarryParentReady()) return false;
            if (!Util.IsWorldInstantiated() || String.IsNullOrEmpty(resourceId.Value)) {
                return false;
            }
            if (objectWasSpawned && Util.IsGeneratingWorld()) {
                return false;
            }

            go = InstantiateResource(resourceId.Value, SpawnNearOwner());
        }
        if (go != null) {
            objectWasSpawned = true;
            if (tracker == null) {
                tracker = go.GetOrAddComponent<SyncInfoGameObjectTracker>();
                tracker.syncInfo = this;
                tracker.syncId = Id;
                NetObjectRegistry.SyncRegistry[go] = this;
            }
            if (!Net.IsServer) {
                ApplyPacketToObject(initial: true);
            }

            return true;
        }
        return false;
    }

    // worn and bagged gear does not write a pose while it is on a body.
    // a late joiner used to build it at that old loose spot. spawn it on the owner instead.
    Vector2 SpawnNearOwner() {
        Vector2 pos = _position.Value;
        if (Net.IsServer || container_data1.Value == 0)
            return pos;
        try {
            byte data = container_data1.Value;
            // a body slot only sits on that body. the id may already belong to a plant.
            if (data >= 100 && ContainerLink.TryBody(this, out NetBody nb) && nb != null)
                return nb.transform.position;
            if (data == 1 && ContainerLink.TryBag(this, out SyncInfo bag) && bag.container != null)
                return bag.go.transform.position;
        } catch (Exception) {
        }
        return pos;
    }

    bool CarryParentReady() {
        if (!Util.IsWorldGenerated()) return false;
        byte data = container_data1.Value;
        if (data >= 100) {
            if (!ContainerLink.TryBody(this, out NetBody owner) || owner.body == null) return false;
            if (data == 100) return owner.body.limbs != null;
            int slot = data - 200;
            return owner.body.slots != null && slot >= 0 && slot < owner.body.slots.Length && owner.body.slots[slot] != null;
        }
        return data == 1 && ContainerLink.TryBag(this, out SyncInfo bag) && bag.container != null;
    }



    bool CheckIgnore() {
        prev_was_ignored = last_was_ignored;
        last_was_ignored = IsIgnored();
        if (last_was_ignored) { 
            return false;
        }
        // the round trip is over. a later use may arm again.
        useIgnoreArmed = false;
        lastUpdateTick = (ushort)(Net.ServerTick - 1);
        return true;
    }


    static HashSet<string> UnfoundResourceIds = new HashSet<string>();

#if FULLGAME
    // lab slim guns are nested scene objects with no standalone Resources prefab.
    // bind the local copy the join clear kept instead of loading the wide turret.
    static GameObject ClaimSlimTurret(Vector2 pos) {
        CeilingTurret[] guns = UnityEngine.Object.FindObjectsOfType<CeilingTurret>(true);
        CeilingTurret best = null;
        float bestSqr = 9f;
        for (int i = 0; i < guns.Length; i++) {
            CeilingTurret gun = guns[i];
            if (gun == null) continue;
            if (!LayerBuildingStream.IsSlimTurret(gun)) continue;
            BuildingEntity build = gun.GetComponent<BuildingEntity>();
            if (build == null) build = gun.GetComponentInParent<BuildingEntity>();
            GameObject root = build != null ? build.gameObject : gun.gameObject;
            if (NetObjectRegistry.IsRegistered(root)) continue;
            float sqr = ((Vector2)root.transform.position - pos).sqrMagnitude;
            if (sqr < bestSqr) {
                bestSqr = sqr;
                best = gun;
            }
        }
        if (best == null) return null;
        BuildingEntity held = best.GetComponent<BuildingEntity>();
        if (held == null) held = best.GetComponentInParent<BuildingEntity>();
        GameObject claimed = held != null ? held.gameObject : best.gameObject;
        claimed.transform.position = pos;
        return claimed;
    }
#endif

    GameObject InstantiateResource(string resourceId, in Vector2 pos) {
#if FULLGAME
        var checkpointObject = WorldSnapshotTransfer.Take(checkpointKey.Value, resourceId);
        if (checkpointObject != null) return checkpointObject;
        if (resourceId == LayerBuildingStream.SlimTurretId) {
            var slim = ClaimSlimTurret(pos);
            if (slim != null) return slim;
        }
        var laboratoryObject = EndingLabObjects.Bind(resourceId, pos);
        if (laboratoryObject != null) return laboratoryObject;
#endif
        bool isBackground = false;
        GameObject resource =
#if FULLGAME
            SnapshotPrefabCatalog.Resolve(resourceId);
#else
            Resources.Load<GameObject>(resourceId);
#endif

        if (resource == null) {
            if (condition.Value <= 0) { // Don't create it
                return null;
            }
#if FULLGAME
            if (Util.GameIsFull() && BackgroundSnapshot.IsResourceId(resourceId)) {
                if (!BackgroundSnapshot.TryResolveNetworkResource(resourceId, out resource)) return null;
                isBackground = true;
            } else
#endif
            if (resourceId.StartsWith(BuildingEntity_Start_MultiplayerPatch.identified_bg_prefix)) {
                if (ScavMPBuildingSynchronizer.known_entities_with_nonunique_id.TryGetValue(resourceId, out var bgstuff)) {
                    resource = bgstuff;
                    if (resource.TryGetComponent(out Tilemap tl)) {
                        isBackground = true;
                    }
                } else {
                    // It results in green backgrounds
                    if (Util.IsGeneratingWorld()) {
#if TESTING
                        log.warn($"Special resource was tried to get created too early! {resourceId}");
#endif
                        return null;
                    }
                    resource = Resources.Load<GameObject>(resourceId.Substring(BuildingEntity_Start_MultiplayerPatch.identified_bg_prefix.Count()));
                    if (resource) {
#if TESTING
                        log.warn($"Special resource wasn't known. But Resources.Load found something! {resourceId}");
#endif
                    } else {
                        if (UnfoundResourceIds.Add(resourceId)) {
                            log.error($"Special resource wasn't identified! {resourceId}");
                        }
                        return resource;
                    }
                }
            } else {
                if (UnfoundResourceIds.Add(resourceId)) {
                    log.error($"Resource does not exist: {resourceId} ");
                }
                return resource;
            }
        }
        if (resource == null) {
            // unknown resource
            return null;
        }

        // create the object 
        // The vines' Climbable.Start transforms prefab endpoints into world space once.
        bool isSpiceVine = resourceId == ScavMPBuildingSynchronizer.SpiceVineGround ||
            resourceId == ScavMPBuildingSynchronizer.SpiceVineCeiling;
        var initialRotation = isSpiceVine ? Quaternion.Euler(0f, 0f, _rotation.Value.Degrees) : Quaternion.identity;
        var instantiatedObject = UnityEngine.Object.Instantiate(resource, (Vector3)pos, initialRotation);
        if (isSpiceVine) {
            Vector2 scale = _scale.Value;
            instantiatedObject.transform.localScale = new Vector3(scale.x, scale.y, resource.transform.localScale.z);
        }
#if FULLGAME
        if (Net.IsClient) WorldSnapshotTransfer.MarkNetworkInstance(instantiatedObject, checkpointKey.Value);
        if (Util.GameIsFull() && BackgroundSnapshot.IsResourceId(resourceId)) BackgroundSnapshot.StripNestedBackgrounds(instantiatedObject);
#endif
        if (isBackground) {
            instantiatedObject.transform.SetParent(WorldGeneration.world.worldGrid.transform);
        }
#if FULLGAME
        if (Net.IsClient) ApplyLifepodPump(instantiatedObject);
#endif
        // client prefab brings the crate's baked loot. the host sends those items on their own.
        if (!Net.IsServer)
            FixContainerBroke.Strip(instantiatedObject, true);

        return instantiatedObject;
    }






    protected override void RegisterRPC(ref RPCRegistrator r) {
        base.RegisterRPC(ref r);

        r.BindOnChange(this, ref _position, (e) => { NotePositionSync(); }, BindOnChangeFlags.ExecuteOnSync);
        r.BindOnChange(this, ref _rotation, (e) => { NotePoseSync(); }, BindOnChangeFlags.ExecuteOnSync);
        r.BindOnChange(this, ref _scale, (e) => { OnTransformUpdate(); }, BindOnChangeFlags.ExecuteOnSync);
#if FULLGAME
        r.BindOnChange(this, ref lifepodPump, _ => {
            if (Net.IsClient && go != null) ApplyLifepodPump(go);
        }, BindOnChangeFlags.ExecuteOnSync);
#endif
    }

    private void OnTransformUpdate() {
        
    }


    // go was cleared but the tracker is still on the fruit in the slot.
    internal void RebindMesh() {
        if (go != null || HasLostObject)
            return;
        if (tracker != null && tracker.gameObject != null && ReferenceEquals(tracker.syncInfo, this)) {
            go = tracker.gameObject;
            NetObjectRegistry.SyncRegistry[go] = this;
            return;
        }
        foreach (KeyValuePair<GameObject, SyncInfo> pair in NetObjectRegistry.SyncRegistry) {
            if (!ReferenceEquals(pair.Value, this) || pair.Key == null)
                continue;
            go = pair.Key;
            if (tracker == null && go.TryGetComponent(out SyncInfoGameObjectTracker found))
                tracker = found;
            return;
        }
    }

    internal void RetireClientItemReplica() {
        if (!Net.IsClient) return;
        clientItemRetired = true;
        RemoveClientItemReplica();
    }

    void RemoveClientItemReplica() {
        if (!Net.IsClient || go == null) return;
        GameObject replica = go;
        if (replica.TryGetComponent(out Wearable wearable)) wearable.ClearSprites();
        if (replica.TryGetComponent(out SyncInfoGameObjectTracker attached) && ReferenceEquals(attached.syncInfo, this))
            attached.syncInfo = null;
        if (NetObjectRegistry.SyncRegistry.TryGetValue(replica, out var mapped) && ReferenceEquals(mapped, this))
            NetObjectRegistry.SyncRegistry.Remove(replica);
        go = null;
        tracker = null;
#if FULLGAME
        if (EndingLabObjects.SceneCritical(replica)) return;
#endif
        replica.SetActive(false);
        GameObject.Destroy(replica);
    }

    internal void MarkObjectLost() {
        go = null;
        tracker = null;
        container_netId.Value = default;
        container_ver.Value = 0;
        container_data1.Value = MissingObject;
    }

    internal Item ResolveServerItem() {
        if (go == null && !IsDestroyed) RebindMesh();
        return item;
    }

    void DestroyTrackedGameObject() {
        // a null go used to return here. the closed fruit stayed in the slot, and the
        // container byte never got applied because Update takes the same null path.
        if (go == null && objectWasSpawned)
            RebindMesh();
        GameObject mesh = go;
        go = null;
        tracker = null;
        if (mesh == null)
            return;

        // An old entity can be destroyed after a replacement bound the mesh.
        if (NetObjectRegistry.SyncRegistry.TryGetValue(mesh, out var mapped) && !ReferenceEquals(mapped, this))
            return;
        if (mesh.TryGetComponent(out SyncInfoGameObjectTracker onGo)) {
            if (onGo.syncInfo != null && !ReferenceEquals(onGo.syncInfo, this))
                return;
            onGo.syncInfo = null;
        }
        NetObjectRegistry.SyncRegistry.Remove(mesh);
#if FULLGAME
        if (Net.IsClient && EndingLabObjects.SceneCritical(mesh)) return;
#endif

        // Destruction owns cleanup only. Applying the last packet here could
        // reparent items or recreate FreshItemDrop during LES teardown.
        try {
            if (Net.IsRunning && Util.IsWorldGenerated() &&
                (IsServer ? ServerManager == Net.ServerEntityManager : ClientManager == Net.ClientEntityManager) &&
                mesh.TryGetComponent(out Item boom) && boom != null && boom.id == "gravbag")
                GravBagBoom.Play(boom, Mathf.Min(boom.condition, condition.Value));
        } finally {
            GameObject.Destroy(mesh);
        }
    }

    protected override void OnDestroy() {
        // a reused id already belongs to the new entity. removing it here wiped the live trader on rejoin.
        if (NetObjectRegistry.NetIdToSyncInfoDict.TryGetValue(Id, out SyncInfo listed) && ReferenceEquals(listed, this)) {
            NetObjectRegistry.NetIdToSyncInfoDict.Remove(Id);
        }
        DestroyTrackedGameObject();
    }

    // scene might not be up yet. wait a bit, then try the mesh again. stops once go is set, and dies with the entity.
    const float NullGoRetryDelay = 0.4f;
    float nullGoRetryAt;

    const float SpentSpike = -1f;
    float spikeAttackExpiresAt;
    bool spikeAttackReceived;
    bool spikeAttackPlayed;

    internal void PublishSpikeAttack() {
        // The first snapshot can contain the collision that created this entity.
        // Keep the attack tick alongside the persistent spent bit for that case.
        spikeAttackExpiresAt = Time.unscaledTime + TrapClaim.SpikeWindow;
        specialdata2.Value = ServerManager.Tick + 1;
        specialdata1.Value = 1;
    }

    internal void ReceiveSpikeAttack() {
        if (!IsClient || ClientManager != Net.ClientEntityManager || ItemUnavailable || spikeAttackPlayed)
            return;
        spikeAttackReceived = true;
        if (go != null && go.TryGetComponent<SpikeStabberScript>(out var spike))
            ApplySpikeAttack(spike, initial: false);
    }

    void ApplySpikeAttack(SpikeStabberScript spike, bool initial) {
        bool reliable = spikeAttackReceived;
        spikeAttackReceived = false;
        bool live = !spikeAttackPlayed && (reliable || HasLiveSpikeAttack(initial)) && SpikeSpentPose.PlayAttack(spike);
        spikeAttackPlayed |= live;
        if (!live && !spike.activated)
            SpikeSpentPose.Restore(spike);
        log.l($"[spike] guest spent id={syncId} version={Version} instance={spike.GetInstanceID()} pos={spike.transform.position} state={specialdata1.Value} initial={initial} live={live} reliable={reliable}");
    }

    bool HasLiveSpikeAttack(bool initial) {
        float attack = specialdata2.Value;
        if (attack == 0f)
            return !initial; // Old hosts only published the spent bit.
        if (attack == SpentSpike)
            return false;
        int age = LiteEntitySystem.Utils.SequenceDiff(ClientManager.ServerTick, (ushort)(attack - 1));
        return age >= 0 && age < TrapClaim.SpikeWindow * Net.ServerEntitySendRate;
    }

    void RetryNullObject() {
        float now = Time.unscaledTime;
        if (now < nullGoRetryAt)
            return;
        nullGoRetryAt = now + NullGoRetryDelay;
        CreateObject();
    }

    protected override void Update() {
        base.Update();

        try {
            if (IsServer) {
                if (spikeAttackExpiresAt != 0 && Time.unscaledTime >= spikeAttackExpiresAt) {
                    spikeAttackExpiresAt = 0;
                    specialdata2.Value = SpentSpike;
                }
                // Lifetime changes must leave the server even when a settled
                // rigidbody/disabled tracker is no longer writing snapshots.
                if (freshitemdrop.Value && go != null) {
                    EnsureParts();
                    WriteFreshDrop();
                }
                //if (tracker != null) {
                //    WriteObjectIntoPacket();
                //}
            } else if (IsClient) {
                if (ItemUnavailable) {
                    EndThrowPrediction("unavailable");
                    RemoveClientItemReplica();
                    return;
                }
#if FULLGAME
                if (OptimizerMain.SyncInfoParkEnabled?.Value == true && SyncInfoPark.SkipUpdate(this))
                    return;
#endif
                // a null mesh is not finished. the ignore window used to skip the only retry, so this one ignores that gate.
                // a few hundred ms, not every tick. once go is set we stop.
                if (go == null && tracker != null)
                    RebindMesh();
                if (go == null) {
                    RetryNullObject();
                }
                if (go != null && CheckIgnore()) {
                    if (CreateObject()) {
                        if (!tracker.isVisible) {
                            updateTimer++;
                            if (updateTimer < 10) {
                                return;
                            }
                        }
                        ApplyPacketToObject();
#if FULLGAME
                        if (OptimizerMain.SyncInfoParkEnabled?.Value == true)
                            SyncInfoPark.AfterApply(this);
#endif
                    }
                }
            }
        } catch (Exception e) {
            log.error($"SyncInfo.Update {this} - {e.ToString()}");
        }
    }

    int updateTimer = 0;
    protected override void VisualUpdate() {
        
    }
    // Called from trackers, so it means that the object exists 
    internal void ClientFixedUpdate() {
         UpdateTransform();
    }

    internal void StoreOffline() {
        container_netId.Value = default;
        container_ver.Value = 0;
        container_data1.Value = ItemSync.OfflineStored;
    }

    float loosePublishUntil;
    internal bool HasRecentLooseTransition => container_data1.Value == 0 && Time.unscaledTime < loosePublishUntil;

    internal void WriteContainerInfo() {
        if (Net.IsServer && NetObjectRegistry.IsSaveStateItem(go)) {
            StoreOffline();
            return;
        }
        // q writes the container once, after both hands land.
        // a lifted ingredient keeps its old byte. writing 0 here lands on the id after it is reused for the result.
        if (CraftCommit.Silenced(this))
            return;
        if (ItemSync.SuppressContainerWrite > 0) {
            if (ItemSync.ParentTestSwap)
                ItemSync.ParentTest("swap block write " + ItemSync.ParentTestItem(item));
            return;
        }
        Item liveItem = item;
        if (liveItem == null)
            return;
        if (FixContainerInfo.ParentLinkMissing(liveItem)) {
            FixContainerInfo.ParentHolds++;
            return;
        }
        var ici = ItemSync.ItemGetContainerInfo(liveItem);
        if (ici.has_container && (ici.knetid.id == 0 ||
            (ici.container_si != null && (ici.container_si.ItemUnavailable || ici.container_si.IsRemoved)))) {
            FixContainerInfo.ParentHolds++;
            return;
        }
        container_netId.Value = ici.knetid;
        container_ver.Value = ici.knetid.id == 0 ? (byte)0 : ici.containerVer;
        if (Net.IsServer && container_data1.Value != 0 && ici.containerExtraData1 == 0) {
            loosePublishUntil = Time.unscaledTime + 1f;
            if (log.verbose) log.l($"[drop] host released sync={syncId}:{Version} from={container_data1.Value} tick={Net.ServerTick} pos={liveItem.transform.position}");
        }
        container_data1.Value = ici.containerExtraData1;
        if (Net.IsServer)
            HeldSeat.KeepSlot(this);
    }

    // item, rigidbody, and building, plus the optional bits this write already reads.
    // the count moves when a component is added or removed. a destroyed one fails the null check, so the next pass looks again.
    private int _partGo;
    private int _partCount = -1;
    private bool _itemLive;
    private bool _rbLive;
    private bool _buildLive;
    private bool _gunLive;
    private bool _ammoLive;
    private bool _waterLive;
    private bool _nondescLive;
    private bool _customLive;
    private bool _plushLive;
    private bool _freshLive;
    private bool _boughtLive;
    private bool _lockLive;
    private Item _item;
    private Rigidbody2D _rb;
    private BuildingEntity _build;
    private GunScript _gun;
    private AmmoScript _ammo;
    private WaterContainerItem _water;
    private NonDescriptCan _nondesc;
    private CustomItemBehaviour _custom;
    private PlushScript _plush;
    private FreshItemDrop _fresh;
    private int _clientFreshMesh;
    private bool _clientFreshAttempted;
    private byte _clientFreshTenths;
    private BoughtItem _bought;
    private ItemLock _lock;
    private Transform _linkParent;
    private int _linkCount = -2;
    private Container _linkBox;
    private InventorySlot _linkSlot;
    private Limb _linkLimb;

    private void ClearParts() {
        _partGo = 0;
        _partCount = -1;
        _itemLive = false;
        _rbLive = false;
        _buildLive = false;
        _gunLive = false;
        _ammoLive = false;
        _waterLive = false;
        _nondescLive = false;
        _customLive = false;
        _plushLive = false;
        _freshLive = false;
        _boughtLive = false;
        _lockLive = false;
        _item = null;
        _rb = null;
        _build = null;
        _gun = null;
        _ammo = null;
        _water = null;
        _custom = null;
        _plush = null;
        _fresh = null;
        _bought = null;
        _lock = null;
    }

    private void EnsureParts() {
        if (go == null) {
            ClearParts();
            return;
        }
        int id = go.GetInstanceID();
        int count = go.GetComponentCount();
        bool destroyed = (_itemLive && _item == null)
            || (_rbLive && _rb == null)
            || (_buildLive && _build == null)
            || (_gunLive && _gun == null)
            || (_ammoLive && _ammo == null)
            || (_waterLive && _water == null)
            || (_nondescLive && _nondesc == null)
            || (_customLive && _custom == null)
            || (_plushLive && _plush == null)
            || (_freshLive && _fresh == null)
            || (_boughtLive && _bought == null)
            || (_lockLive && _lock == null);
        if (id == _partGo && count == _partCount && !destroyed) {
            return;
        }
        _partGo = id;
        _partCount = count;
        _itemLive = go.TryGetComponent(out _item);
        _rbLive = go.TryGetComponent(out _rb);
        _buildLive = go.TryGetComponent(out _build);
        _gunLive = go.TryGetComponent(out _gun);
        _ammoLive = go.TryGetComponent(out _ammo);
        _waterLive = go.TryGetComponent(out _water);
        _nondescLive = go.TryGetComponent(out _nondesc);
        _customLive = go.TryGetComponent(out _custom);
        _plushLive = go.TryGetComponent(out _plush);
        _freshLive = go.TryGetComponent(out _fresh);
        _boughtLive = go.TryGetComponent(out _bought);
        if (_rb != null) {
            _lockLive = _rb.TryGetComponent(out _lock);
        } else {
            _lockLive = false;
            _lock = null;
        }
    }

    internal bool TryCachedRigidbody(out Rigidbody2D rb) {
        if (go == null) {
            rb = null;
            return false;
        }
        EnsureParts();
        rb = _rb;
        return _rbLive && rb != null;
    }

    private void LinkParent(Transform parent) {
        int count = parent == null ? -1 : parent.gameObject.GetComponentCount();
        if (parent == _linkParent && count == _linkCount) {
            return;
        }
        _linkParent = parent;
        _linkCount = count;
        _linkBox = null;
        _linkSlot = null;
        _linkLimb = null;
        if (parent == null) {
            return;
        }
        parent.TryGetComponent(out _linkBox);
        parent.TryGetComponent(out _linkSlot);
        parent.TryGetComponent(out _linkLimb);
    }

    // true when WriteObjectIntoPacket would change a field an inactive bag row sends, or the parent is still unregistered.
    internal bool InactiveChanged() {
        if (go == null) {
            return false;
        }
        EnsureParts();
        if (!_itemLive || _item == null) {
            return true;
        }
        Item item = _item;
        if (item.condition < 0f) {
            item.condition = 0f;
        }
        if (condition.Value != item.condition) {
            return true;
        }
        if (favourited.Value != item.favourited
#if FULLGAME
            || itemSwatch.Value != item.colorSwatch || itemLabel.Value != (item.label ?? "")
#endif
        ) {
            return true;
        }
        byte wet = (byte)(Mathf.Clamp(Time.time - item.wetTime, 0f, 125f) / 125f * 255f);
        if (compressedwetTime.Value != wet) {
            return true;
        }
        if (ContainerDirty(item)) {
            return true;
        }
        bool fresh = FreshDropIsLive;
        byte remaining = fresh ? (byte)Mathf.Clamp(Mathf.CeilToInt(_fresh.timeLeft * 10f), 1, 100) : (byte)0;
        if (freshitemdrop.Value != fresh || freshDropTenths.Value != remaining) {
            return true;
        }
        if (_boughtLive && _bought != null) {
            byte bought = (byte)(Mathf.Clamp(_bought.time, 0f, 300f) * 0.85f);
            if (compressedboughtitemtime.Value != bought) {
                return true;
            }
        } else if (compressedboughtitemtime.Value != 0) {
            return true;
        }
        if (_customLive && _custom != null && ItemSync.CustomItemBehaviourStateCanBeJustByte(item)) {
            if (specialdata1.Value != (byte)_custom.state) {
                return true;
            }
            if (_custom.data != null && _custom.data.Length > 0 && _custom.data[0] is float data0 && specialdata2.Value != data0) {
                return true;
            }
        } else if (_plushLive && _plush != null && _plush.index >= 0) {
            if (specialdata1.Value != (byte)_plush.index) {
                return true;
            }
        }
        if (item.battery != null && item.battery.hasBattery) {
            CurrentBattery parsed;
            if (!Enum.TryParse(item.battery.batteryType, out parsed)) {
                return true;
            }
            if (current_battery.Value != (byte)parsed) {
                return true;
            }
        } else if (current_battery.Value != 0) {
            return true;
        }
        if (_gunLive && _gun != null) {
            if (gun_racked.Value != _gun.racked || gun_safe.Value != _gun.safe || gun_hasMag.Value != _gun.hasMag) {
                return true;
            }
            bool chamber = _gun.roundInChamber != RoundInChamber.None;
            bool casing = _gun.roundInChamber == RoundInChamber.Casing;
            if (gun_roundInChamber.Value != chamber || gun_roundInChamber_is_casing.Value != casing) {
                return true;
            }
            if (rounds.Value != (byte)_gun.roundsInMag) {
                return true;
            }
        } else if (_ammoLive && _ammo != null) {
            if (rounds.Value != (byte)_ammo.rounds) {
                return true;
            }
        }
        if (LiquidDirty()) {
            return true;
        }
        bool hasRb = _rbLive && _rb != null;
        bool onBody = go.transform.parent != null && go.transform.parent.GetComponentInParent<Body>() != null;
        if (PoseDirty(onBody, hasRb, _rb)) {
            return true;
        }
        return false;
    }

    private bool ContainerDirty(Item item) {
        if (CraftCommit.Silenced(this) || ItemSync.SuppressContainerWrite > 0) {
            return false;
        }
        if (FixContainerInfo.ParentLinkMissing(item)) {
            return false;
        }
        Transform parent = item.transform.parent;
        LinkParent(parent);
        if (parent == null) {
            return container_data1.Value != 0 || container_netId.Value.id != 0 || container_ver.Value != 0;
        }
        if (item.Stats != null && item.Stats.wearable && _linkLimb != null && _linkLimb.body != null && _linkLimb.body.TryGetNetBody(out NetBody worn) && worn.syncBody != null) {
            byte ver = ContainerLink.VersionOf(worn);
            return container_data1.Value != 100 || container_netId.Value.id != worn.netId.id || container_ver.Value != ver;
        }
        if (_linkSlot != null && _linkSlot.body != null && _linkSlot.body.TryGetNetBody(out NetBody owner) && owner.syncBody != null) {
            byte data = (byte)(200 + _linkSlot.slot);
            byte ver = ContainerLink.VersionOf(owner);
            return container_data1.Value != data || container_netId.Value.id != owner.netId.id || container_ver.Value != ver;
        }
        if (_linkBox != null) {
            if (!NetObjectRegistry.TryGetSyncInfo(parent.gameObject, out SyncInfo bag) || bag is null) {
                return true;
            }
            ushort id = bag.syncId.id;
            byte ver = id == 0 ? (byte)0 : bag.Version;
            return container_data1.Value != 1 || container_netId.Value.id != id || container_ver.Value != ver;
        }
        return container_data1.Value != 0 || container_netId.Value.id != 0 || container_ver.Value != 0;
    }

    private bool LiquidDirty() {
        if (!_waterLive || _water == null) {
            return false;
        }
        LiquidSanitize.Clean(_water, "LiquidDirty");
        var stack = _water.stack;
        var reg = Item_SetupItems_Listener.LiquidIdRegistry;
        if (reg == null) {
            return true;
        }
        for (int i = 0; i < _liquidStack.Count; i++) {
            byte id = _liquidStack[i].LiquidId;
            if (!LastLiquidMl(stack, reg, id, out float ml) || ml != _liquidStack[i].LiquidMl) {
                return true;
            }
        }
        for (int i = 0; i < stack.Count; i++) {
            string key = stack[i].liquidId;
            if (reg.TryGetValue(key, out byte id) && !LiquidListed(id)) {
                return true;
            }
        }
        return false;
    }

    private bool PoseDirty(bool onBody, bool hasRb, Rigidbody2D rb) {
        if (!onBody && (!hasRb || rb == null || rb.transform.parent == null || rb.simulated)) {
            Vector2_4byte_512 pos = go.transform.position;
            if (pos != _position.Value) {
                return true;
            }
            FloatAngle rot = go.transform.rotation.eulerAngles.z;
            rot.Normalize();
            // WriteObjectIntoPacket rounds to whole degrees. Compare the value
            // that will actually be written, or every sub-degree sample is dirty.
            rot.Degrees = Mathf.Round(rot.Degrees);
            if (!rot.Equals(_rotation.Value)) {
                return true;
            }
            Vector2 scale = go.transform.localScale;
            scale.x = Mathf.Round(scale.x * 100f) * 0.01f;
            scale.y = Mathf.Round(scale.y * 100f) * 0.01f;
            Vector2 sent = _scale.Value;
            if (scale.x != sent.x || scale.y != sent.y) {
                return true;
            }
        }
        if (hasRb && rb != null && !onBody) {
            Vector2_4byte_200 vel = rb.velocity;
            if (vel != _velocity.Value) {
                return true;
            }
            short ang = (short)Mathf.Clamp(rb.angularVelocity * angvel_to_short, short.MinValue, short.MaxValue);
            if (angvel_quantized.Value != ang) {
                return true;
            }
            bool dyn = rb.bodyType == RigidbodyType2D.Dynamic;
            if (rb_dynamic.Value != dyn) {
                return true;
            }
            bool locked = _lockLive && _lock != null;
            if (itemLock.Value != locked) {
                return true;
            }
        }
        return false;
    }

#if FULLGAME
    GameObject pumpStateRoot;
    byte pumpStateApplied;

    void ApplyLifepodPump(GameObject root) {
        byte state = lifepodPump.Value;
        if (state == LifepodPumpSync.Unspecified || (pumpStateRoot == root && pumpStateApplied == state)) return;
        pumpStateRoot = root;
        pumpStateApplied = state;
        LifepodPumpSync.Apply(root, state == LifepodPumpSync.Present);
    }
#endif

    internal void WriteObjectIntoPacket() {
        EnsureParts();
#if FULLGAME
        checkpointKey.Value = go != null ? (go.GetComponent<WorldSnapshotRestored>()?.networkKey ?? 0) : 0;
        if (_buildLive && _build != null && _build.id != null &&
            _build.id.StartsWith(BuildingEntity_Start_MultiplayerPatch.identified_bg_prefix, StringComparison.Ordinal) &&
            _build.id.IndexOf("Lifepod", StringComparison.OrdinalIgnoreCase) >= 0)
            lifepodPump.Value = LifepodPumpSync.HasPump(go) ? LifepodPumpSync.Present : LifepodPumpSync.Absent;
#endif
        FixSyringeHold.Begin(this, out var syringe);

        {
            bool has_rb = _rbLive && _rb != null;
            Rigidbody2D rb = _rb;
            // a slot or a limb already moves with the body. writing the world pose
            // makes other machines drag a loose copy along behind the player.
            bool onBody = go.transform.parent != null && go.transform.parent.GetComponentInParent<Body>() != null;

            if (!onBody && (!has_rb || rb.transform.parent == null || rb.simulated)) { // dont change those cuz item is probably in container now
                //if (has_rb) {
                //    _position.Value = rb.position;
                //    _rotation.Value = rb.rotation;
                //} else 
                {
                    _position.Value = (Vector2)go.transform.position;

                    FloatAngle newRot = go.transform.rotation.eulerAngles.z;
                    newRot.Normalize();
                    newRot.Degrees = Mathf.Round(newRot.Degrees);
                    _rotation.Value = newRot;
                }

                Vector2 scale = go.transform.localScale;
                scale.x = Mathf.Round(scale.x * 100f) * 0.01f;
                scale.y = Mathf.Round(scale.y * 100f) * 0.01f;
                _scale.Value = scale;
            }

            if (has_rb && !onBody) {
                _velocity.Value = rb.velocity;
                angvel = rb.angularVelocity;
                rb_dynamic.Value = rb.bodyType == RigidbodyType2D.Dynamic;

                itemLock.Value = _lockLive && _lock != null;
            }
        }

        if (_itemLive && _item != null) {
            Item item = _item;
            // stock use lambdas subtract past 0 (dressing roll, mushtail, suture). buildings keep negative health.
            if (item.condition < 0f)
                item.condition = 0f;
            condition.Value = SyncQuant.Condition(item.condition);
            favourited.Value = item.favourited;
#if FULLGAME
            itemSwatch.Value = (byte)item.colorSwatch;
            itemLabel.Value = item.label ?? "";
#endif

            wetTime = Time.time - item.wetTime;

            WriteContainerInfo();

            {
                WriteFreshDrop();
            }

            if (_boughtLive && _bought != null) {
                boughtitemtime = _bought.time;
            } else {
                compressedboughtitemtime.Value = 0;
            }

            if (_customLive && _custom != null && ItemSync.CustomItemBehaviourStateCanBeJustByte(item)) {
                specialdata1.Value = (byte)_custom.state;
                if (_custom.data != null && _custom.data.Length > 0 && _custom.data[0] is float f) {
                    specialdata2.Value = f;
                }
            } else if (_plushLive && _plush != null && _plush.index >= 0) {
                specialdata1.Value = (byte)_plush.index;
            }  


            if (item.battery != null && item.battery.hasBattery) {
                CurrentBattery aaaa;
                if (!Enum.TryParse(item.battery.batteryType, out aaaa)) {
                    Plugin.log.LogError($"Unknown battery type: {item.battery.batteryType} ");
                }
                current_battery.Value = (byte)aaaa;
            } else {
                current_battery.Value = 0;
            }


            if (_gunLive && _gun != null) {
                gun_racked.Value = _gun.racked;
                gun_safe.Value = _gun.safe;
                gun_hasMag.Value = _gun.hasMag;
                gun_roundInChamber.Value = _gun.roundInChamber != RoundInChamber.None;
                gun_roundInChamber_is_casing.Value = _gun.roundInChamber == RoundInChamber.Casing;
                rounds.Value = (byte)_gun.roundsInMag;
            } else if (_ammoLive && _ammo != null) {
                rounds.Value = (byte)_ammo.rounds;
            }


            {
                if (_waterLive && _water != null)
                    SyncLiquidStack(_water);
            }


            {
                if (_nondescLive && _nondesc != null) {
                    nondesc_water.Value = _nondesc.waterValue;
                    nondesc_fat.Value = _nondesc.fatValue;
                    nondesc_food.Value = _nondesc.foodValue;
                    nondesc_happiness.Value = _nondesc.happinessValue;
                    nondesc_sickness.Value = _nondesc.sicknessValue;
                    SyncNonDesc(_nondesc);
                }
            }

        } else if (_buildLive && _build != null) {
            BuildingEntity b = _build;
            condition.Value = SyncQuant.Building(ref _conditionPeak, b.GetHealth());

            if (b.TryGetComponent(out TrackerBuildingEntityBackgroundified tr)) {
                building_backgroundified.Value = tr.is_backgroundified;
            }

            if (b.TryGetComponent(out CorpseScript corpse)) {
                specialdata1.Value = corpse.GetOrAddComponent<CorpseScriptMultiplayerRewrite>().corpseSpriteIndex;
            } else if (b.TryGetComponent(out StalactiteDropper drop)) {
                specialdata1.Value = (byte)StalactiteMultiplayer.ReadRelease(drop);
            } else if (b.TryGetComponent(out SpikeStabberScript spike)) {
                specialdata1.Value = spike.activated.ToByte();
                if (spike.activated && specialdata2.Value == 0f)
                    specialdata2.Value = SpentSpike;
            } else if (b.TryGetComponent(out BearTrap bear)) {
                specialdata1.Value = bear.activated.ToByte();
            } else if (b.TryGetComponent(out JumpPadScript pad)) {
                specialdata1.Value = (byte)Mathf.Clamp(Mathf.CeilToInt(pad.cooldown), 0, 255);
            } else if (b.TryGetComponent(out CoilScript coil)) {
                specialdata1.Value = (byte)Mathf.Clamp(Mathf.CeilToInt(coil.cooldown), 0, 255);
            } else if (b.TryGetComponent(out GunmineScript gun)) {
                specialdata1.Value = (byte)Mathf.Clamp(Mathf.CeilToInt(gun.cooldown), 0, 255);
            } else if (b.TryGetComponent(out DrillPod_Update_MultiplayerPatch.DrillPodMultiplayerRewrite drel)) {
                specialdata1.Value = drel.working.ToByte();
            } else if (go.TryGetComponent(out SpiderHandler spider)) {
                spider_target.Value = spider.target;
                spider_biteCooldown.Value = spider.biteCooldown;
                spider_stunTime.Value = spider.stunTime;
            } else if (go.TryGetComponent(out GrabberPlant grabber)) {
                // tip and the bone scale, only while a player is in this chunk. the next write after they walk in carries the host tip.
                if (GrabberPlant_Update_MultiplayerPatch.Live(go.transform.position)) {
                    GrabberPlant_Update_MultiplayerPatch.WriteTip(grabber, this);
                    GrabberPlant_Update_MultiplayerPatch.WriteScale(grabber, this);
                }
            } else if (go.TryGetComponent(out TraderScript trader)) {
                trader_desiredpos.Value = trader.desiredPos;
            } else if (b.TryGetComponent(out TrackerSoundCannon cannon)) {
                // spent flag plus the barrel angle it froze on. late join reads the same fields.
                specialdata1.Value = cannon.spent.ToByte();
                if (cannon.spent)
                    specialdata2.Value = cannon.endAngle;
#if FULLGAME
            } else if (b.TryGetComponent(out PistonScript piston)) {
                specialdata1.Value = piston.up.ToByte();
            } else if (b.TryGetComponent(out LaserDroneScript drone)) {
                specialdata1.Value = drone.open.ToByte();
                specialdata2.Value = TrapClaim.CryoState(drone, b);
#endif
            } else if (b.TryGetComponent(out FanTrap fan)) {
                FanTrap_OnWillRenderObject_HostSim_MultiplayerPatch.Write(fan, this);
            } else  {
                if (go.transform.childCount == 1 && go.transform.GetChild(0) is var e && e != null && e.TryGetComponent(out GeyserScript geyser)) {
                    specialdata1.Value = geyser.liquidType;
                }
            }
        }

        FixSyringeHold.End(this, syringe);
    }

    // a water stack is a few liquids. the old dictionaries, Except, and Intersect were discarded every packet.
    // remove then add is what marks the synclist. writing the millilitres in place would not.
    private void SyncLiquidStack(WaterContainerItem wci) {
        LiquidSanitize.Clean(wci, "SyncLiquidStack");
        var stack = wci.stack;
        var reg = Item_SetupItems_Listener.LiquidIdRegistry;
        if (reg == null)
            return;
        for (int i = _liquidStack.Count - 1; i >= 0; i--) {
            byte id = _liquidStack[i].LiquidId;
            if (!LastLiquidMl(stack, reg, id, out float ml) || (ml != _liquidStack[i].LiquidMl)) {
                _liquidStack.RemoveAt(i);
            }
        }
        for (int i = stack.Count - 1; i >= 0; i--) {
            if (!reg.TryGetValue(stack[i].liquidId, out byte id))
                continue;
            if (LiquidListed(id))
                continue;
            _liquidStack.Add(new LiquidStackPart {
                LiquidId = id,
                LiquidMl = stack[i].amount
            });
        }
    }

    private void SyncNonDesc(NonDescriptCan can) {
        LiquidSanitize.Clean(can);
        var ids = can.liquidIds;
        var weights = can.liquidWeights;
        var reg = Item_SetupItems_Listener.LiquidIdRegistry;

        nondesc_liquids.Clear();

        if (ids == null || weights == null || reg == null)
            return;
        for (int i = 0; i < ids.Count; i++) {
            if (!reg.TryGetValue(ids[i], out byte id))
                continue;
            nondesc_liquids.Add(new LiquidStackPart {
                LiquidId = id,
                LiquidMl = weights[i]
            });
        }
    }

    private void UpdateNonDesc(NonDescriptCan can) {
        if (Item_SetupItems_Listener.LiquidNetIdToId == null)
            return;
        can.liquidIds ??= new List<string>();
        can.liquidWeights ??= new List<float>();
        can.liquidIds.Clear();
        can.liquidWeights.Clear();

        for (int i = 0; i < nondesc_liquids.Count; i++) {
            var liquid = nondesc_liquids[i];
            if (!LiquidSanitize.TryDecode(liquid.LiquidId, liquid.LiquidMl, out string id))
                continue;
            can.liquidIds.Add(id);
            can.liquidWeights.Add(liquid.LiquidMl);
        }
    }

    // the dictionary kept the last row when one liquid was listed twice.
    private static bool LastLiquidMl(System.Collections.Generic.IList<LiquidStack> stack, System.Collections.Generic.Dictionary<string, byte> reg, byte id, out float ml) {
        ml = 0f;
        if (stack == null || reg == null)
            return false;
        for (int i = stack.Count - 1; i >= 0; i--) {
            var entry = stack[i];
            if (entry == null || string.IsNullOrEmpty(entry.liquidId) || !LiquidSanitize.IsValidAmount(entry.amount)
                || !reg.TryGetValue(entry.liquidId, out byte stackId) || stackId != id) {
                continue;
            }
            ml = entry.amount;
            return true;
        }
        return false;
    }

    bool LiquidListed(byte id) {
        for (int i = 0; i < _liquidStack.Count; i++) {
            if (_liquidStack[i].LiquidId == id)
                return true;
        }
        return false;
    }


    void ApplyPacketToObject(bool initial = false) {
        updateTimer = 0;

        if (go.TryGetComponent(out Item item)) {
            UpdateItem(item);
            if (go != null) UpdateLiquids();
        } else if (go.TryGetComponent(out BuildingEntity b)) {
            UpdateBuilding(b, initial);
        }

    }

    void UpdateLiquids() {
        if (go.TryGetComponent(out WaterContainerItem wci)) {
            LiquidSanitize.Clean(wci, "UpdateLiquids");
            if (Item_SetupItems_Listener.LiquidNetIdToId == null)
                return;
            CraftCommit.ClearSeenLiquids();
            for (int n = 0; n < _liquidStack.Count; n++) {
                var liquid = _liquidStack[n];
                if (LiquidSanitize.TryDecode(liquid.LiquidId, liquid.LiquidMl, out _))
                    CraftCommit.SeeLiquid(liquid.LiquidId, LiquidStackPart.Pack(liquid.LiquidMl));
            }
            if (CraftCommit.SkipSeenLiquids(syncId))
                return;
            LiquidSanitize.ClearMapped(wci);
            for (int i = 0; i < _liquidStack.Count; i++) {
                var liquid = _liquidStack[i];

                if (LiquidSanitize.TryDecode(liquid.LiquidId, liquid.LiquidMl, out string liquidId))
                    wci.stack.Add(new LiquidStack(liquidId, liquid.LiquidMl));
            }
        }
    }

    void UpdateTransform() {
        if (ThrowPredictionActive())
            return;
        byte data = container_data1.Value;
        // first sight is a spawn, not a release. a held byte clears the hold.
        bool released = data == 0 && poseSeen && posePrevData != 0;
        if (released) {
            // The held item was never given a world update. Its first loose
            // position must replace the stale pickup pose, not glide from it.
            poseReset = true;
        }
        if (data != 0) {
            poseHold = false;
            throwCorrectionUntil = 0f;
        } else if (released && !poseFresh) {
            poseHold = true;
        }
        poseSeen = true;
        posePrevData = data;
        poseFresh = false;

        if (data != 0) {
            return;
        }
        if (IsItem() && go.transform.parent != null) {
            throwCorrectionUntil = 0f;
            return;
        }
        // the round trip window. CheckIgnore clears it, and Update already owns that call.
        if (IsIgnored() || poseHold) {
            return;
        }

        ApplyTransform();
    }

    public bool shouldApplyPos;
    public bool shouldApplyAng;
    RaycastHit2D[] raycastHitBuffer = new RaycastHit2D[8];

    // true when this sample was a relocate and the pose snapped.
    bool GlidePose(out Vector2 pos, out float angle) {
        Vector2 raw = _position.Value;
        float rawAng = _rotation.Value.Degrees;
        if (Net.IsServer) {
            pos = raw;
            angle = rawAng;
            return false;
        }

        float now = Time.fixedTime;
        ushort tick = Net.ServerTick;

        if (poseReset) {
            // Snap to the authoritative loose pose. The previous _poseFrom is
            // the pickup spot and would launch the item from there.
            _poseGlide = true;
            _poseFrom = _poseTo = raw;
            _poseFromAng = _poseToAng = rawAng;
            _poseTick = tick;
            _poseStart = now;
            _poseDur = 0f;
            poseReset = false;
            pos = raw;
            angle = rawAng;
            return true;
        }

        bool moved = _poseGlide
            && ((raw - _poseTo).sqrMagnitude > 0.0001f || Mathf.Abs(Mathf.DeltaAngle(_poseToAng, rawAng)) > 0.5f);
        if (!_poseGlide) {
            _poseGlide = true;
            _poseFrom = _poseTo = raw;
            _poseFromAng = _poseToAng = rawAng;
            _poseTick = tick;
            _poseStart = now;
            _poseDur = 0f;
        } else if (moved) {
            float prevT = _poseDur > 0f ? Mathf.Clamp01((now - _poseStart) / _poseDur) : 1f;
            _poseFrom = Vector2.Lerp(_poseFrom, _poseTo, prevT);
            _poseFromAng = Mathf.LerpAngle(_poseFromAng, _poseToAng, prevT);
            _poseTo = raw;
            _poseToAng = rawAng;
            int span = LiteEntitySystem.Utils.SequenceDiff(tick, _poseTick);
            if (span < 1)
                span = 1;
            float rate = Net.ServerEntitySendRate;
            if (rate < 1f)
                rate = 1f;
            float dur = span / rate;
            // chunk rotation never goes past 12 physics steps. a slower server
            // tick is longer than that, so the glide still covers one tick.
            float cap = Time.fixedDeltaTime * 12f;
            float tickDur = 1f / rate;
            if (cap < tickDur)
                cap = tickDur;
            if (dur > cap)
                dur = cap;
            bool snap = (_poseTo - _poseFrom).sqrMagnitude > 48f * 48f;
            if (snap) {
                _poseFrom = _poseTo;
                _poseFromAng = _poseToAng;
                dur = 0f;
            }
            _poseStart = now;
            _poseDur = dur;
            _poseTick = tick;
            if (snap) {
                pos = raw;
                angle = rawAng;
                return true;
            }
        }

        float t = _poseDur > 0f ? Mathf.Clamp01((now - _poseStart) / _poseDur) : 1f;
        pos = Vector2.Lerp(_poseFrom, _poseTo, t);
        angle = Mathf.LerpAngle(_poseFromAng, _poseToAng, t);
        return false;
    }

    void ApplyTransform() {

        var trans = go.transform;
        Vector2 currentPos = trans.position;
        var currentAngle = go.transform.rotation.eulerAngles.z;
        var scale = _scale.Value;
        var isRigid = go.TryGetComponent(out Rigidbody2D rb);
        if (Net.IsClient && isRigid && specialdata1.Value != 0 && go.TryGetComponent(out StalactiteDropper drop))
            StalactiteMultiplayer.ApplyRemote(drop, rb, (StalactiteMultiplayer.ReleaseState)specialdata1.Value);

        if (scale.x != trans.localScale.x || scale.y != trans.localScale.y) {
            var newscale = new Vector3(scale.x, scale.y, trans.localScale.z);
            trans.localScale = newscale;
        }

        Vector2 pos;
        float angle;
        if (throwResumePending) {
            throwResumePending = false;
            poseReset = false;
            _poseGlide = false;
            throwCorrectionOffset = currentPos - (Vector2)_position.Value;
            throwCorrectionAngle = Mathf.DeltaAngle(_rotation.Value.Degrees, currentAngle);
            throwCorrectionUntil = Time.fixedTime + ThrowCorrectionDuration;
            LogThrow("applied world snapshot");
        }
        bool poseSnap = GlidePose(out pos, out angle);
        if (Time.fixedTime < throwCorrectionUntil) {
            float remaining = Mathf.Clamp01((throwCorrectionUntil - Time.fixedTime) / ThrowCorrectionDuration);
            pos += throwCorrectionOffset * remaining;
            angle += throwCorrectionAngle * remaining;
        }
#if FULLGAME
        if (Net.IsClient && isRigid && go.GetComponent<LaserDroneScript>() != null) {
            rb.position = pos;
            rb.rotation = angle;
            return;
        }
#endif

        // repeat 100 0 spawn_bandage
        shouldApplyPos = true;
        shouldApplyAng = true;

        var prevRelax = relaxed_combat_sync;
        if (tracker.isVisible) {
            if (isRigid) {

                {
                    var newRigidType = rb_dynamic.Value ? RigidbodyType2D.Dynamic : RigidbodyType2D.Static;
                    if (rb.bodyType != newRigidType) {
                        rb.bodyType = newRigidType;
                    }
                    if (rb_dynamic.Value) {
                        if (itemLock.Value) {
                            rb.GetOrAddComponent<ItemLock>();
                        } else { // It will get removed when parented so hopefully it's not necessary
                            //if (rb.TryGetComponent(out ItemLock itemLockComponent)) {
                            //    Item.Destroy(itemLockComponent);
                            //}
                        }
                    }
                }



                if ((IsContactDangerous()) && Util.TryGetLocalBody(out var body)) {
                    if (shouldApplyPos) {
                        var direction = KM.ClampLength(pos - currentPos, 10);

                        var hitCount = rb.Cast(direction, raycastHitBuffer, 10);

                        bool didHitLocalBody = false;
                        for (int i = 0; i < hitCount; i++) {
                            var hit = raycastHitBuffer[i];
                            var hitTrans = hit.transform;
                            if (hitTrans != null) {
                                if (Util.TryGetBodyFromObject(hitTrans.gameObject, out var hitBody) && hitBody == body) {
                                    didHitLocalBody = true;
                                    break;
                                }
                            }
                        }

                        if (didHitLocalBody) {
                            relaxed_combat_sync = true;
                        } else {
                            relaxed_combat_sync = false;
                        }
                    } else {
                        if (shouldApplyAng) {
                            if (relaxed_combat_sync) {
                                angle = (Mathf.LerpAngle(currentAngle, angle, 0.1f));
                            }
                        }
                    }
                } else {
                    //int actualHits = 0;
                    //var hitCount = rb.GetContacts(contactBuffer);
                    //for (int i = 0; i < hitCount; i++) {
                    //    var hit = contactBuffer[i];
                    //    var hitRb = hit.otherRigidbody;
                    //    if (hitRb != null) {
                    //        actualHits++;
                    //    }
                    //}
                    //if (actualHits > 1) {
                    //    shouldApplyPos = true;
                    //}
                }
            }

        }
        if (relaxed_combat_sync || prevRelax) {
            pos = Vector2.Lerp(currentPos, pos, 0.2f);
            angle = Mathf.LerpAngle(currentAngle, angle, 0.2f);
        } else if (isRigid && rb.bodyType == RigidbodyType2D.Dynamic && rb.simulated) {
            rb.velocity = _velocity.Value;
            rb.angularVelocity = angvel;
        }

        EnemyMoveProbe.NoteObject(this, pos, currentPos, poseSnap);
        HostPhysProbe.NoteClient(this, currentPos, pos, poseSnap);
        {
            if (shouldApplyPos) {
                trans.position = pos;
                shouldApplyPos = false;
            }
            if (shouldApplyAng) {
                trans.rotation = Quaternion.Euler(0, 0, angle);
                shouldApplyAng = false;
#if FULLGAME
                if (Net.IsClient && resourceId.Value is LayerBuildingStream.TurretId or LayerBuildingStream.SlimTurretId)
                    CeilingTurretHostSim.ReapplyClientAim(go);
#endif
            }
        }
    }





    void UpdateItemContainer() {
        if (go == null || item == null)
            return;
        if (ThrowPredictionActive() || MoveCommit.StaleDropSeat(this))
            return;
        // A previously loose replica can receive a carried byte before the
        // parent. Suspend physics while waiting, too; do not teleport it every
        // packet against the local physics simulation.
        if (Net.IsClient && container_data1.Value != 0 && !CarryParentReady()) {
            if (!ItemUnavailable) {
                if (item.rb != null) item.rb.simulated = false;
                FixInvSync.AfterApply(this);
            }
            return;
        }
        ItemSync.ParentTestHand(item);
        // still waiting on the move. a stale ground byte shouldnt dump it.
        if (MoveCommit.Held(syncId))
            return;
        // the move reply already sat it. this byte is from before that. leave it until the byte agrees.
        if (MoveCommit.StaleContainer(this))
            return;
        // announce is still out. do not reseat onto an older host byte. condition and pose stay in Update.
        if (ItemSync.HoldContainerReseat(this))
            return;
		// seating and unloading in here is the packet, not the player. do not tell the host we moved it.
        Item parked = null;
        MoveCommit.PushApply();
        try {
            bool run = FixInvSync.KeepHeld(this)
                && BagPlace.BeforeApply(this);
            if (container_data1.Value < 200)
                CraftCommit.FinishAside(item);
            if (run && container_data1.Value == 0) {
                // A local hand drop may still be reseated by the host's older
                // held byte. A short predicted-drop intent lets the loose byte
                // detach even when the parent is our own body.
                bool predictedDrop = MoveCommit.ConsumePredictedDrop(syncId, Version);
                // still on us. a ground byte there is the rubberband. a real drop already let go. theirs still comes off.
                // a dismembered arm is not a hold. the host drop published 0 and this copy has to let go of the machete.
                Transform parent = go.transform.parent;
                bool detach = parent != null && (!Ours(parent) || OnDismemberedLimb(parent) || predictedDrop);
                if (detach) {
                    // SafeUnloadItem writes the local hand pose back to _position.
                    // The loose byte already carries the host's first throw pose.
                    Vector2 loosePose = _position.Value;
                    FloatAngle looseRot = _rotation.Value;
                    ItemSync.DetachToWorld(item);
                    _position.Value = loosePose;
                    _rotation.Value = looseRot;
                    if (log.verbose)
                        log.l($"[drop] client detached sync={syncId}:{Version} tick={Net.ServerTick} pos={loosePose} active={item != null && item.gameObject.activeInHierarchy}");
                }
                // dropitem can leave it in their slot. sim stays off and the overlap never sees it, so ctrl and a hover miss a visible item.
                // a loose copy with the quiet already gone is the same: the rigidbody is still asleep.
                else if (item.transform.parent == null)
                    HeldSeat.Release(item);
                if (predictedDrop && log.verbose)
                    log.l($"[drop] loose snapshot sync={syncId}:{Version} detach={detach} loose={item != null && item.transform.parent == null}");
            } else if (run) {
            if (throwResumePending) {
                LogThrow("applying carried snapshot");
                throwResumePending = false;
            }
            // still loose on this machine. sit on the owner while the slot or bag parent lands.
            if (!Net.IsServer && go.transform.parent == null)
                go.transform.position = SpawnNearOwner();
            var ici = ItemSync.ItemGetContainerInfo(item);

            if (CheckIfContainerIsWrong(ici)) {
                if (container_data1.Value >= 100) { // above 100 is a body 
                    if (ContainerLink.TryBody(this, out NetBody nb)) { // move the item to that player cuz its gonna get synced eventually
                        if (container_data1.Value == 100) { // wearing
                            go.transform.position = nb.transform.position;
                            if (!item.Stats.wearable) {
                                ItemSync.SafeUnloadItem(ici);
                                nb.body.AutoPickUpItem(item);
                            } else {
                                ItemSync.Body_ForceWearWearable(nb.body, item);
                            }
                        } else {
							var slot = container_data1.Value - 200;
                            CraftCommit.ReleaseIfLeaving(item, slot);
                            bool slotOk = nb.body.slots != null && slot >= 0 && slot < nb.body.slots.Length && nb.body.slots[slot] != null;
                            bool stole = false;
                            if (slotOk && nb.body.slots[slot].limb != null && nb.body.slots[slot].limb.dismembered) {
                                HeldSeat.Detach(item);
                                slotOk = false;
                            }
                            if (slotOk && nb.body.HoldingItem(slot)) {
                                Item occupant = nb.body.slots[slot].transform.childCount > 0
                                    ? nb.body.slots[slot].transform.GetChild(0).GetComponent<Item>()
                                    : null;
                                if (occupant == item)
                                    HeldSeat.Show(item);
                                else if (occupant != null && occupant != item && CraftCommit.Yielded(item)) {
                                    // this copy was the ingredient. the result is in the slot now. do not take it back.
                                    stole = true;
                                } else if (occupant != null && occupant != item && SlotHold.Other(nb.body, slot, item)) {
                                    // this slot is already spoken for. sit in the next open one instead of dropping it.
                                    // no open slot used to leave it loose, and the retry logged that forever.
                                    int? open = SlotHold.NextOpen(nb.body);
                                    if (open.HasValue) {
                                        ItemSync.MoveToSlot(nb.body, item, open.Value);
                                        if (nb.IsBodyLocal())
                                            parked = item;
                                    } else
                                        HeldSeat.SeatBehind(nb.body, item, slot);
                                    stole = true;
                                } else if (occupant != null && occupant != item)
                                    CraftCommit.StepAside(occupant);
                            }
                            if (slotOk && !stole)
                                ItemSync.MoveToSlot(nb.body, item, slot);
                        }
                        if (nb.IsBodyLocal()) {
                            ItemSync.RecordAndApplyInvState(nb.body);
                        }
                        if (DebugHelp._DEV_VISUALISE_NET_EVENTS) DebugHelp.OnNetEvent(nb.transform.position, $"OBJSYNC: Item pickup {this} -> {nb}  data1: {container_data1}");
                    }
                } else {
                    //  move it to that container,  and if container is not found, make send a request to server of all the missing ids
                    if (ContainerLink.TryBag(this, out SyncInfo container_si) && container_si.container != null) {
                        // chest already broke. putting the rag back turns physics off.
                        if (ItemSync.BrokenBag(container_si, container_si.container))
                            ItemSync.ParentTestChest("chest skip apply", item, container_si.go);
                        else {
                            ItemSync.SafeUnloadItem(ici);
                            ItemSync.Container_ForceLoadItem(item, container_si.container);
                        }
                    } 
                }
            } else {
                //Override the position
                if (ici.has_container) {
                    _position.Value = go.transform.position;
                }
            }
            
        }
        FixInvSync.AfterApply(this);
        BagPlace.AfterApply(this);
        if (item != null && container_data1.Value >= 100)
            HeldSeat.Quiet(item);
        } finally {
            MoveCommit.PopApply();
            if (parked != null)
                MoveCommit.SubmitLive(parked);
        }
    }

    // the arm is already gone. a slot on it is not a hand anymore.
    static bool OnDismemberedLimb(Transform parent) {
        if (parent == null)
            return false;
        if (parent.TryGetComponent(out InventorySlot slot))
            return slot.limb != null && slot.limb.dismembered;
        if (parent.TryGetComponent(out Limb limb))
            return limb.dismembered;
        return false;
    }

    // slot or worn on this body. a ground byte must not peel that off.
    static bool Ours(Transform parent) {
        if (parent.TryGetComponent(out InventorySlot slot))
            return slot.body != null && slot.body.IsBodyLocal();
        if (parent.TryGetComponent(out Limb limb))
            return limb.body != null && limb.body.IsBodyLocal();
        return false;
    }

    private bool FreshDropIsLive => _freshLive && _fresh != null && _fresh.timeLeft > 0f
        && (_fresh.forceOn || _fresh.transform.parent == null);

    internal bool HasPublishedFreshDrop { get; private set; }

    private void WriteFreshDrop() {
        bool live = FreshDropIsLive;
        if (live) HasPublishedFreshDrop = true;
        freshitemdrop.Value = live;
        freshDropTenths.Value = live ? (byte)Mathf.Clamp(Mathf.CeilToInt(_fresh.timeLeft * 10f), 1, 100) : (byte)0;
    }

    internal void EndFreshDrop() {
        if (!Net.IsServer) return;
        freshitemdrop.Value = false;
        freshDropTenths.Value = 0;
    }

    private void ApplyFreshDrop(Item item) {
        int mesh = item.gameObject.GetInstanceID();
        if (_clientFreshMesh != mesh) {
            _clientFreshMesh = mesh;
            _clientFreshAttempted = false;
            _clientFreshTenths = 0;
        }
        var fresh = item.GetComponent<FreshItemDrop>();
        byte remaining = freshDropTenths.Value;
        if (!freshitemdrop.Value || remaining == 0) {
            _clientFreshAttempted = false;
            _clientFreshTenths = 0;
            if (fresh != null) UnityEngine.Object.Destroy(fresh);
            return;
        }
        // One attempt per authoritative false -> true edge (and per mesh).
        // Unity's deferred Destroy must never turn a stale true/1 into a new
        // component every frame after the native timer has expired.
        if (!_clientFreshAttempted) {
            _clientFreshAttempted = true;
            if (fresh == null) {
                fresh = item.gameObject.AddComponent<FreshItemDrop>();
                if (log.verbose) log.l($"[drop] client restored fresh drop sync={syncId} id={item.id} remaining={remaining * .1f:0.0}s");
            }
        }
        if (fresh == null) return;
        fresh.forceOn = true;
        // Repeated snapshots are not additional lifetime. Native Update keeps
        // counting down between changed bytes; a delayed byte cannot rewind it.
        if (_clientFreshTenths != remaining) {
            fresh.timeLeft = Mathf.Min(fresh.timeLeft, remaining * .1f);
            _clientFreshTenths = remaining;
        }
        if (fresh.rb == null) fresh.rb = item.GetComponent<Rigidbody2D>();
        if (fresh.rb != null) fresh.rb.gravityScale = Mathf.Clamp01(1f - fresh.timeLeft * .5f);
    }

    void UpdateItem(Item item) {
        var si = this;
        if (CraftCommit.EatDestroyed(si))
            return;
        if (item == null)
            return;
        // a negative float in the packet used to stick. 0 is empty, not a wrapped ushort.
        float cond = condition.Value;
        if (cond < 0f) {
            cond = 0f;
        }
        // the click already wrote 0. the host field stays ahead of its own sync var until that spend is written.
        // a client keeps that 0 for the use round trip. once the window ends, the host condition is applied.
        bool predictedZero = (item.Stats != null) && item.Stats.destroyAtZeroCondition && (item.condition <= 0f) && (cond > item.condition);
        bool keepZero = predictedZero && (Net.IsServer || IsIgnored());
#if FULLGAME
        keepZero |= predictedZero && CryoCore.IsSpent(item);
#endif
        if (!keepZero && !CraftCommit.BlockCondition(syncId, cond)) {
            if (predictedZero && log.verbose) {
                log.l($"[spent] sync={syncId} id={item.id} local={item.condition:0.###} host={cond:0.###}");
            }
            item.condition = cond;
        }
#if FULLGAME
        ItemSync.ApplyFavourite(item, syncId, favourited.Value, itemSwatch.Value, itemLabel.Value);
#else
        ItemSync.ApplyFavourite(item, syncId, favourited.Value);
#endif
        item.wetTime = Time.time - wetTime;

        UpdateItemContainer();
        if (item == null || go == null)
            return;

        if (Net.IsClient) {
            ApplyFreshDrop(item);
        }
        if (compressedboughtitemtime > 0) {
            var bi = item.GetOrAddComponent<BoughtItem>();
            bi.time = boughtitemtime;
        }

        {
            if (item.TryGetComponent(out CustomItemBehaviour cib) && ItemSync.CustomItemBehaviourStateCanBeJustByte(item)) {
                // the click already set this. an older off byte should not put the light out.
                if (!Body_UseItemInHand_MultiplayerPatch.StaleState(syncId, specialdata1))
                    cib.state = specialdata1;
                if (cib.data != null && cib.data.Length > 0 && cib.data[0] is float f) {
                    cib.data[0] = specialdata2;
                }
            } else if (item.TryGetComponent(out PlushScript plush)) {
                if (plush.index != specialdata1) {
                    plush.index = specialdata1;
                    j.Prefix(plush);
                    plush.GetComponent<SpriteRenderer>().sprite = plush.possibleSprites[specialdata1];
                    plush.selectedSound = plush.possibleSounds[specialdata1];
                }
            }
        }

        if (item.battery != null) { // item has battery component,  check the battery status
            DoBattery(item.battery);
        }

        {
            if (item.TryGetComponent(out GunScript gun)) {
                gun.racked = gun_racked;
                if (Net.IsClient && Util.IsBodyLocal(gun.GetComponentInParent<Body>()))
                    gun.lastRacked = gun.racked; // An authoritative correction is not an input edge for the owner.
                gun.safe = gun_safe;
                gun.hasMag = gun_hasMag;
                gun.roundInChamber = gun_roundInChamber ? (gun_roundInChamber_is_casing ? RoundInChamber.Casing : RoundInChamber.Round) : RoundInChamber.None;
                gun.roundsInMag = rounds;
            } else if (item.TryGetComponent(out AmmoScript ammo)) {
                ammo.rounds = rounds;
            }
        }

        if (item.TryGetComponent(out NonDescriptCan nondesc)) {
            nondesc.waterValue = nondesc_water;
            nondesc.fatValue = nondesc_fat;
            nondesc.foodValue = nondesc_food;
            nondesc.happinessValue = nondesc_happiness;
            nondesc.sicknessValue = nondesc_sickness;
            UpdateNonDesc(nondesc);
        }
    }

    void UpdateBuilding(BuildingEntity b, bool initial) {
        b.SetHealth(Mathf.Max(0f, condition), false);
        // death fx lives in Update, and the client skips that Update so the loot is not rolled twice.
        if (Net.IsClient && b.GetHealth() < 0.5f && !b.indestructible)
            BuildingEntity_Update_MultiplayerPatch.PlayDeathOnce(b);

        if (building_backgroundified.Value) {
            var tr = b.GetOrAddComponent<TrackerBuildingEntityBackgroundified>();
            if (!tr.is_backgroundified) {
                b.Backgroundify();
            }
            tr.is_backgroundified = building_backgroundified.Value;
        }

        if (b.TryGetComponent(out CorpseScript corpse)) {
            corpse.GetComponent<SpriteRenderer>().sprite = corpse.startSprites[specialdata1];
        } else if (b.TryGetComponent(out SpikeStabberScript spike)) {
            if (spikeAttackReceived || (specialdata1.Value != 0 && !spike.activated))
                ApplySpikeAttack(spike, initial);
        } else if (b.TryGetComponent(out BearTrap bear)) {
            if (specialdata1.Value > 0)
                TrapClaim.SpendBear(bear);
        } else if (b.TryGetComponent(out JumpPadScript pad)) {
            TrapClaim.RaiseIfIdle(pad, specialdata1.Value);
        } else if (b.TryGetComponent(out CoilScript coil)) {
            TrapClaim.RaiseIfIdle(coil, specialdata1.Value);
        } else if (b.TryGetComponent(out GunmineScript gun)) {
            TrapClaim.RaiseGun(gun, specialdata1.Value);
        } else if (b.TryGetComponent(out DrillPod_Update_MultiplayerPatch.DrillPodMultiplayerRewrite drel)) {
            if (specialdata1 == 1 && !drel.working) {
                DrillPod_OnUse_MultiplayerPatch.ForceRepairDrill(drel.drill);
            }
        } else if (go.TryGetComponent(out TraderScript trader)) {
            trader.desiredPos = trader_desiredpos.Value;
        } else if (b.TryGetComponent(out SoundCannon _)) {
            if (specialdata1.Value != 0)
                b.GetOrAddComponent<TrackerSoundCannon>().soundcannon_spent(specialdata2.Value);
#if FULLGAME
        } else if (b.TryGetComponent(out LaserDroneScript drone)) {
            TrapClaim.PrepareClientCryo(drone, b);
#endif
        } else if (b.TryGetComponent(out FanTrap fan)) {
            FanTrap_OnWillRenderObject_HostSim_MultiplayerPatch.Apply(fan, specialdata1.Value, specialdata2.Value);
        } else {
            if (go.transform.childCount == 1 && go.transform.GetChild(0) is var e && e != null && e.TryGetComponent(out GeyserScript geyser)) {
                geyser.liquidType = specialdata1.Value;
            }
        }
    }


    void DoBattery(BatteryItem battery) {
        if (current_battery == 0) {
            battery.UnloadBattery(true);
        } else {
            var batid = ((CurrentBattery)current_battery.Value).ToString();
            BatteryInfo batteryInfo = Item.GlobalItems[batid] as BatteryInfo;
            battery.batteryType = batid;
            battery.maxCharge = batteryInfo.maxCharge;
        }
    }

    // returns true if item should be put in the new container
    bool CheckIfContainerIsWrong(ItemSync.ItemsContainerInfo ici) =>
        ici.containerExtraData1 != container_data1.Value || ici.knetid != container_netId.Value ||
        ici.containerVer != container_ver.Value;


    public bool IsContactDangerous() {
        return go.TryGetComponent(out SpiderHandler _) || go.TryGetComponent(out DamagingCrate _);
    }



    #region KROK_OLD_SYNCINFO

    public string GetItemID() {
        if (go != null) {
            var itemId = SyncInfo.GetItemID(go);
            if (!String.IsNullOrEmpty(itemId)) {
                resourceId.Value = itemId;
            }
        }
        return resourceId.Value;
    }
    public static string GetItemID(GameObject go) {
#if FULLGAME
        if (go.TryGetComponent<SnapshotPrefabReference>(out var reference)) return reference.resource;
#endif
        if ( go.TryGetComponent(out Item item) ) {
            return item.id;
        }
        if ( go.TryGetComponent(out BuildingEntity b) ) {
            if (ScavMPBuildingSynchronizer.IsSpiceVine(b) && b.transform.up.y < 0f)
                return ScavMPBuildingSynchronizer.SpiceVineCeiling;
            return b.id;
        }
        return null;
    }



    public bool objectWasSpawned = false;
    public bool prev_was_ignored = false;
    public bool last_was_ignored = false;
    public ushort lastUpdateTick = 0;
    // set by a predicted use. CheckIgnore clears it once the deadline is actually past.
    private bool useIgnoreArmed;
    public knetid syncId => Id;
    public GameObject go;
    public SyncInfoGameObjectTracker tracker;

    public bool relaxed_combat_sync = false;

    public Vector2 transformPosition => go.transform.position;

    // a destroyed object still has this sync entry. getcomponent on it throws, and the move then retries forever.
    public Item item {
        get {
            if (go == null) {
                return null;
            }
            EnsureParts();
            if (_itemLive && _item != null) {
                return _item;
            }
            return null;
        }
    }
    public Container container => go.GetComponent<Container>();
    public BuildingEntity building => go.GetComponent<BuildingEntity>();
    public TraderScript trader => go.GetComponent<TraderScript>();
    public SpiderHandler spider => go.GetComponent<SpiderHandler>();
    public GunScript gun => go.GetComponent<GunScript>();
    public AmmoScript ammo => go.GetComponent<AmmoScript>();
    public WaterContainerItem liquidcontainer => go.GetComponent<WaterContainerItem>();

#if DEBUG
    public double deleted_time;
    public bool is_deleted = false;
#endif

    public bool IsItem() {
        return item != null;
    }
    public bool CanBeUsedToAmputate() {
        return IsItem() && Item_DoAmputate_MultiplayerPatch.ItemsThatCanAmputate.Contains(item.id);
    } 
    public bool IsContainer() {
        return container != null;
    }
    public bool IsBuilding() {
        return go.GetComponent<BuildingEntity>() != null;
    }
    public bool IsTrader() {
        return go.GetComponent<BuildingEntity>() && trader != null;
    }
    public bool IsGun() {
        return gun != null;
    }
    public bool IsAmmo() {
        return ammo != null;
    }
    public bool IsLiquidContainer() {
        return liquidcontainer != null;
    }
    public bool IsSpider() {
        return spider != null;
    }
    public bool IsAED() {
        return IsItem() && item.IsAED();
    }
    public bool IsManualDefibrillator() {
        return IsItem() && item.IsManualDefibrillator();
    }

    // half the ushort ring still compares as ahead. further than this is a stale tick, not a round trip.
    private const int MaxIgnoreLead = 16384;

    // one predicted use. the postfix also runs when stamina no-ops, so a repeat must not slide the deadline.
    public void ArmPredictedUse() {
        // Every predicted use needs a matching host acknowledgement. The
        // round-trip tick remains as a fallback for old or lost packets.
        AwaitServerAck();
        if (useIgnoreArmed) {
            return;
        }
        useIgnoreArmed = true;
        SetIgnoreTimeForRoundTrip();
    }

    // Client-only guard for a use request. A bounded deadline prevents a lost
    // acknowledgement from freezing the item forever.
    private int pendingAcks;
    private double pendingAckDeadline;

    public void AwaitServerAck() {
        if (!Net.IsClient) {
            return;
        }

        float rtt = ClientMain.RTT_IN_SECONDS_with_margin;
        if (rtt < 0f) {
            rtt = 0f;
        }

        double wait = 1.5 + Math.Min(rtt * 2f, 6f);
        pendingAcks++;
        double deadline = Time.realtimeSinceStartupAsDouble + wait;
        if (deadline > pendingAckDeadline) {
            pendingAckDeadline = deadline;
        }
    }

    internal void OnServerAck() {
        if (pendingAcks <= 0) {
            return;
        }

        pendingAcks--;
        if (pendingAcks > 0) {
            return;
        }

        // The state snapshot can trail the reliable ack by one send and a
        // short interpolation window.
        int span = (int)(0.25f * Net.ServerEntitySendRate);
        if (span < 2) {
            span = 2;
        }
        if (span > MaxIgnoreLead) {
            span = MaxIgnoreLead;
        }

        ushort newTick = (ushort)(Net.ServerTick + span);
        if (LiteEntitySystem.Utils.SequenceDiff(newTick, lastUpdateTick) > 0) {
            lastUpdateTick = newTick;
        }
    }

    /// <summary>
    /// CLIENT ONLY
    /// </summary>
    public void SetIgnoreTimeForRoundTrip(float additional_time_seconds = 0.3f) {
        float extra = ClientMain.RTT_IN_SECONDS_with_margin;
        if (extra < 0f) {
            extra = 0f;
        }
        // a bad ping used to add minutes of ticks. the ushort cast then sat half a cycle ahead.
        if (extra > 2f) {
            extra = 2f;
        }
        additional_time_seconds += extra;
        if (additional_time_seconds < 0f) {
            additional_time_seconds = 0f;
        }
        int span = (int)(additional_time_seconds * Net.ServerEntitySendRate);
        if (span < 1) {
            span = 1;
        }
        if (span > MaxIgnoreLead) {
            span = MaxIgnoreLead;
        }
        ushort newTick = (ushort)(Net.ServerTick + span);
        int seqDiff = LiteEntitySystem.Utils.SequenceDiff(newTick, lastUpdateTick);
        if (seqDiff > 0) {
            lastUpdateTick = newTick;
        }
    }
    const float ThrowCorrectionDuration = 0.12f;
    double predictedThrowUntil;
    double predictedThrowStarted;
    knetid predictedThrowId;
    byte predictedThrowVersion;
    Item predictedThrowItem;
    bool throwSawMotion;
    double throwQuietSince;
    bool throwLoggedHeld;
    bool throwLoggedLoose;
    bool throwResumePending;
    float throwCorrectionUntil;
    Vector2 throwCorrectionOffset;
    float throwCorrectionAngle;

    internal bool HasThrowPrediction => predictedThrowUntil > 0.0 || throwResumePending ||
        throwCorrectionUntil > Time.fixedTime;

    internal void BeginThrowPrediction(Item thrown) {
        float wait = Mathf.Clamp(0.65f + ClientMain.RTT_IN_SECONDS_with_margin, 0.65f, 0.9f);
        predictedThrowStarted = Time.realtimeSinceStartupAsDouble;
        predictedThrowUntil = predictedThrowStarted + wait;
        predictedThrowId = syncId;
        predictedThrowVersion = Version;
        predictedThrowItem = thrown;
        throwSawMotion = throwLoggedHeld = throwLoggedLoose = throwResumePending = false;
        throwQuietSince = 0.0;
        throwCorrectionUntil = 0f;
        LogThrow($"local start window={wait:F2}s");
    }

    internal void EndThrowPrediction(string reason, bool reconcile = false) {
        if (predictedThrowUntil <= 0.0)
            return;
        LogThrow($"window end reason={reason}");
        predictedThrowUntil = 0.0;
        predictedThrowItem = null;
        throwResumePending = reconcile;
        if (reconcile && container_data1.Value == 0) {
            // Do not treat reconciliation as the first loose pose of an unpredicted release.
            poseSeen = true;
            posePrevData = 0;
            poseHold = poseReset = false;
        }
    }

    internal bool ThrowPredictionActive() {
        if (predictedThrowUntil <= 0.0)
            return false;
        if (predictedThrowId != syncId || predictedThrowVersion != Version ||
            predictedThrowItem == null || predictedThrowItem.gameObject != go ||
            predictedThrowItem.transform.parent != null) {
            EndThrowPrediction("item changed parent or replica");
            return false;
        }

        double now = Time.realtimeSinceStartupAsDouble;
        bool loose = container_data1.Value == 0;
        if (loose && lastPositionUpdateTime > predictedThrowStarted) {
            Vector2 velocity = _velocity.Value;
            bool moving = velocity.sqrMagnitude > 0.25f || Mathf.Abs(angvel) > 5f;
            if (moving)
                throwQuietSince = 0.0;
            else if (throwSawMotion && throwQuietSince == 0.0)
                throwQuietSince = now;
            // Zero velocity can be left over from the slot. Require fresh world pose
            // and a brief rest after motion, or the host locking the rigidbody.
            if (!rb_dynamic.Value || itemLock.Value || (throwQuietSince > 0.0 && now - throwQuietSince >= 0.08)) {
                EndThrowPrediction("host settled", reconcile: true);
                return false;
            }
            throwSawMotion |= moving;
        }
        if (now >= predictedThrowUntil) {
            EndThrowPrediction("timeout", reconcile: true);
            return false;
        }
        if (loose ? !throwLoggedLoose : !throwLoggedHeld) {
            if (loose) throwLoggedLoose = true;
            else throwLoggedHeld = true;
            LogThrow($"ignored {(loose ? "loose" : "carried")} snapshot");
        }
        return true;
    }

    void LogThrow(string action) {
        if (!log.verbose)
            return;
        float error = go != null ? Vector2.Distance(go.transform.position, _position.Value) : 0f;
        log.l($"[throw] {action} sync={predictedThrowId}:{predictedThrowVersion} " +
            $"ms={(Time.realtimeSinceStartupAsDouble - predictedThrowStarted) * 1000:F0} data={container_data1.Value} error={error:F3}");
    }

    public bool IsIgnored() {
        if (pendingAcks > 0) {
            if (Time.realtimeSinceStartupAsDouble < pendingAckDeadline) {
                return true;
            }
            pendingAcks = 0;
        }

        // positive lead means the deadline is still ahead of the server, wrap included.
        // equal is still this tick, so it stays stale until the server moves past it.
        int lead = LiteEntitySystem.Utils.SequenceDiff(lastUpdateTick, Net.ServerTick);
        return lead >= 0 && lead <= MaxIgnoreLead;
    }

    public override string ToString() {
        if (this == null) {
            return "SyncInfo(NULL)";
        }
        if (this.go == null) {
            var res = this.GetItemID();
            if (string.IsNullOrEmpty(res)) {
                return $"SyncInfo(NULL_OBJ, id: {syncId})";
            } else {
                return $"SyncInfo(NULL_OBJ, id: {syncId}, res: {res})";
            }
        }
        return $"SyncInfo({(IsBuilding() ? "building" : (IsItem() ? "item" : "UNKNOWN_TYPE"))}, id: {syncId}, res: {this.GetItemID() ?? go.ToString()})";
    }
    #endregion
}







public struct PlayerInputPacket {
    public SByteScalarVec2 Move;
    public Vector2 LookPos;
    public Vector2_4byte_512 CameraPos;
    public ShortScalarVec2 CursorPos;
    public bool IsInPauseMenu;
    public bool IsInConsole;
    public bool IsWindowFocused;
    public bool IsChatFocused;
    public bool IsInCraftingMenu;
    public bool IsInTradingMenu;
    public bool IsInInventory;

    public bool ButtonAttack;
    public bool ButtonIteminteract;

    public knetid WoundviewTargetNetBodyId;
    public knetid DragItemId;

    public void CollectInput() {

        if (ScavPlayer.TryGetLocalNetBody(out var nb)) {
            Move = (SByteScalarVec2)nb.body.moveDir;
        }
        LookPos = Util.GetCursorWorldPos(); // on server limit it to 50x30 from the body

        CameraPos = ((Vector2)Camera.main.transform.position);

        {
            var mouseRelativeToCenter = Util.GetCursorPos();
            var res = Util.GetResolution();
            mouseRelativeToCenter -= res * 0.5f;
            mouseRelativeToCenter /= res.y;
            mouseRelativeToCenter *= 2f;

            CursorPos = (ShortScalarVec2)mouseRelativeToCenter;

        }

        IsInConsole = Con.IsConsoleOpen();
        IsWindowFocused = Application.isFocused;
        IsChatFocused = Chat.CHAT_textbox_input_focused;
        IsInCraftingMenu = Util.IsInCraftingMenu();
        IsInTradingMenu = Util.IsInTradingMenu();
        IsInInventory = PlayerCamera.main != null && PlayerCamera.main.radialOpen;
        IsInPauseMenu = Util.IsInPauseMenu() || UIMainMenu.IsOpen();

        ButtonAttack = Input.GetKey(KeyBinds.GetBind("attack"));
        ButtonIteminteract = Input.GetKey(KeyBinds.GetBind("iteminteract"));

        if (ScavPlayer.LocalPlayer != null) {
            if (PlayerCamera.main != null) {
                // net id throws once that sync body is gone. the panel can still be open for a frame.
                if (Util.IsInWoundView() && WoundView.view != null && WoundView.view.body != null && WoundView.view.body.TryGetNetBody(out var pacient) && pacient.syncBody != null) {
                    WoundviewTargetNetBodyId = pacient.netId;
                } else {
                    WoundviewTargetNetBodyId = 0;
                }
                DragItemId = AnyObjectNetId.GetNetId(PlayerCamera.main.dragItem).netId;
            } else {
                DragItemId = 0;
                WoundviewTargetNetBodyId = 0;
            }
        }
    }
    public void ValidateInput(ScavPlayer plr) {

        //if (CursorPos.IsFinite()) {
        //    CursorPos = CursorPos.Clamp(-1, 1);
        //} else {
        //    CursorPos = Vector2.zero;
        //}
        if (!LookPos.IsFinite()) {
            LookPos = Vector2.zero;
        }
        //if (!CameraPos.IsFinite()) {
        //    CameraPos = Vector2.zero;
        //}

        if (plr.body != null) {
            if (plr.body.moveDir != Vector2.zero) {
                IsWindowFocused = true;
                IsChatFocused = false;
                IsInTradingMenu = false;
            }
        }

        if (plr.IsConscious() ) {
            {
                var pos = plr.netBody.position;
                var theAspect = new Vector2(50, 30);
                LookPos = LookPos.Clamp(pos - theAspect, pos + theAspect);
            }

            if (IsInTradingMenu) {
                //TODO get closest trader

            }



            if (DragItemId != 0) {
                if (ItemSync.TryGetItem(DragItemId, out var si, out var item) && plr.IsConscious() && ItemSync.CheckIfBodyReachThisItem(item, plr.body)) {
                } else {
                    DragItemId = 0;
                }
            }
            if (WoundviewTargetNetBodyId != 0) {
                if (plr.body != null && NetBody.TryGetNetBodyFromId(WoundviewTargetNetBodyId, out var nb) && KM.DistanceCheck(nb, plr.body, 30)) {
                } else {
                    WoundviewTargetNetBodyId = 0;
                }
            }
        } else {
            IsInTradingMenu = false;
            DragItemId = 0;
            WoundviewTargetNetBodyId = 0;
        }
    }

    public void SetInput(BasePlayer plr) {
        plr.Move.Value = Move;
        plr.LookPos.Value = LookPos;
        plr.CameraPos.Value = CameraPos;
        plr.CursorPos.Value = CursorPos;
        plr.IsInPauseMenu.Value = IsInPauseMenu;
        plr.IsInConsole.Value = IsInConsole;
        plr.IsWindowFocused.Value = IsWindowFocused;
        plr.IsChatFocused.Value = IsChatFocused;
        plr.IsInCraftingMenu.Value = IsInCraftingMenu;
        plr.IsInTradingMenu.Value = IsInTradingMenu;
        plr.IsInInventory.Value = IsInInventory;
        plr.ButtonAttack.Value = ButtonAttack;
        plr.ButtonIteminteract.Value = ButtonIteminteract;
        plr.WoundviewTargetNetBodyId.Value = WoundviewTargetNetBodyId;
        plr.DragItemId.Value = DragItemId;
    }
}

public class BasePlayerController : HumanControllerLogic<PlayerInputPacket, BasePlayer> {

    public BasePlayerController(EntityParams entityParams) : base(entityParams) {

    }

    protected override void Update() {
        base.Update();
        

    }

    protected override void VisualUpdate() {
        if (ControlledEntity == null)
            return;

        ref var nextCommand = ref ModifyPendingInput();

        nextCommand.CollectInput();

    }

    protected override void BeforeControlledUpdate() {
        base.BeforeControlledUpdate();

        if (ControlledEntity == null)
            return;

        if (ControlledEntity.player != null) {
            if (Net.IsServer) {
                CurrentInput.ValidateInput(ControlledEntity.player);
                CurrentInput.SetInput(ControlledEntity);
            }
            ControlledEntity.ApplyInput();
        }

    }



}




[EntityFlags(EntityFlags.UpdateOnClient)]
public class BasePlayer : PawnLogic {
#if FULLGAME
    public SyncVar<byte> lobbyCharacterSelected;
    public SyncVar<bool> characterChosen;
    public SyncVar<bool> lobbyReady;
#endif

    public SyncVar<ulong> playerSteamId;
    public readonly SyncString playerName = new();
    public SyncVar<Color24> playerColor;

    public SyncVar<SByteScalarVec2> Move;
    [SyncVarFlags(SyncFlags.Interpolated)]
    public SyncVar<Vector2> LookPos;
    [SyncVarFlags(SyncFlags.Interpolated)]
    public SyncVar<Vector2_4byte_512> CameraPos;
    [SyncVarFlags(SyncFlags.Interpolated)]
    public SyncVar<ShortScalarVec2> CursorPos;
    public SyncVar<bool> IsInPauseMenu;
    public SyncVar<bool> IsInConsole;
    public SyncVar<bool> IsWindowFocused;
    public SyncVar<bool> IsChatFocused;
    public SyncVar<bool> IsInCraftingMenu;
    public SyncVar<bool> IsInTradingMenu;
    public SyncVar<bool> ButtonAttack;
    public SyncVar<bool> ButtonIteminteract;
    public SyncVar<knetid> WoundviewTargetNetBodyId;
    public SyncVar<knetid> DragItemId;

    public SyncVar<knetid> MinigameCurrentItemId;
   //[SyncVarFlags(SyncFlags.)]
    public SyncVar<AnyObjectNetId> MinigameTargetObjectId;
    public SyncVar<byte> MinigameTypeId;
    public SyncVar<ushort> MinigameSessionId;

    public SyncVar<bool> MuteVC;
    public SyncVar<bool> MuteTC;
#if FULLGAME
    public SyncVar<bool> modUnchipped;
    public SyncVar<bool> IsInInventory;
#endif

    //public SyncVar<int> testCounter;


    public void ApplyInput() {

        player.IsInPauseMenu = IsInPauseMenu.Value;
        player.IsInConsole = IsInConsole.Value;
        player.IsAltTab = !IsWindowFocused.Value;
        player.IsChatFocused = IsChatFocused.Value;
        player.IsInCraftingMenu = IsInCraftingMenu.Value;
        player.ButtonAttack = ButtonAttack.Value;
        player.ButtonIteminteract = ButtonIteminteract.Value;

        player.IsInTradingMenu = IsInTradingMenu.Value;
        player.IsInInventory = IsInInventory.Value;
        player.WoundviewTargetNetBodyId = WoundviewTargetNetBodyId.Value;
        player.DragItemId = DragItemId.Value;

    }





    protected override void RegisterRPC(ref RPCRegistrator r) {
        base.RegisterRPC(ref r);

        r.BindOnChange(this, ref playerColor, (e) => { OnNameChange(); }, BindOnChangeFlags.ExecuteOnSync);
        r.BindOnChange(this, ref CursorPos, (e) => { OnCursorMove(); }, BindOnChangeFlags.ExecuteOnSync);
#if FULLGAME
        if (Util.GameIsFull()) {
            r.BindOnChange(this, ref lobbyCharacterSelected, e => CharacterLobby.ApplySynced(this), BindOnChangeFlags.ExecuteOnSync);
            r.BindOnChange(this, ref characterChosen, e => CharacterLobby.ApplySynced(this), BindOnChangeFlags.ExecuteOnSync);
            r.BindOnChange(this, ref lobbyReady, e => CharacterLobby.ApplySynced(this), BindOnChangeFlags.ExecuteOnSync);
            r.BindOnChange(this, ref modUnchipped, e => CharacterLobby.ApplySynced(this), BindOnChangeFlags.ExecuteOnSync);
        }
#endif
    }
    void OnCursorMove() {
        if (player != null && player.ServerPlayerState != null) {
            player.ServerPlayerState.last_cursormove = Time.realtimeSinceStartupAsDouble;
        }
    }
    void OnNameChange() {
#if !RELEASE
        log.l($"BasePlayer.OnNameChange  {playerName.Value} - {playerColor.Value}");
#endif
        if (player != null) {
            player.ApplyNameAndColor(playerName.Value, playerColor.Value);
#if FULLGAME
            if (Util.GameIsFull()) CharacterLobby.LogRoster(player);
#endif
        }
    }



    public ScavPlayer player { get; private set; }

    // the session instance, so an old entity cannot remove a player id that was reused.
    internal NetPlayer serverNetPlayer;

    static ScavPlayer CreatePlayerPrefab(BasePlayer playerEntity, string playerName, Color24 playerColor) {

        if (Net.TryGetSteamTransport(out var tsteam)) {
            var steamId = playerEntity.playerSteamId.Value;
            if (!KSteam.CURRENT_LOBBY.members.ContainsKey((Steamworks.CSteamID)steamId)) {
                // Patch potential exploit that will allow to spoof steamid of users
                // So if userid is not in the lobby, the player doesn't get created
                if (log.verbose) log.warn($"Player SteamID is not in member list: {steamId}");

                KSteam.UpdateLobbyInfo((Steamworks.CSteamID)KSteam.CURRENT_LOBBY.lobby_steamID, ref KSteam.CURRENT_LOBBY);

                return null;
            }
        }


        var _PLRPREFAB = new GameObject("Player");
        _PLRPREFAB.hideFlags = HideFlags.HideAndDontSave;
        GameObject.DontDestroyOnLoad(_PLRPREFAB);
        var player = _PLRPREFAB.AddComponent<ScavPlayer>();
        playerEntity.player = player;


        if (playerEntity.OwnerId == 0) {
            if (Net.IsServer) {
                player.IsLocal = true;
            }
            player.IsHost = true;
        } else {
            if (playerEntity.IsLocalControlled) {
                player.IsLocal = true;
                ScavPlayer.LocalPlayer = player;
            }
        }

        player.playerId = playerEntity.OwnerId;

        player.playerName = playerName;
        player.playerColor = playerColor;
        player.BasePlayer = playerEntity;
        player.SteamId = playerEntity.playerSteamId.Value;
#if FULLGAME
        if (Util.GameIsFull()) {
            player.characterSelected = playerEntity.lobbyCharacterSelected.Value;
            player.characterChosen = playerEntity.characterChosen.Value;
            player.lobbyReady = playerEntity.lobbyReady.Value;
            player.modUnchipped = playerEntity.modUnchipped.Value;
        }
#endif
        

        player.ApplyNameAndColor(player.playerName, player.playerColor);

        return player;
    }
    internal static BasePlayer ServerCreatePlayer(string playerName, ulong steamId, Color24 playerColor, bool isHost, byte characterSelected = 0
#if FULLGAME
        , bool characterChosen = false, bool modUnchipped = false
#endif
    ) {

        NetPlayer serverPlayer = null;
        if (!isHost) {
            var lesPeer = new LESKrokNetServerPeer();
            serverPlayer = Net.ServerEntityManager.AddPlayer(lesPeer);
            lesPeer.plrId = serverPlayer.Id;
        }
        var playerEntity = Net.ServerEntityManager.AddEntity<BasePlayer>(e => {
            e.playerSteamId.Value = steamId;
            e.playerName.Value = playerName;
            e.playerColor.Value = playerColor;
#if FULLGAME
            if (Util.GameIsFull()) {
                e.lobbyCharacterSelected.Value = characterSelected;
                e.characterChosen.Value = characterChosen;
                e.modUnchipped.Value = isHost ? ChipState.LocalUnchipped : modUnchipped;
            }
#endif
        });
        playerEntity.serverNetPlayer = serverPlayer;
        if (!isHost) {
            Net.ServerEntityManager.AddController<BasePlayerController>(serverPlayer, playerEntity);
        }
        


        var plr = CreatePlayerPrefab( playerEntity , playerName, playerColor);

        if (Util.GameIsFull() && plr != null) plr.characterSelected = characterSelected;
#if FULLGAME
        if (Util.GameIsFull() && plr != null) {
            if (isHost) ChipState.ApplyHostRunSettings(WorldMP.runSettings, "host created", Util.IsInWorld(), plr);
            CharacterLobby.Publish(plr);
            log.l($"sync-create kind=player id={playerEntity.Id} owner={playerEntity.OwnerId} name={plr.playerName}");
        }
#endif

#if !RELEASE
        log.l($"LiteEntitySystem: Player joined: \"{playerEntity}\" - {playerEntity.player}");
#endif 

        return playerEntity;
    }


    public BasePlayer(EntityParams entityParams) : base(entityParams) {
        MinigameTypeId.Value = 255;
    }
    protected override void OnConstructed() {
        base.OnConstructed();

        CreatePlayerGameObject();

        playerName.ValueChanged += (e) => {
            OnNameChange();
        };
    }
    void CreatePlayerGameObject() {
        if (player == null && Net.IsClient) {
            if (Net.TryGetSteamTransport(out var tsteam)) {
                if (playerSteamId.Value == 0) {
                    return;
                }
            }
            var plr = CreatePlayerPrefab(this, playerName.Value, playerColor.Value);
        }
    }

    protected override void OnLateConstructed() {
        base.OnLateConstructed();
    }
    protected override void OnSyncGroupsChanged(SyncGroup enabledGroups) {
        base.OnSyncGroupsChanged(enabledGroups);
    }

    protected override void OnLagCompensationStart() {
        base.OnLagCompensationStart();
    }

    protected override void OnLagCompensationEnd() {
        base.OnLagCompensationEnd();
    }

    protected override void OnDestroy() {
        base.OnDestroy();

        if (player != null) {
            Net.RemoveServerPlayer(serverNetPlayer);
            serverNetPlayer = null;

            player.BasePlayer = null;
#if FULLGAME
            if (Util.GameIsFull()) CharacterLobby.Forget(player);
#endif
            ScavPlayer.Destroy(player.gameObject);
            player = null;
        }
    }

    protected override void Update() {
        base.Update();

        if (player != null) {
            if (IsServer && IsLocalControlled) {
                var nextCommand = new PlayerInputPacket();
                nextCommand.CollectInput();
                nextCommand.SetInput(this);
                ApplyInput();
            }
        } else {
            CreatePlayerGameObject();
        }
    }
    protected override void VisualUpdate() {
        base.Update();

        if (player != null) {
            if (!IsServer && !IsLocalControlled) {
                ApplyInput();
            } 

        }

    }
}





public class LESKrokNetServerPeer : AbstractNetPeer {
    internal knetid plrId = byte.MaxValue;

    public LESKrokNetServerPeer() {
    }

    public override void TriggerSend() {
        if (Net.Transport is TransportLiteNetLib tlnl) {
            tlnl.NetManager.TriggerUpdate();
        } else if (Net.Transport is TransportSteamworks tsteam) {
            tsteam.FlushNagle(plrId);
        }
    }
    public override void SendReliableOrdered(ReadOnlySpan<byte> data) =>
        Net.Server_SendTo(DeliveryMethod.ReliableOrdered, data, plrId);
    public override void SendUnreliable(ReadOnlySpan<byte> data) =>
        Net.Server_SendTo(DeliveryMethod.Unreliable, data, plrId);
    // Preserve the Fullgame packet budget used by 5.5.8test2.
    internal static int UnreliablePacketSize =>
#if FULLGAME
        Util.GameIsFull() ? 985 : 1000;
#else
        1000;
#endif
    public override int GetMaxUnreliablePacketSize() => UnreliablePacketSize;
    public override string ToString() => $"{this?.GetType().Name} - {DebugHelp.GetPlayerFullDebugString(plrId)}";
}
public class LESKrokNetClientPeer : AbstractNetPeer {

    public LESKrokNetClientPeer() {
    }

    public override void TriggerSend() {
        if (Net.Transport is TransportLiteNetLib tlnl) {
            tlnl.NetManager.TriggerUpdate();
        } else if (Net.Transport is TransportSteamworks tsteam) {
            tsteam.FlushNagle();
        }
    }
    public override void SendReliableOrdered(ReadOnlySpan<byte> data) => Net.Client_Send(DeliveryMethod.ReliableOrdered, data);
    public override void SendUnreliable(ReadOnlySpan<byte> data) => Net.Client_Send(DeliveryMethod.Unreliable, data);
    public override int GetMaxUnreliablePacketSize() => LESKrokNetServerPeer.UnreliablePacketSize;
    public override string ToString() => this.GetType().Name;
}





