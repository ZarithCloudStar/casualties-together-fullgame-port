using System.Collections.Generic;
using UnityEngine;

namespace Together;

// Keep local swing feedback and the other native break effects. A committed
// break can repeat just the predicted material hit at the same block.
internal static class MiningImpactAudio {
    const float MaxRoundTripSeconds = 1.5f;
    static readonly Dictionary<Vector2Int, (ushort Block, float Time)> predicted = new();
    static WorldGeneration predictedWorld;
    static string mutedClip;
    static Vector2 mutedPosition;

    internal static void Predict(WorldGeneration world, Vector2Int position, ushort block) {
        if (world != predictedWorld || predicted.Count >= 32) {
            predicted.Clear();
            predictedWorld = world;
        }
        predicted[position] = (block, Time.unscaledTime);
        Sound.Play(world.GetBlockInfo(block).hitsound, world.BlockToWorldPos(position));
    }

    internal static void ConfirmBreak(WorldGeneration world, Vector2Int position, ushort block) {
        var info = world.GetBlockInfo(block);
        bool mute = world == predictedWorld && predicted.Remove(position, out var last) && last.Block == block &&
            Time.unscaledTime - last.Time <= MaxRoundTripSeconds;
        if (mute) {
            mutedClip = info.hitsound;
            mutedPosition = world.BlockToWorldPos(position);
        }
        try {
            world.DamageBlock(position, info.health, true, false, true);
        } finally {
            mutedClip = null;
        }
    }

    internal static bool ConsumeRepeat(string clip, Vector2 position) {
        if (mutedClip == null || clip != mutedClip || position != mutedPosition)
            return false;
        mutedClip = null;
        return true;
    }
}
