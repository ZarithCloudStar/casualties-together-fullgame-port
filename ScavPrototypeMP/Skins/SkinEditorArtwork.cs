using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using UnityEngine;

// Reads the v5.5.8 editor's positional grids. On disk and on the wire the rest of
// this branch still consumes PNGs, including raw (unmirrored) left-facing art.
internal static class SkinEditorArtwork {
    internal const string FileName = "skin.json";
    const int MaxBytes = 24 * 1024 * 1024;
    const int MaxSide = 512;
    static readonly string[] Species = { "expie", "milky", "dune" };
    static string cachedPath, cachedError;
    static DateTime cachedTime;
    static long cachedLength;
    static int cachedSpecies;
    static IReadOnlyDictionary<string, byte[]> cached;

    internal static string Find(string source) {
        if (File.Exists(source) && string.Equals(Path.GetExtension(source), ".json", StringComparison.OrdinalIgnoreCase))
            return source;
        if (!Directory.Exists(source))
            return null;
        string path = Path.Combine(source, FileName);
        if (!File.Exists(path))
            path = Path.Combine(source, "save.json");
        return File.Exists(path) ? path : null;
    }

    internal static bool TryRead(string path, int species, out IReadOnlyDictionary<string, byte[]> files, out string error) {
        files = null;
        error = null;
        try {
            var info = new FileInfo(path);
            if (info.Length <= 0 || info.Length > MaxBytes || species < 0 || species >= Species.Length) {
                error = "Invalid editor skin size or species.";
                return false;
            }
            if (info.FullName == cachedPath && info.LastWriteTimeUtc == cachedTime && info.Length == cachedLength &&
                species == cachedSpecies) {
                files = cached;
                error = cachedError;
                return files != null;
            }

            using var text = new StreamReader(info.FullName);
            ReadArtwork(text, species, out files, out error);
            cachedPath = info.FullName;
            cachedTime = info.LastWriteTimeUtc;
            cachedLength = info.Length;
            cachedSpecies = species;
            cached = files;
            cachedError = error;
            return files != null;
        } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or ArgumentException) {
            error = ex.Message;
            return false;
        }
    }

    internal static bool TryReadPayload(byte[] bytes, int species, out IReadOnlyDictionary<string, byte[]> files, out string error) {
        files = null;
        if (bytes == null || bytes.Length == 0 || bytes.Length > MaxBytes || species < 0 || species >= Species.Length) {
            error = "Invalid editor skin size or species.";
            return false;
        }
        try {
            int offset = bytes.Length >= 3 && bytes[0] == 0xef && bytes[1] == 0xbb && bytes[2] == 0xbf ? 3 : 0;
            using var text = new StreamReader(new MemoryStream(bytes, offset, bytes.Length - offset), new UTF8Encoding(false, true), false);
            return ReadArtwork(text, species, out files, out error, exact: true);
        } catch (Exception ex) when (ex is IOException or JsonException or ArgumentException) {
            error = ex.Message;
            return false;
        }
    }

    static bool ReadArtwork(TextReader text, int species, out IReadOnlyDictionary<string, byte[]> files, out string error, bool exact = false) {
        using var reader = new JsonTextReader(text) { MaxDepth = 48, DateParseHandling = DateParseHandling.None };
        JObject root = JObject.Load(reader);
        if (exact && reader.Read())
            throw new IOException("Unexpected data after the editor JSON.");
        if (!MpSkinProtocol.TryReadVersion(root, out _, out bool supportsLeft))
            throw new IOException("Unknown editor skin protocol.");

        var pngs = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        long pixels = 0;
        ReadSection(root["skins"], species, false, pngs, ref pixels);
        if (supportsLeft)
            ReadSection(root["left"], species, true, pngs, ref pixels);
        if (root["items"] is JObject items) {
            foreach (var property in items.Properties()) {
                if (SkinArtworkNames.IsItem(property.Name))
                    Add(pngs, SkinArt.ItemsFolder + "/" + property.Name + ".png", property.Value, ref pixels);
            }
        }
        files = pngs.Count == 0 ? null : pngs;
        error = files == null ? "No supported skin art exists for this species." : null;
        return files != null;
    }

    static void ReadSection(JToken section, int species, bool left, Dictionary<string, byte[]> files, ref long pixels) {
        if (section is not JObject tree || tree[Species[species]] is not JArray parts)
            return;
        string[][] names = SkinJsonNames.Species[species];
        for (int i = 0; i < parts.Count && i < names.Length; i++) {
            if (parts[i] is not JArray variants || (left && i >= 12))
                continue;
            string folder = i < 3 ? "Head" : i < 12 ? "Body" : "WoundView";
            for (int j = 0; j < variants.Count && j < names[i].Length; j++) {
                string name = names[i][j];
                if (name == null)
                    continue;
                string path = folder + "/" + name;
                if (!left || files.ContainsKey(path + ".png"))
                    Add(files, path + (left ? SkinArt.LeftSuffix : "") + ".png", variants[j], ref pixels);
            }
        }
    }

    static void Add(Dictionary<string, byte[]> files, string name, JToken art, ref long pixelTotal) {
        if (files.ContainsKey(name) || !ReadGrid(art, out int width, out int height, out var colors))
            return;
        pixelTotal += (long)width * height;
        if (!MpSkinRules.TexturePixelsOk(pixelTotal))
            throw new IOException("Editor skin exceeds the texture budget.");
        var texture = new Texture2D(width, height, TextureFormat.RGBA32, false);
        try {
            texture.SetPixels32(colors);
            texture.Apply(false);
            files[name] = ImageConversion.EncodeToPNG(texture);
        } finally {
            UnityEngine.Object.Destroy(texture);
        }
    }

    static bool ReadGrid(JToken art, out int width, out int height, out Color32[] colors) {
        width = height = 0;
        colors = null;
        if (art is JArray rows) {
            height = rows.Count;
            width = height > 0 && rows[0] is JArray row ? row.Count : 0;
            if (width is < 1 or > MaxSide || height is < 1 or > MaxSide)
                return false;
            colors = new Color32[width * height];
            for (int y = 0; y < height; y++) {
                if (rows[y] is not JArray current || current.Count != width)
                    return false;
                for (int x = 0; x < width; x++)
                    colors[(height - 1 - y) * width + x] = ColorAt(current[x]);
            }
            return true;
        }
        if (art is not JObject sparse || !ReadInt(sparse["w"], out width) || !ReadInt(sparse["h"], out height) ||
            width is < 1 or > MaxSide || height is < 1 or > MaxSide)
            return false;
        colors = new Color32[width * height];
        if (sparse["c"] is JArray cells) {
            foreach (JToken cell in cells) {
                if (cell is JArray entry && entry.Count >= 3 && ReadInt(entry[0], out int x) &&
                    ReadInt(entry[1], out int y) && x >= 0 && x < width && y >= 0 && y < height)
                    colors[(height - 1 - y) * width + x] = ColorAt(entry[2]);
            }
        }
        return true;
    }

    static bool ReadInt(JToken token, out int value) {
        value = 0;
        if (token?.Type != JTokenType.Integer && token?.Type != JTokenType.Float)
            return false;
        double number = token.Value<double>();
        if (double.IsNaN(number) || number < int.MinValue || number > int.MaxValue || number != Math.Truncate(number))
            return false;
        value = (int)number;
        return true;
    }

    static Color32 ColorAt(JToken token) {
        string value = token?.Type == JTokenType.String ? token.Value<string>() : null;
        return value != null && value.StartsWith("#", StringComparison.Ordinal) && (value.Length == 7 || value.Length == 9) &&
            ColorUtility.TryParseHtmlString(value, out Color color) ? (Color32)color : default;
    }
}
