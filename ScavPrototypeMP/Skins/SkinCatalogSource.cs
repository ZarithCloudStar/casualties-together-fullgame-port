using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Net;
using System.Net.Security;
using System.Text;
using System.Threading;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

internal static class SkinCatalogSource {
    const string Origin = "https://casutogether.com";
    internal const string Editor = Origin + "/skineditor/";
    internal sealed class Entry {
        internal int Id, Likes;
        internal string Name, Hash, LocalPath, PreviewPath;
        internal bool IsLocal => LocalPath != null;
    }

    static readonly Encoding Utf8 = new UTF8Encoding(false, true);

    internal static (int Pages, List<Entry> Items) Page(int species, int page, CancellationToken token) {
        var response = Fetch("/api/skins?species=" + SkinCatalogFiles.Species[species] +
            "&page=" + page.ToString(CultureInfo.InvariantCulture), 256 * 1024, "application/json", token);
        using var reader = new JsonTextReader(new StringReader(Utf8.GetString(response.Bytes).TrimStart('\uFEFF'))) { MaxDepth = 16 };
        var root = JObject.Load(reader);
        if (root["items"] is not JArray rows)
            throw new IOException("Catalog response does not contain items.");
        int pages = ReadPositive(root["pages"]);
        var entries = new List<Entry>();
        foreach (var row in rows) {
            if (entries.Count >= 60)
                break;
            if (row is not JObject item)
                continue;
            int id = ReadPositive(item["id"]);
            if (id == 0)
                continue;
            string hash = StringValue(item["sha256"])?.ToLowerInvariant();
            entries.Add(new Entry {
                Id = id,
                Name = StringValue(item["name"]) ?? "#" + id,
                Likes = ReadPositive(item["likes"]),
                Hash = SkinCatalogFiles.IsHash(hash) ? hash : null,
                PreviewPath = StringValue(item["preview"]),
            });
        }
        return (Math.Max(1, Math.Min(100, pages)), entries);
    }

    static int ReadPositive(JToken token) =>
        token?.Type == JTokenType.Integer && int.TryParse(token.ToString(Formatting.None), NumberStyles.None,
            CultureInfo.InvariantCulture, out int parsed) && parsed > 0 ? parsed : 0;

    static string StringValue(JToken token) => token?.Type == JTokenType.String ? token.Value<string>() : null;

    internal static byte[] Thumbnail(Entry entry, CancellationToken token) {
        string path = entry.PreviewPath;
        if (string.IsNullOrWhiteSpace(path))
            path = "/api/skins/" + entry.Id.ToString(CultureInfo.InvariantCulture) + "/preview";
        var uri = OfficialUri(path);
        var cached = CatalogThumbCache.Read(uri);
        (byte[] Bytes, string ETag, bool DigestVerified) response;
        try {
            response = Fetch(uri.AbsoluteUri, MpSkinRules.MaxEntryBytes, "image/png", token, cached.ETag);
        } catch (WebException) when (cached.Bytes != null && !token.IsCancellationRequested) {
            return cached.Bytes;
        }
        if (response.Bytes == null)
            return cached.Bytes;
        if (!CatalogThumbCache.IsPreview(response.Bytes))
            throw new IOException("The catalog preview is not a supported PNG.");
        CatalogThumbCache.Store(uri, response.Bytes, response.ETag);
        return response.Bytes;
    }

    internal static (byte[] Bytes, string Hash) Download(Entry entry, int species, CancellationToken token) {
        if (entry.IsLocal)
            return (SkinCatalogFiles.ReadLocal(entry.LocalPath, species), null);
        if (entry.Hash != null) {
            byte[] cached = SkinCatalogFiles.ReadVerifiedCache(entry.Hash);
            if (cached != null)
                return (cached, entry.Hash);
        }
        var response = Fetch("/api/skins/" + entry.Id.ToString(CultureInfo.InvariantCulture),
            SkinCatalogFiles.MaxSkinBytes, "application/json", token);
        return (response.Bytes, VerifySkin(response.Bytes, entry.Hash, response.DigestVerified));
    }

