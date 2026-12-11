using System;
using System.Collections.Generic;
using Together;
using UnityEngine;

namespace KrokV5Optimization;

// shared chunk buffer and per-coordinate compressed payload cache.
// FixChunkBlock and FixChunkFluid call the Together wire directly.
internal static class ChunkWire
{
	internal const int Tiles = 32;
	internal const int TileBytes = Tiles * Tiles;
	internal static readonly byte[] Raw = new byte[TileBytes];

	sealed class Entry
	{
		internal byte[] Raw;
		internal byte[] Compressed;
	}

	static readonly Dictionary<int, Entry> BlockCache = new Dictionary<int, Entry>(256);
	static readonly Dictionary<int, Entry> FluidCache = new Dictionary<int, Entry>(256);
	static int _worldId;
	static int _faults;
	internal static long BlockHits;
	internal static long FluidHits;

	internal static void Note(Exception ex)
	{
		_faults++;
		if (_faults <= 3)
			OptimizerMain.Log.LogWarning($"[KrokV5Opt] chunk deflate fell back: {ex.GetType().Name}: {ex.Message}");
	}

	// Pack() filled Raw. Reuse the compressed bytes when the same coordinate still
	// has identical tile/fluid content; otherwise deflate once and cache it.
	internal static bool TryCompress(bool fluid, int chunkX, int chunkY, out byte[] compressed)
	{
		compressed = null;
		WorldGeneration world = WorldGeneration.world;
		if (world == null)
			return false;

		int worldId = world.GetInstanceID();
		if (worldId != _worldId)
		{
			_worldId = worldId;
			BlockCache.Clear();
			FluidCache.Clear();
			BlockHits = 0;
			FluidHits = 0;
		}

		int key = (chunkY << 8) | (chunkX & 0xFF);
		Dictionary<int, Entry> cache = fluid ? FluidCache : BlockCache;
		if (cache.TryGetValue(key, out Entry entry) && Same(entry.Raw, Raw))
		{
			compressed = entry.Compressed;
			if (fluid) FluidHits++;
			else BlockHits++;
			return true;
		}

		if (!FixUtilCompressDeflate.Try(Raw, out compressed) || compressed == null)
			return false;

		cache[key] = new Entry { Raw = (byte[])Raw.Clone(), Compressed = compressed };
		return true;
	}

	static bool Same(byte[] a, byte[] b)
	{
		if (a == null || b == null || a.Length != b.Length)
			return false;
		for (int i = 0; i < a.Length; i++)
		{
			if (a[i] != b[i])
				return false;
		}
		return true;
	}

	internal static void Pack(ushort[,] cells, int originX, int originY)
	{
		int n = 0;
		for (int row = 0; row < Tiles; row++)
		{
			for (int col = 0; col < Tiles; col++)
				Raw[n++] = (byte)cells[col + originX, row + originY];
		}
	}

	internal static void Pack(byte[,] cells, int originX, int originY)
	{
		int n = 0;
		for (int row = 0; row < Tiles; row++)
		{
			for (int col = 0; col < Tiles; col++)
				Raw[n++] = cells[col + originX, row + originY];
		}
	}
}
