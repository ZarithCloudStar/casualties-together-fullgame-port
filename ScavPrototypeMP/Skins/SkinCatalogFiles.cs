using BepInEx;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Together;

// Catalog files never supply a destination name. Only a normalized species and slot reach this class.
internal static class SkinCatalogFiles {
    internal const int MaxSkinBytes = 8 * 1024 * 1024;
    internal static readonly string[] Species = { "expie", "milky", "dune" };
    static readonly object CacheLock = new();
    static string CacheRoot => Path.Combine(Paths.CachePath, "TogetherSkinCatalog");

    internal static string Library(int species) =>
        Path.Combine(SpriteReplacerPlugin.SpritesPath, "Catalog", Species[species]);

    internal static string[] LocalEntries(int species) {
        string root = Library(species);
        CheckPath(root);
        Directory.CreateDirectory(root);
        return Directory.EnumerateFiles(root, "*.json", SearchOption.TopDirectoryOnly)
            .Take(180).OrderBy(path => path, StringComparer.OrdinalIgnoreCase).ToArray();
    }

    internal static byte[] ReadLocal(string path, int species) {
        string root = Path.GetFullPath(Library(species));
        path = Path.GetFullPath(path);
        if (!string.Equals(Path.GetDirectoryName(path), root, StringComparison.OrdinalIgnoreCase) ||
            !string.Equals(Path.GetExtension(path), ".json", StringComparison.OrdinalIgnoreCase))
            throw new IOException("Local catalog path is outside the library.");
        return ReadFile(path, MaxSkinBytes);
    }

    // The caller supplies a digest from authenticated official metadata, never a local sidecar.
    internal static byte[] ReadVerifiedCache(string hash) {
        if (!IsHash(hash))
            return null;
        lock (CacheLock) {
            try {
                string path = Path.Combine(CacheRoot, hash + ".json");
                byte[] bytes = ReadFile(path, MaxSkinBytes);
                return string.Equals(MpSkinPackage.HashHex(bytes), hash, StringComparison.Ordinal) ? bytes : null;
            } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) {
                return null;
            }
        }
    }

    internal static void RememberVerified(string hash, byte[] bytes) {
        if (!IsHash(hash) || bytes.Length > MaxSkinBytes || MpSkinPackage.HashHex(bytes) != hash)
            return;
        lock (CacheLock) {
            string temp = null;
            try {
                string root = CacheRoot;
                CheckPath(root);
                Directory.CreateDirectory(root);
                string final = Path.Combine(root, hash + ".json");
                CheckPath(final);
                temp = Path.Combine(root, Guid.NewGuid().ToString("N") + ".tmp");
                WriteNew(temp, bytes);
                if (File.Exists(final))
                    File.Replace(temp, final, null);
                else
                    File.Move(temp, final);
                temp = null;
                var files = new DirectoryInfo(root).EnumerateFiles("*.json")
                    .Where(f => IsHash(Path.GetFileNameWithoutExtension(f.Name)) && !f.Attributes.HasFlag(FileAttributes.ReparsePoint))
                    .OrderByDescending(f => f.LastWriteTimeUtc).ToArray();
                long total = 0;
                for (int i = 0; i < files.Length; i++) {
                    total += files[i].Length;
                    if (i >= 16 || total > 32L * 1024 * 1024)
                        files[i].Delete();
                }
            } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) {
                log.warn("Skin catalog cache: " + ex.Message);
            } finally {
                if (temp != null)
                    TryDeleteFile(temp);
            }
        }
    }

    internal static bool IsHash(string hash) {
        if (hash == null || hash.Length != 64)
            return false;
        foreach (char c in hash) {
            if (c is not (>= '0' and <= '9' or >= 'a' and <= 'f'))
                return false;
        }
        return true;
    }

    internal static byte[] ReadLimited(Stream stream, long declaredLength, int limit) {
        if (declaredLength == 0 || declaredLength > limit)
            throw new IOException("Catalog entry exceeds the size limit.");
        using var output = new MemoryStream();
        byte[] buffer = new byte[8192];
        int count;
        while ((count = stream.Read(buffer, 0, buffer.Length)) > 0) {
            if (output.Length + count > limit)
                throw new IOException("Catalog entry exceeds the size limit.");
            output.Write(buffer, 0, count);
        }
        if (output.Length == 0 || (declaredLength >= 0 && output.Length != declaredLength))
            throw new IOException("Catalog entry is empty or incomplete.");
        return output.ToArray();
    }

    static byte[] ReadFile(string path, int limit) {
        CheckPath(path);
        using var stream = File.OpenRead(path);
        return ReadLimited(stream, stream.Length, limit);
    }

    internal static void CheckPath(string path) {
        for (string item = Path.GetFullPath(path); item != null; item = Path.GetDirectoryName(item)) {
            try {
                if ((File.GetAttributes(item) & FileAttributes.ReparsePoint) != 0)
                    throw new IOException("Catalog paths cannot use file or directory links.");
            } catch (FileNotFoundException) { }
            catch (DirectoryNotFoundException) { }
        }
    }

    internal static void WriteNew(string path, byte[] bytes) {
        using var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        stream.Write(bytes, 0, bytes.Length);
        stream.Flush(true);
    }

    internal static void TryDeleteFile(string path) {
        try {
            CheckPath(path);
            File.Delete(path);
        } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) {
            log.warn("Skin catalog cleanup: " + ex.Message);
        }
    }
}
