using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using Together;
using UnityEngine;

// textures from a received zip stay alive until the session ends.
internal sealed class MpSkinPackage {
    internal string SetName;
    internal int Species;
    internal string Hash;
    internal string ContentHash;
    internal byte[] Zip;
    internal Dictionary<string, Sprite> Sprites;
    internal readonly Dictionary<string, Sprite> LeftSprites = new(StringComparer.Ordinal);
    internal readonly Dictionary<string, Sprite> ItemSprites = new(StringComparer.Ordinal);
    internal readonly HashSet<string> ColoredWoundSprites = new HashSet<string>();
    internal readonly List<Texture2D> Textures = new List<Texture2D>();

    internal static bool CanShareCatalogArt(IReadOnlyDictionary<string, byte[]> art) {
        if (!MpSkinRules.EntryCountOk(art.Count + 1))
            return false;
        int total = 0;
        foreach (byte[] png in art.Values) {
            if (!MpSkinRules.EntrySizeOk(png.Length))
                return false;
            total += png.Length;
            if (!MpSkinRules.TotalSizeOk(total))
                return false;
        }
        using var memory = new MemoryStream();
        using (var archive = new ZipArchive(memory, ZipArchiveMode.Create, true)) {
            Write(archive, MpSkinProtocol.MarkerEntry, Encoding.UTF8.GetBytes(MpSkinProtocol.MarkerJson));
            foreach (var file in art)
                Write(archive, file.Key, file.Value);
        }
        byte[] bytes = memory.ToArray();
        var package = FromZip(bytes, HashHex(bytes), "catalog validation");
        if (package == null)
            return false;
        bool complete = package.Sprites.Count + package.LeftSprites.Count + package.ItemSprites.Count == art.Count;
        package.Dispose();
        return complete;
    }

