using System;
using System.Collections.Concurrent;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using BepInEx.Logging;
using Microsoft.Win32.SafeHandles;

namespace Together;

internal static class DedicatedConsole {
    const int MaxCommands = 64;
    const int MaxLogLines = 256;
    static readonly ConcurrentQueue<string> commands = new();
    static readonly ConcurrentQueue<string> lines = new();
    static int commandCount, logCount, closeRequested;
    static volatile bool open;
    static readonly ManualResetEvent controllerDone = new(false);
    static readonly ConsoleHandler handler = OnConsoleControl;
    static TextReader input;
    static TextWriter output;
    static MirrorListener listener;
    static bool handlerRegistered;

    internal static void Open() {
        if (open) return;
        try {
            if (!RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
                throw new PlatformNotSupportedException("The dedicated console requires Windows.");
            if (GetConsoleWindow() == IntPtr.Zero && !AllocConsole() && GetConsoleWindow() == IntPtr.Zero)
                throw new IOException("Could not attach a dedicated console.");
            input = new StreamReader(OpenDevice("CONIN$", FileAccess.Read));
            output = new StreamWriter(OpenDevice("CONOUT$", FileAccess.Write)) { AutoFlush = true };
            handlerRegistered = SetConsoleCtrlHandler(handler, true);
            if (!handlerRegistered) Plugin.Logger.LogWarning("Dedicated console close handler could not be registered.");
            open = true;
            listener = new MirrorListener();
            Logger.Listeners.Add(listener);
            SetConsoleTitle($"Casualties Dedicated | {DedicatedServer.Profile}");
            new Thread(ReadCommands) { IsBackground = true, Name = "Together dedicated commands" }.Start();
            Write("Commands: status, lobby, new, load, save, say <message>, net-main, stop");
        } catch (Exception ex) {
            Close();
            Plugin.Logger.LogWarning($"Dedicated console unavailable: {ex.Message}");
        }
    }

    static FileStream OpenDevice(string path, FileAccess access) {
        uint mode = access == FileAccess.Read ? 0x80000000u : 0x40000000u;
        var handle = CreateFile(path, mode, 3, IntPtr.Zero, 3, 0, IntPtr.Zero);
        if (handle.IsInvalid) {
            handle.Dispose();
            throw new IOException($"Could not open {path}.");
        }
        try { return new FileStream(handle, access); }
        catch { handle.Dispose(); throw; }
    }

    static void ReadCommands() {
        try {
            while (open) {
                var line = input.ReadLine();
                if (line == null) break;
                if (line.Length > 1024) continue;
                if (Interlocked.Increment(ref commandCount) <= MaxCommands) commands.Enqueue(line);
                else Interlocked.Decrement(ref commandCount);
            }
        } catch (IOException) { }
        catch (ObjectDisposedException) { }
    }

    internal static void Tick() {
        if (Interlocked.Exchange(ref closeRequested, 0) != 0) DedicatedServer.RequestShutdown();
        if (!open) return;
        for (int i = 0; i < 32 && lines.TryDequeue(out var message); i++) {
            Interlocked.Decrement(ref logCount);
            Write(message);
        }
        for (int i = 0; i < 8 && commands.TryDequeue(out var line); i++) {
            Interlocked.Decrement(ref commandCount);
            try { DedicatedServer.RunCommand(line.Trim()); }
            catch (Exception ex) { Write(ex.Message); }
        }
    }

    internal static void Chat(string name, string message) {
        if (open) Write($"{name}: {message}");
    }

    internal static void Write(string value) {
        if (!open) return;
        try {
            var text = value ?? "";
            if (text.Length > 4096) text = text.Substring(0, 4096);
            // Keep a chat line from injecting console control sequences or spoofed log lines.
            output.WriteLine(new string(Array.FindAll(text.ToCharArray(), c => !char.IsControl(c))));
        } catch (IOException) { }
        catch (ObjectDisposedException) { }
    }

    sealed class MirrorListener : ILogListener {
        public void LogEvent(object sender, LogEventArgs e) {
            if (!open) return;
            if (Interlocked.Increment(ref logCount) <= MaxLogLines) lines.Enqueue($"[{e.Level}] {e.Data}");
            else Interlocked.Decrement(ref logCount);
        }
        public void Dispose() { }
    }

    static bool OnConsoleControl(int control) {
        if (control != 0 && control != 1 && control != 2 && control != 5 && control != 6) return false;
        Interlocked.Exchange(ref closeRequested, 1);
        // Windows bounds the time it gives a closing console. Let Unity save
        // on its main thread while the close handler remains alive.
        if (control >= 2) controllerDone.WaitOne(4500);
        return true;
    }

    internal static void Close() {
        open = false;
        if (listener != null) Logger.Listeners.Remove(listener);
        listener = null;
        if (handlerRegistered) SetConsoleCtrlHandler(handler, false);
        handlerRegistered = false;
        // ReadLine can be blocked. Its background thread ends with the process.
        output?.Dispose();
        controllerDone.Set();
    }

    delegate bool ConsoleHandler(int control);
    [DllImport("kernel32.dll")] static extern IntPtr GetConsoleWindow();
    [DllImport("kernel32.dll", SetLastError = true)] static extern bool AllocConsole();
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern bool SetConsoleTitle(string title);
    [DllImport("kernel32.dll", SetLastError = true)] static extern bool SetConsoleCtrlHandler(ConsoleHandler callback, bool add);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern SafeFileHandle CreateFile(string name, uint access, uint share, IntPtr security, uint mode, uint flags, IntPtr template);
}
