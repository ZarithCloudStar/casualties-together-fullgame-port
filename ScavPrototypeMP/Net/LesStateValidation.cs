#if FULLGAME
using System;
using System.Buffers.Binary;
using System.Reflection;
using HarmonyLib;
using LiteEntitySystem;

namespace Together;

// LES calls PreloadRPCs after assembling a diff or decompressing a baseline,
// before queueing it or executing any RPCs. ReadDiff assumes every record
// advances the cursor and can loop forever when a record has length zero.
[HarmonyPatch]
internal static class LesStateValidation {
    const int RecordHeaderSize = 4; // length and synced entity ID, both ushort
    const int MaxSyncedEntityIdExclusive = 64000; // bundled LES IsEntityIdValid

    static MethodBase TargetMethod() => AccessTools.Method(
        typeof(ClientEntityManager).Assembly.GetType("LiteEntitySystem.Internal.ServerStateData", true),
        "PreloadRPCs", new[] { typeof(int) });

    static void Prefix(byte[] ___Data, int ___Size, int ____dataOffset, int ____dataSize, ushort ___Tick) {
        Validate(___Data, ___Size, ____dataOffset, ____dataSize, ___Tick);
    }

    internal static void Validate(byte[] data, int size, int offset, int diffSize, ushort tick) {
        if (data == null || size < 0 || size > data.Length || offset < 0 || offset > size || diffSize != size - offset)
            throw new InvalidLesStateException($"invalid diff span offset={offset} length={diffSize} size={size} tick={tick}");

        while (offset < size) {
            int remaining = size - offset;
            if (remaining < RecordHeaderSize)
                throw new InvalidLesStateException($"truncated diff header offset={offset} remaining={remaining} tick={tick}");

            int length = BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(offset));
            int entity = BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(offset + sizeof(ushort)));
            if (length < RecordHeaderSize || length > remaining || entity == 0 || entity >= MaxSyncedEntityIdExclusive)
                throw new InvalidLesStateException($"invalid diff record offset={offset} length={length} remaining={remaining} entity={entity} tick={tick}");
            offset += length;
        }
    }
}

internal sealed class InvalidLesStateException : Exception {
    internal InvalidLesStateException(string message) : base(message) { }
}
#endif
