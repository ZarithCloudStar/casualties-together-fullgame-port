using System;

namespace CasualtiesMultiplayerAPI;

// Positions are in tile coordinates, with a tile occupying [x, x + 1) × [y, y + 1).
internal static class BattleRoyaleSpawn {
    internal const float FloorGap = .08f;
    internal const float MinimumSpacing = 24f;
    internal static bool BelowRadiation(float bodyTop, float lineY) => bodyTop <= lineY - .5f;

    internal static bool Clear(float left, float right, float bottom, float top, int width, int height,
        Func<int, int, bool> solid, Func<int, int, bool> wet) {
        if (!(left >= 1 && right <= width - 1 && bottom >= 1 && top <= height - 1 &&
              left < right && bottom < top))
            return false;
        for (int y = (int)Math.Floor(bottom); y < Math.Ceiling(top); y++)
            for (int x = (int)Math.Floor(left); x < Math.Ceiling(right); x++)
                if (solid(x, y) || wet(x, y)) return false;
        return true;
    }

    internal static bool Supported(float center, float bottom, Func<int, int, bool> solid) {
        int footRow = (int)Math.Floor(bottom - 2 * FloorGap);
        return solid((int)Math.Floor(center), footRow);
    }

    internal static bool TryFindFloor(float center, float bottom, Func<int, int, bool> solid, out float surface) {
        int column = (int)Math.Floor(center);
        int start = (int)Math.Floor(bottom);
        for (int row = start; row >= Math.Max(0, start - 100); row--) {
            if (!solid(column, row)) continue;
            surface = row + 1;
            return true;
        }
        surface = default;
        return false;
    }

    internal static bool Separated(float dx, float dy, float spacing = MinimumSpacing) =>
        dx * dx + dy * dy >= spacing * spacing;
}