    internal static MpSkinPackage FromSlot(string slot) {
        string root = SpriteReplacerPlugin.SlotDirectory(slot);
        if (!Directory.Exists(root)) {
            return null;
        }

        try {
            using MemoryStream memory = new MemoryStream();
            using (ZipArchive zip = new ZipArchive(memory, ZipArchiveMode.Create, true)) {
                Write(zip, MpSkinProtocol.MarkerEntry, Encoding.UTF8.GetBytes(MpSkinProtocol.MarkerJson));
                string editor = SkinEditorArtwork.Find(root);
                if (editor != null && SkinEditorArtwork.TryRead(editor, SpriteReplacerPlugin.ActiveSpecies, out var art, out _)) {
                    foreach (var file in art) {
                        if (!file.Key.StartsWith(SkinArt.ItemsFolder + "/", StringComparison.Ordinal) ||
                            !File.Exists(Path.Combine(root, file.Key)))
                            Write(zip, file.Key, file.Value);
                    }
                } else {
                    // Head wins the same PNG name in both folders.
                    AddFolder(zip, root, "Head");
                    AddFolder(zip, root, "Body");
                    AddFolder(zip, root, "WoundView");
                }
                AddFolder(zip, root, SkinArt.ItemsFolder);
            }
            if (!MpSkinRules.ZipSizeOk(memory.Length))
                return null;
            byte[] bytes = memory.ToArray();
            MpSkinPackage package = FromZip(bytes, HashHex(bytes), SlotFolders.DisplayName(slot));
            if (package != null)
                package.Species = SpriteReplacerPlugin.ActiveSpecies;
            return package;
        } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) {
            SkinTrace.Problem("pack-file", ex.Message);
            return null;
        }
    }

    internal static MpSkinPackage FromZip(byte[] zipBytes, string expectedHash, string setName) {
        if (!MpSkinRules.ZipSizeOk(zipBytes == null ? 0 : zipBytes.Length)) {
            return null;
        }

        if (!string.Equals(HashHex(zipBytes), expectedHash, StringComparison.OrdinalIgnoreCase)) {
            return null;
        }

        MpSkinPackage package = new MpSkinPackage {
            SetName = Sanitize(setName),
            Hash = expectedHash.ToLowerInvariant(),
            Zip = zipBytes,
            Sprites = new Dictionary<string, Sprite>()
        };

        using SHA256 content = SHA256.Create();
        try {
            using ZipArchive zip = new ZipArchive(new MemoryStream(zipBytes), ZipArchiveMode.Read);
            if (!MpSkinProtocol.TryReadMarker(zip, out string protocol, out bool supportsLeft)) {
                SkinTrace.Problem("protocol-rejected", "hash=" + expectedHash);
                return Reject(package);
            }
            LightDiagnostics.Skin("protocol=" + protocol + " left=" + (supportsLeft ? 1 : 0));
            int entries = 0;
            int total = 0;
            long pixels = 0;

            foreach (ZipArchiveEntry entry in zip.Entries) {
                if (!MpSkinRules.EntryCountOk(++entries)) {
                    return Reject(package);
                }

                string path = entry.FullName.Replace('\\', '/');
                if (path.Contains("..") || path.StartsWith("/")) {
                    return Reject(package);
                }

                string[] parts = path.Split('/');
                if (parts.Length != 2 || !parts[1].EndsWith(".png", StringComparison.OrdinalIgnoreCase)) {
                    continue;
                }

                string folder = parts[0];
                if (folder != "Body" && folder != "Head" && folder != "WoundView" && folder != SkinArt.ItemsFolder) {
                    continue;
                }

                string name = Path.GetFileNameWithoutExtension(parts[1]);
                bool isLeft = SkinArt.IsLeft(name);
                if (!SkinImporter.IsPackageName(folder, name, supportsLeft)) {
                    continue;
                }

                var map = folder == SkinArt.ItemsFolder ? package.ItemSprites : isLeft ? package.LeftSprites : package.Sprites;
                string key = SkinArt.BaseName(name);
                if (map.ContainsKey(key)) {
                    continue;
                }

                if (!MpSkinRules.EntrySizeOk(entry.Length)) {
                    return Reject(package);
                }

                total += (int)entry.Length;
                if (!MpSkinRules.TotalSizeOk(total)) {
                    return Reject(package);
                }

                if (!MpSkinRules.CompressionRatioOk(total, zipBytes.Length)) {
                    return Reject(package);
                }

                byte[] data;
                using (Stream stream = entry.Open()) {
                    if (!TryReadLimited(stream, MpSkinRules.MaxEntryBytes, out data)) {
                        return Reject(package);
                    }
                }

                HashPart(content, path, data);

                if (!MpSkinRules.TryReadPngSize(data, out int pngWidth, out int pngHeight) ||
                    !MpSkinRules.TextureSizeOk(pngWidth, pngHeight)) {
                    continue;
                }

                pixels += (long)pngWidth * pngHeight;
                if (!MpSkinRules.TexturePixelsOk(pixels)) {
                    return Reject(package);
                }

                if (!SkinArt.TryDecode(data, name, out var sprite)) {
                    continue;
                }
                map[key] = sprite;
                package.Textures.Add(sprite.texture);
                if (folder == "WoundView" && HasColorPixels(sprite.texture)) {
                    package.ColoredWoundSprites.Add(name);
                }
            }
        } catch (Exception ex) {
            (SpriteReplacerPlugin.Log ?? Plugin.Logger).LogWarning("Skin package failed: " + ex.Message);
            return Reject(package);
        }

        content.TransformFinalBlock(Array.Empty<byte>(), 0, 0);
        package.ContentHash = Hex(content.Hash);
        SkinArt.Link(package.Sprites, package.LeftSprites);
        return package.Sprites.Count == 0 && package.ItemSprites.Count == 0 ? Reject(package) : package;
    }

    internal void Dispose() {
        WearableSkinBinding.ReleaseMap(ItemSprites);
        DisposeSprites(Sprites);
        DisposeSprites(LeftSprites);
        DisposeSprites(ItemSprites);

        ColoredWoundSprites.Clear();

        foreach (Texture2D texture in Textures) {
            if (texture != null) {
                UnityEngine.Object.Destroy(texture);
            }
        }
        Textures.Clear();
    }

    static void DisposeSprites(Dictionary<string, Sprite> map) {
        if (map == null)
            return;
        foreach (Sprite sprite in map.Values) {
            if (!ReferenceEquals(sprite, null)) {
                SkinArt.Forget(sprite);
                if (sprite != null)
                    UnityEngine.Object.Destroy(sprite);
            }
        }
        map.Clear();
    }

    private static MpSkinPackage Reject(MpSkinPackage package) {
        package.Dispose();
        return null;
    }

    private static void AddFolder(ZipArchive zip, string root, string entryFolder) {
        string folder = Path.Combine(root, entryFolder);
        if (!Directory.Exists(folder)) {
            return;
        }

        string[] files = Directory.GetFiles(folder, "*.png");
        Array.Sort(files, StringComparer.Ordinal);

        int dropped = 0;
        System.Text.StringBuilder droppedNames = new System.Text.StringBuilder();
        foreach (string file in files) {
            string name = Path.GetFileNameWithoutExtension(file);
            if (!SkinImporter.IsPackageName(entryFolder, name, supportsLeft: true)) {
                dropped++;
                if (dropped <= 8) {
                    if (droppedNames.Length > 0) {
                        droppedNames.Append(',');
                    }
                    droppedNames.Append(name);
                }
                continue;
            }

            if (!MpSkinRules.EntrySizeOk(new FileInfo(file).Length))
                throw new IOException("Skin PNG exceeds the existing entry limit: " + name);
            Write(zip, entryFolder + "/" + Path.GetFileName(file), File.ReadAllBytes(file));
        }

        if (dropped > 0) {
            SkinTrace.Problem("zip-dropped", "folder=" + entryFolder
                + " dropped=" + dropped
                + " names=" + droppedNames);
        }
    }

    static void Write(ZipArchive zip, string path, byte[] data) {
        using Stream stream = zip.CreateEntry(path).Open();
        stream.Write(data, 0, data.Length);
    }

    private static bool HasColorPixels(Texture2D tex) {
        Color32[] pixels = tex.GetPixels32();
        for (int i = 0; i < pixels.Length; i++) {
            Color32 p = pixels[i];
            if (p.a < 128) {
                continue;
            }

            if (p.r != p.g || p.g != p.b) {
                return true;
            }
        }

        return false;
    }

    private static void HashPart(SHA256 sha, string name, byte[] data) {
        byte[] nameBytes = Encoding.UTF8.GetBytes(name);
        byte[] lengthBytes = BitConverter.GetBytes(data.Length);
        sha.TransformBlock(nameBytes, 0, nameBytes.Length, null, 0);
        sha.TransformBlock(lengthBytes, 0, lengthBytes.Length, null, 0);
        sha.TransformBlock(data, 0, data.Length, null, 0);
    }

    private static bool TryReadLimited(Stream stream, int limit, out byte[] data) {
        using MemoryStream memory = new MemoryStream();
        byte[] buffer = new byte[8192];
        int read;

        while ((read = stream.Read(buffer, 0, buffer.Length)) > 0) {
            if (memory.Length + read > limit) {
                data = null;
                return false;
            }
            memory.Write(buffer, 0, read);
        }

        data = memory.ToArray();
        return true;
    }

    private static string Sanitize(string value) {
        if (string.IsNullOrEmpty(value)) {
            return "remote";
        }

        value = value.Trim();
        return value.Length > 64 ? value.Substring(0, 64) : value;
    }

    internal static string HashHex(byte[] data) {
        using SHA256 sha = SHA256.Create();
        return Hex(sha.ComputeHash(data));
    }

    private static string Hex(byte[] hash) {
        StringBuilder text = new StringBuilder(hash.Length * 2);
        foreach (byte value in hash) {
            text.Append(value.ToString("x2"));
        }

        return text.ToString();
    }
}
