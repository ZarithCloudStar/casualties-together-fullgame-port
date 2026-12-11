using System;
using System.Collections.Concurrent;
using System.IO;
using System.Net;
using System.Text;
using System.Threading;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Together;
using UnityEngine;

// Loopback bridge for the official skin editor. The editor posts a bounded
// JSON payload to 127.0.0.1:27123; this class validates the browser origin,
// parses/validates the skin, and queues the user-visible slot confirmation.
internal static class SkinEditorBridge {
    internal const int Port = 27123;
    const string AllowedOrigin = "https://casutogether.com";
    const string AllowedRefererPrefix = "https://casutogether.com/skineditor";
    const string Prefix = "http://127.0.0.1:27123/";
    const int MaxBodyBytes = 24 * 1024 * 1024;
    const int MaxPending = 4;

    static readonly ConcurrentQueue<PendingImport> Pending = new();
    static HttpListener _listener;
    static Thread _thread;
    static volatile bool _running;

    struct PendingImport {
        public byte[] Bytes;
        public int Species;
        public string Name;
    }

    internal static bool IsRunning => _running && _listener != null && _listener.IsListening;

    internal static void Start() {
        if (_running || DedicatedServer.Active || Plugin.cmd_start__is_dedicated_server)
            return;

        try {
            var listener = new HttpListener();
            listener.Prefixes.Add(Prefix);
            listener.Start();
            _listener = listener;
            _running = true;
            _thread = new Thread(ListenLoop) {
                IsBackground = true,
                Name = "TogetherSkinEditorBridge"
            };
            _thread.Start();
            log.l("Skin editor bridge listening on " + Prefix);
        } catch (Exception ex) {
            _running = false;
            _listener = null;
            log.warn("Skin editor bridge failed to start: " + ex.Message);
        }
    }

    internal static void Stop() {
        _running = false;
        try { _listener?.Stop(); } catch { }
        try { _listener?.Close(); } catch { }
        _listener = null;
        while (Pending.TryDequeue(out _)) { }
    }

    internal static void Tick() {
        while (Pending.TryDequeue(out PendingImport import)) {
            if (!SkinMenuUI.OfferImport(import.Bytes, import.Species, import.Name)) {
                log.warn("Skin editor import rejected or UI unavailable: " + import.Name);
            }
        }
    }

    static void ListenLoop() {
        while (_running && _listener != null) {
            HttpListenerContext ctx;
            try {
                ctx = _listener.GetContext();
            } catch (HttpListenerException) {
                break;
            } catch (ObjectDisposedException) {
                break;
            } catch (Exception ex) {
                if (_running)
                    log.warn("Skin editor bridge accept: " + ex.Message);
                continue;
            }

            try {
                Handle(ctx);
            } catch (Exception ex) {
                try { WriteResponse(ctx.Response, 500, "text/plain", "error: " + ex.Message, null); }
                catch { }
            }
        }
    }

    static void Handle(HttpListenerContext ctx) {
        HttpListenerRequest req = ctx.Request;
        HttpListenerResponse resp = ctx.Response;

        if (!IsLoopback(req)) {
            WriteResponse(resp, 403, "text/plain", "forbidden", null);
            return;
        }

        string origin = req.Headers["Origin"];
        string referer = req.Headers["Referer"];
        string path = req.Url?.AbsolutePath ?? "";

        if (string.Equals(req.HttpMethod, "OPTIONS", StringComparison.OrdinalIgnoreCase)) {
            if (!IsEditorOrigin(origin)) {
                WriteResponse(resp, 403, "text/plain", "forbidden origin", null);
                return;
            }
            WriteCors(resp, origin);
            resp.StatusCode = 204;
            resp.Close();
            return;
        }

        if (string.Equals(path, "/v1/ping", StringComparison.OrdinalIgnoreCase) &&
            string.Equals(req.HttpMethod, "GET", StringComparison.OrdinalIgnoreCase)) {
            WriteResponse(resp, 200, "application/json",
                "{\"ok\":true,\"version\":\"" + EscapeJson(Plugin.FULL_MOD_VERSION) + "\"}",
                IsEditorOrigin(origin) ? AllowedOrigin : null);
            return;
        }

        if (string.Equals(path, "/v1/import-skin", StringComparison.OrdinalIgnoreCase) &&
            string.Equals(req.HttpMethod, "POST", StringComparison.OrdinalIgnoreCase)) {
            if (!IsEditorAllowed(origin, referer, req.Headers["X-Together-Skin-Editor"])) {
                WriteResponse(resp, 403, "text/plain", "forbidden: editor only",
                    IsEditorOrigin(origin) ? AllowedOrigin : null);
                return;
            }

            if (Pending.Count >= MaxPending) {
                WriteResponse(resp, 429, "text/plain", "too many pending imports", AllowedOrigin);
                return;
            }

            if (req.ContentLength64 <= 0 || req.ContentLength64 > MaxBodyBytes) {
                WriteResponse(resp, 413, "text/plain", "payload too large or empty", AllowedOrigin);
                return;
            }

            byte[] raw;
            using (var output = new MemoryStream()) {
                byte[] buffer = new byte[8192];
                int count;
                while ((count = req.InputStream.Read(buffer, 0, buffer.Length)) > 0) {
                    if (output.Length + count > MaxBodyBytes) {
                        WriteResponse(resp, 413, "text/plain", "payload too large", AllowedOrigin);
                        return;
                    }
                    output.Write(buffer, 0, count);
                }
                raw = output.ToArray();
            }

            if (!TryParseImport(raw, out byte[] skinBytes, out int species, out string name, out string error)) {
                WriteResponse(resp, 400, "text/plain", error ?? "bad request", AllowedOrigin);
                return;
            }

            Pending.Enqueue(new PendingImport { Bytes = skinBytes, Species = species, Name = name });
            log.l("Skin editor import queued: \"" + name + "\" species=" + species);
            WriteResponse(resp, 200, "application/json",
                "{\"ok\":true,\"message\":\"Pick a slot in-game\"}", AllowedOrigin);
            return;
        }

        WriteResponse(resp, 404, "text/plain", "not found",
            IsEditorOrigin(origin) ? AllowedOrigin : null);
    }

