using Newtonsoft.Json;
using System;
using System.IO;
using UnityEngine;

namespace Together;

internal static class AccessPolicyFile {
    internal static T Read<T>(string name) where T : class {
        try {
            string path = Path.Combine(Application.persistentDataPath, name);
            return File.Exists(path) ? JsonConvert.DeserializeObject<T>(File.ReadAllText(path)) : null;
        } catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException) {
            log.warn($"Could not load {name}: {e.Message}");
            return null;
        }
    }

    internal static bool TryWrite<T>(string name, T value) {
        try {
            string path = Path.Combine(Application.persistentDataPath, name);
            string temp = path + ".tmp";
            File.WriteAllText(temp, JsonConvert.SerializeObject(value, Formatting.Indented));
            if (File.Exists(path))
                File.Replace(temp, path, null, true);
            else
                File.Move(temp, path);
            return true;
        } catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException) {
            log.error($"Could not save {name}: {e.Message}");
            return false;
        }
    }
}
