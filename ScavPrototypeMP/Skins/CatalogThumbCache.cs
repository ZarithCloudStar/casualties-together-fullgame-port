using System;
using System.IO;
using System.Linq;
using System.Text;
using BepInEx;
using Together;

// The upstream ETag cache, keyed by the catalog's actual preview URL.
internal static class CatalogThumbCache {
    static readonly object Gate = new();
    static string Root => Path.Combine(Paths.CachePath, "TogetherCatalogPreviews");
    static string Key(Uri uri) => MpSkinPackage.HashHex(Encoding.UTF8.GetBytes(uri.AbsoluteUri));

    internal static bool IsPreview(byte[] bytes) => bytes != null && MpSkinRules.EntrySizeOk(bytes.Length) &&
        MpSkinRules.TryReadPngSize(bytes, out int width, out int height) && width <= 1024 && height <= 1024;

    internal static (byte[] Bytes, string ETag) Read(Uri uri) {
        lock (Gate) {
            try {
                string path = Path.Combine(Root, Key(uri));
                SkinCatalogFiles.CheckPath(path + ".png");
                byte[] bytes;
                using (var file = File.OpenRead(path + ".png"))
                    bytes = SkinCatalogFiles.ReadLimited(file, file.Length, MpSkinRules.MaxEntryBytes);
                if (!IsPreview(bytes))
                    return default;
                string etag = null;
                if (File.Exists(path + ".etag")) {
                    SkinCatalogFiles.CheckPath(path + ".etag");
                    using var file = File.OpenRead(path + ".etag");
                    etag = Encoding.UTF8.GetString(SkinCatalogFiles.ReadLimited(file, file.Length, 512));
                }
                return (bytes, etag);
            } catch (Exception e) when (e is IOException or UnauthorizedAccessException) {
                return default;
            }
        }
    }

    internal static void Store(Uri uri, byte[] png, string etag) {
        if (!IsPreview(png))
            return;
        lock (Gate) {
            try {
                string root = Root;
                SkinCatalogFiles.CheckPath(root);
                Directory.CreateDirectory(root);
                string path = Path.Combine(root, Key(uri));
                SkinCatalogFiles.CheckPath(path + ".png");
                SkinCatalogFiles.CheckPath(path + ".etag");
                File.Delete(path + ".etag");
                File.WriteAllBytes(path + ".png", png);
                if (!string.IsNullOrEmpty(etag) && etag.Length <= 512)
                    File.WriteAllText(path + ".etag", etag);
                var files = new DirectoryInfo(root).EnumerateFiles("*.png")
                    .Where(file => SkinCatalogFiles.IsHash(Path.GetFileNameWithoutExtension(file.Name)) &&
                        !file.Attributes.HasFlag(FileAttributes.ReparsePoint))
                    .OrderByDescending(file => file.LastWriteTimeUtc).ToArray();
                long bytes = 0;
                for (int i = 0; i < files.Length; i++) {
                    bytes += files[i].Length;
                    if (i < 180 && bytes <= 32L * 1024 * 1024)
                        continue;
                    SkinCatalogFiles.TryDeleteFile(Path.ChangeExtension(files[i].FullName, ".etag"));
                    files[i].Delete();
                }
            } catch (Exception e) when (e is IOException or UnauthorizedAccessException) {
                log.warn("Could not cache catalog preview: " + e.Message);
            }
        }
    }
}
