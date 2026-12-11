using System;
using System.Text;

namespace Together;

internal enum ChatChannel { Hidden, Menu, Lobby, World }

internal static class RoomChat {
    const string Prefix = "CTCHAT1:";
    internal const ushort MaxLength = 150;
    static readonly UTF8Encoding Utf8 = new(false, true);

    internal static ChatChannel Channel(bool loading, bool world, bool network, bool lobby) {
        if (loading) return ChatChannel.Hidden;
        if (world) return network ? ChatChannel.World : ChatChannel.Hidden;
        return lobby ? ChatChannel.Lobby : ChatChannel.Hidden;
    }

    static bool Valid(string text) => !string.IsNullOrWhiteSpace(text) && text.Length <= MaxLength &&
        text.IndexOfAny(new[] { '\r', '\n', '\0' }) == -1;

    internal static bool TryEncode(ulong lobby, string text, out byte[] data) {
        data = null;
        if (lobby == 0 || !Valid(text)) return false;
        try { data = Utf8.GetBytes(Prefix + text); }
        catch (EncoderFallbackException) { return false; }
        return true;
    }

    internal static bool TryDecode(byte[] data, int count, out string text) {
        text = null;
        if (data == null || count <= Prefix.Length || count > data.Length || count > Prefix.Length + MaxLength * 3)
            return false;
        for (int i = 0; i < Prefix.Length; i++)
            if (data[i] != Prefix[i]) return false;
        try { text = Utf8.GetString(data, Prefix.Length, count - Prefix.Length); }
        catch (DecoderFallbackException) { return false; }
        return Valid(text);
    }
}