    static bool TryParseImport(byte[] raw, out byte[] skinBytes, out int species, out string name, out string error) {
        skinBytes = null;
        species = 0;
        name = "skin";
        error = null;
        try {
            JObject root = JObject.Parse(Encoding.UTF8.GetString(raw));
            JToken skin = root["skin"];
            string skinJson;
            if (skin == null) {
                error = "missing skin";
                return false;
            } else if (skin.Type == JTokenType.String) {
                skinJson = skin.Value<string>();
            } else if (skin.Type == JTokenType.Object) {
                skinJson = skin.ToString(Formatting.None);
            } else {
                error = "skin must be object or string";
                return false;
            }

            if (string.IsNullOrEmpty(skinJson)) {
                error = "empty skin";
                return false;
            }

            skinBytes = new UTF8Encoding(false, true).GetBytes(skinJson);
            if (skinBytes.Length > MaxBodyBytes) {
                error = "skin too large";
                return false;
            }

            JToken sp = root["species"];
            if (sp != null) {
                if (sp.Type == JTokenType.Integer)
                    species = Mathf.Clamp(sp.Value<int>(), 0, 2);
                else {
                    string value = sp.Value<string>() ?? "";
                    if (value.Equals("milky", StringComparison.OrdinalIgnoreCase)) species = 1;
                    else if (value.Equals("dune", StringComparison.OrdinalIgnoreCase)) species = 2;
                    else if (value.Equals("expie", StringComparison.OrdinalIgnoreCase) ||
                             value.Equals("experiment", StringComparison.OrdinalIgnoreCase)) species = 0;
                    else if (int.TryParse(value, out int parsed)) species = Mathf.Clamp(parsed, 0, 2);
                }
            }

            // Validate after species has been parsed; the editor's art root is
            // species-specific.
            if (!SkinEditorArtwork.TryReadPayload(skinBytes, species, out _, out error)) {
                error = string.IsNullOrEmpty(error) ? "invalid skin" : error;
                return false;
            }

            string display = root.Value<string>("name");
            if (!string.IsNullOrWhiteSpace(display)) {
                name = SessionLog.OneLine(display).Trim();
                if (name.Length > 72) name = name.Substring(0, 71) + "…";
            }
            return true;
        } catch (Exception ex) {
            error = ex.Message;
            return false;
        }
    }

    static bool IsLoopback(HttpListenerRequest req) {
        try {
            IPEndPoint remote = req.RemoteEndPoint;
            return remote != null && IPAddress.IsLoopback(remote.Address);
        } catch {
            return false;
        }
    }

    static bool IsEditorOrigin(string origin) =>
        string.Equals(origin, AllowedOrigin, StringComparison.Ordinal);

    static bool IsEditorAllowed(string origin, string referer, string editorHeader) {
        if (!IsEditorOrigin(origin))
            return false;
        if (!string.IsNullOrEmpty(referer) &&
            referer.StartsWith(AllowedRefererPrefix, StringComparison.Ordinal))
            return true;
        return string.Equals(editorHeader, "1", StringComparison.Ordinal);
    }

    static void WriteCors(HttpListenerResponse resp, string origin) {
        if (IsEditorOrigin(origin))
            resp.Headers["Access-Control-Allow-Origin"] = AllowedOrigin;
        resp.Headers["Access-Control-Allow-Methods"] = "GET, POST, OPTIONS";
        resp.Headers["Access-Control-Allow-Headers"] = "Content-Type, X-Together-Skin-Editor";
        resp.Headers["Access-Control-Allow-Private-Network"] = "true";
        resp.Headers["Vary"] = "Origin";
    }

    static void WriteResponse(HttpListenerResponse resp, int status, string contentType, string body, string acao) {
        try {
            if (!string.IsNullOrEmpty(acao))
                resp.Headers["Access-Control-Allow-Origin"] = acao;
            resp.Headers["Access-Control-Allow-Private-Network"] = "true";
            resp.Headers["Vary"] = "Origin";
            resp.StatusCode = status;
            resp.ContentType = contentType + "; charset=utf-8";
            byte[] bytes = Encoding.UTF8.GetBytes(body ?? "");
            resp.ContentLength64 = bytes.Length;
            resp.OutputStream.Write(bytes, 0, bytes.Length);
            resp.OutputStream.Close();
        } catch {
            try { resp.Close(); } catch { }
        }
    }

    static string EscapeJson(string value) =>
        (value ?? "").Replace("\\", "\\\\").Replace("\"", "\\\"");
}
