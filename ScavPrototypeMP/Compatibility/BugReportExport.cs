using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Reflection;
using System.Text;
using Steamworks;
using UnityEngine;

namespace Together;

// Local-only bug report. Nothing is uploaded: the player gets a zip they can
// attach to GitHub/Discord themselves.
internal static class BugReportExport
{
    const int SessionTail = 2 * 1024 * 1024;
    const int BepInExTail = 1024 * 1024;
    const int PlayerTail = 2 * 1024 * 1024;

    internal static string Export(string description, bool includeScreenshot = true)
    {
        string logDir = Path.GetDirectoryName(SessionLog.FilePath);
        if (string.IsNullOrEmpty(logDir))
            logDir = Path.Combine(Application.persistentDataPath, "logs");
        Directory.CreateDirectory(logDir);

        string stamp = DateTime.Now.ToString("yyyyMMdd_HHmmss");
        string path = Path.Combine(logDir, $"bug-report_{stamp}.zip");
        for (int i = 1; File.Exists(path); i++)
            path = Path.Combine(logDir, $"bug-report_{stamp}_{i}.zip");

        using (var stream = new FileStream(path, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None))
        using (var zip = new ZipArchive(stream, ZipArchiveMode.Create, false))
        {
            var readme = new StringBuilder();
            readme.AppendLine("Casualties Together — 本地错误报告 / local bug report");
            readme.AppendLine("本文件只在本机生成，不会自动上传。请手动发给作者。");
            readme.AppendLine("This file is local only. Nothing was uploaded; send it manually.");
            readme.AppendLine();
            readme.AppendLine("时间: " + DateTimeOffset.Now.ToString("yyyy-MM-dd HH:mm:ss zzz"));
            readme.AppendLine("版本: " + BuildInfo.MOD_VERSION + " / " + BuildInfo.NETWORK_VERSION);
            readme.AppendLine("游戏: " + Application.version + "  Unity: " + Application.unityVersion);
            readme.AppendLine("PID: " + Process.GetCurrentProcess().Id);
            readme.AppendLine("场景: " + UnityEngine.SceneManagement.SceneManager.GetActiveScene().name);
            readme.AppendLine("网络: " + (Net.IsRunning ? (Net.IsServer ? "host/server" : "client") : "offline"));
            readme.AppendLine("分辨率: " + Screen.width + "x" + Screen.height + " @" + Screen.currentResolution.refreshRate + "Hz");
            readme.AppendLine("系统: " + SystemInfo.operatingSystem);
            readme.AppendLine("CPU: " + SystemInfo.processorType + " (" + SystemInfo.processorCount + " threads)");
            readme.AppendLine("GPU: " + SystemInfo.graphicsDeviceName + " / " + SystemInfo.graphicsDeviceVersion);
            readme.AppendLine("内存: " + SystemInfo.systemMemorySize + " MB");
            readme.AppendLine();

            readme.AppendLine("=== 玩家 / players ===");
            try
            {
                foreach (var player in ScavPlayer.AllPlayers)
                {
                    if (player == null) continue;
                    readme.AppendLine($"- {player.playerName} steam={player.SteamId} id={player.playerId} local={player.IsLocal}");
                }
            }
            catch (Exception ex)
            {
                readme.AppendLine("(player list unavailable: " + ex.GetType().Name + ")");
            }

            readme.AppendLine();
            readme.AppendLine("=== 描述 / description ===");
            readme.AppendLine(string.IsNullOrWhiteSpace(description) ? "(未填写)" : description.Trim());
            readme.AppendLine();

            readme.AppendLine("=== zip 内容 ===");
            readme.AppendLine("session.log — 最近会话日志");
            readme.AppendLine("BepInEx/LogOutput.log — BepInEx 日志");
            readme.AppendLine("Unity/Player.log — 游戏日志");
            readme.AppendLine("screenshot.png — 导出时截图（如果有）");
            readme.AppendLine("metadata.txt — 机器/玩家信息");
            readme.AppendLine();

            WriteText(zip, "README.txt", readme.ToString());
            WriteText(zip, "metadata.txt", readme.ToString());

            AddTail(zip, "session.log", SessionLog.FilePath, SessionTail);
            AddTail(zip, "BepInEx/LogOutput.log", BepInExLogPath(), BepInExTail);
            AddTail(zip, "Unity/Player.log", PlayerLogPath(), PlayerTail);

            if (includeScreenshot)
            {
                try
                {
                    Texture2D texture = ScreenCapture.CaptureScreenshotAsTexture();
                    if (texture != null)
                    {
                        byte[] png = texture.EncodeToPNG();
                        UnityEngine.Object.Destroy(texture);
                        if (png != null && png.Length > 0)
                            WriteBytes(zip, "screenshot.png", png);
                    }
                }
                catch (Exception ex)
                {
                    WriteText(zip, "screenshot-error.txt", ex.GetType().Name + ": " + ex.Message);
                }
            }
        }

        try { GUIUtility.systemCopyBuffer = path; } catch { }
        try { Process.Start(new ProcessStartInfo("explorer.exe", "/select,\"" + path + "\"") { UseShellExecute = true }); } catch { }
        PlayerCamera.main?.DoAlert(Lang.Get("p6_ui_bug-report.done") + "\n" + path);
        return path;
    }

    static string BepInExLogPath()
    {
        string pluginDir = Path.GetDirectoryName(Assembly.GetExecutingAssembly().Location) ?? "";
        return Path.GetFullPath(Path.Combine(pluginDir, "..", "..", "LogOutput.log"));
    }

    static string PlayerLogPath()
    {
        string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        return Path.Combine(local + "Low", "Orsoniks", "CasualtiesUnknown", "Player.log");
    }

    static void AddTail(ZipArchive zip, string entryName, string source, int limit)
    {
        if (string.IsNullOrEmpty(source) || !File.Exists(source)) return;
        try
        {
            using (var input = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            {
                int size = (int)Math.Min(input.Length, limit);
                byte[] bytes = new byte[size];
                input.Position = input.Length - size;
                int read = 0, count;
                while (read < size && (count = input.Read(bytes, read, size - read)) > 0) read += count;
                if (read != size) Array.Resize(ref bytes, read);
                WriteBytes(zip, entryName, bytes);
            }
        }
        catch (Exception ex)
        {
            WriteText(zip, entryName + ".error.txt", ex.GetType().Name + ": " + ex.Message);
        }
    }

    static void WriteText(ZipArchive zip, string name, string text) =>
        WriteBytes(zip, name, new UTF8Encoding(false).GetBytes(text ?? ""));

    static void WriteBytes(ZipArchive zip, string name, byte[] bytes)
    {
        using (var stream = zip.CreateEntry(name, System.IO.Compression.CompressionLevel.Fastest).Open())
            stream.Write(bytes, 0, bytes.Length);
    }
}