    internal static string VerifySkin(byte[] bytes, string advertisedHash, bool transferVerified) {
        string actual = MpSkinPackage.HashHex(bytes);
        if (advertisedHash != null && actual != advertisedHash)
            throw new IOException("The downloaded skin failed SHA-256 verification.");
        // The upstream catalog also serves entries without digest metadata. The browser
        // validates their editor JSON and does not put them into the verified cache.
        return advertisedHash != null || transferVerified ? actual : null;
    }

    internal static Uri OfficialUri(string path) {
        var origin = new Uri(Origin);
        if (!Uri.TryCreate(origin, path, out var uri) || uri.Scheme != origin.Scheme ||
            !uri.Host.Equals(origin.Host, StringComparison.OrdinalIgnoreCase) || uri.Port != origin.Port ||
            uri.UserInfo.Length != 0)
            throw new IOException("Catalog URL is outside the official origin.");
        return uri;
    }

    static (byte[] Bytes, string ETag, bool DigestVerified) Fetch(string path, int limit, string contentType,
        CancellationToken token, string etag = null) {
        var request = (HttpWebRequest)WebRequest.Create(OfficialUri(path));
        request.AllowAutoRedirect = false;
        request.ServerCertificateValidationCallback = (_, _, _, errors) => errors == SslPolicyErrors.None;
        request.AutomaticDecompression = DecompressionMethods.None;
        request.Headers[HttpRequestHeader.AcceptEncoding] = "gzip, deflate";
        if (!string.IsNullOrEmpty(etag))
            request.Headers[HttpRequestHeader.IfNoneMatch] = etag;
        request.Timeout = 8000;
        request.ReadWriteTimeout = 4000;
        request.UserAgent = "CasualtiesTogether-SkinBrowser/1.0";
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(12));
        using var abort = timeout.Token.Register(request.Abort);
        HttpWebResponse response;
        try {
            response = (HttpWebResponse)request.GetResponse();
        } catch (WebException ex) when (etag != null && ex.Response is HttpWebResponse cached &&
            cached.StatusCode == HttpStatusCode.NotModified) {
            cached.Dispose();
            return (null, etag, false);
        }

        using (response) {
            string type = response.ContentType?.Split(';')[0].Trim().ToLowerInvariant();
            bool accepted = type == contentType || type == "application/octet-stream" ||
                (contentType == "application/json" && type == "text/plain");
            if (response.StatusCode != HttpStatusCode.OK || !accepted)
                throw new IOException("Unexpected official catalog response.");
            byte[] wire = SkinCatalogFiles.ReadLimited(response.GetResponseStream(), response.ContentLength, limit);
            string digest = ReadDigest(response.Headers["Content-Digest"], true) ??
                ReadDigest(response.Headers["Digest"], false);
            if (digest != null && MpSkinPackage.HashHex(wire) != digest)
                throw new IOException("The official catalog response failed SHA-256 verification.");
            string encoding = response.ContentEncoding?.Trim().ToLowerInvariant();
            byte[] decoded = wire;
            if (!string.IsNullOrEmpty(encoding) && encoding != "identity") {
                using var memory = new MemoryStream(wire, writable: false);
                using Stream decompressed = encoding switch {
                    "gzip" => new GZipStream(memory, CompressionMode.Decompress),
                    "deflate" => new DeflateStream(memory, CompressionMode.Decompress),
                    _ => throw new IOException("Unsupported catalog content encoding."),
                };
                decoded = SkinCatalogFiles.ReadLimited(decompressed, -1, limit);
            }
            return (decoded, response.Headers[HttpResponseHeader.ETag], digest != null);
        }
    }

    static string ReadDigest(string header, bool structured) {
        if (string.IsNullOrEmpty(header) || header.Length > 512)
            return null;
        foreach (string field in header.Split(',')) {
            string value = field.Trim();
            const string prefix = "sha-256=";
            if (!value.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                continue;
            value = value.Substring(prefix.Length);
            if (structured) {
                if (value.Length < 3 || value[0] != ':' || value[value.Length - 1] != ':')
                    return null;
                value = value.Substring(1, value.Length - 2);
            }
            try {
                byte[] raw = Convert.FromBase64String(value);
                return raw.Length == 32 ? BitConverter.ToString(raw).Replace("-", "").ToLowerInvariant() : null;
            } catch (FormatException) {
                return null;
            }
        }
        return null;
    }
}
