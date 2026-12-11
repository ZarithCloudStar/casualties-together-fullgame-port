using BepInEx;
using HarmonyLib;
using CasualtiesTogetherUtils;
using LiteNetLib;
using System;
using System.Collections.Generic;
using System.Linq;
using Unity.VisualScripting;
using UnityEngine;

namespace Together;







public class Chat : CasualtiesTogetherSingleton {

public static event Action<ScavPlayer,string> OnPlayerChatMessage;



[SettingDeclarerThingyFloat(0, 1, "setting_chatposx")]
public static float SETTING_posX  = 1;
[SettingDeclarerThingyFloat(0, 1, "setting_chatposy")]
public static float SETTING_posY  = 1;
[SettingDeclarerThingyFloat(0, 3, "setting_chatsizex")]
public static float SETTING_sizeX = 1;
[SettingDeclarerThingyFloat(0, 3, "setting_chatsizey")]
public static float SETTING_sizeY = 1;
[SettingDeclarerThingyFloat(0, 2, "setting_chatscale")]
public static float SETTING_scale = 1;

[SettingDeclarerThingyBool("setting_chatpreview")]
public static bool _DEV_ENABLE_PREVIEW = true;
[SettingDeclarerThingyBool("setting_chatpreviewonside")]
public static bool _DEV_PREVIEW_ON_SIDE = false;

public static bool ALLOW_ME = false;
// Disabling text input must never hide received messages/status history.
internal static bool InputDisabled => Channel == ChatChannel.World && Util.IsWorldGenerated() && Util.IsLocalBodyAlive() &&
!Con._DEV_CHATSPY && !Multiplayer.rules.EnableChatbox;

static ChatChannel Channel => RoomChat.Channel(
#if FULLGAME
    LoadReconnectLoading.BlocksInput,
#else
    false,
#endif
    Util.IsInWorld(), Net.IsRunning, KSteam.IS_IN_LOBBY && KSteam.LobbyId.IsValid());


public static class DefaultChatColors {
public static Color24 Server = Color24.FromHex("#FFC90E");
public static Color24 Kill = Color24.FromHex("#F15058");
}

public static string AddColorTags(Color24 color, string text) {
return $"<color={color.ToHex()}>{text}</color>";
}


static void DoNothing() {

}

public static void ShowChat() {
focustime = Time.realtimeSinceStartupAsDouble;
}

void Start() {

ShowChat();
}

void Update() {


SyncChatChannel();
if (Channel == ChatChannel.World) MedicalChat.RecheckAuditAccess();
if (!ChatVisible) return;

if (scrollbar_area != null) {
if (UnityEngine.Input.GetKeyDown(KeyCode.Mouse0) && UIBullshit.IsCursorInGUIRect((Rect)Chat.scrollbar_area)) {
scrollbar_is_being_interacted = true;
}
}
if (UnityEngine.Input.GetKeyUp(KeyCode.Mouse0)) {
scrollbar_is_being_interacted = false;
}

if (Con.IsConsoleOpen()) {
CHATforceinputfocus = false;
CHAT_textbox_input_focused = false;
} else {
if (!CHAT_textbox_input_focused) {
_preview_distorted_message = "";

if (UnityEngine.Input.GetKeyDown(KeyBinds.GetBind(CoopKeybinds.chat))) {
if (ConsoleScript.instance != null && ConsoleScript.instance.active) {
return;
}

focustime = Time.realtimeSinceStartupAsDouble;
if (InputDisabled) return;

medicalPane = false;
if (Channel == ChatChannel.World) UpdateMessageDistortPreview();
CHAT_textbox_input_focused = true;
CHATforceinputfocus = true;
_chatinput_timer = 2;
}
return;
} else {




}
}


if (Channel == ChatChannel.World && Util.IsLocalBodyAlive() && CHAT_textbox_input_focused && Multiplayer.rules.SpeechImpairedChat && !String.IsNullOrWhiteSpace(CHAT_current_input)) {

_chatinput_timer += Time.deltaTime;

if (_chatinput_changed || _chatinput_timer > 1f) {
UpdateMessageDistortPreview();
}

}

}
public static void UpdateMessageDistortPreview() {
_chatinput_timer = 0;
_chatinput_changed = false;

if (Util.TryGetLocalBody(out var locbody)) {

string preview = DistortPlayerSpeech(locbody, CHAT_current_input);
_preview_distorted_message = ChatItemLinks.Mask(preview, out var links);

if (locbody.TryGetComponent(out NetBody nb)) {
string ggggg = "test";
nb.HearinglossDistortMessage(ScavPlayer.LocalPlayer.netBody, ref _preview_distorted_message, ref ggggg);
}

_preview_distorted_message = ChatItemLinks.Restore(preview, _preview_distorted_message, links);
} else {
_preview_distorted_message = "";
}
}

static string DistortPlayerSpeech(Body body, string message) {
if (!body.conscious || (Multiplayer.rules.MindwipeDisablesChat && body.IsMindwiped()))
return body.talker.DistortString(ChatItemLinks.Render(message, out _));
string masked = ChatItemLinks.Mask(message, out var links);
return ChatItemLinks.Restore(message, body.talker.DistortString(masked), links);
}




public static bool MouseIsInteractingWithScrollbar() {
if (scrollbar_area != null) {
return scrollbar_is_being_interacted;
}
return false;
}

public static bool _DEV_LOG_CHAT = false;

public static bool SHOULD_LOG_CHAT => (_DEV_LOG_CHAT || log.verbose || Con._DEV_CHATSPY);


public static float DEV_CHAT_FULL_WIDTH = 500;
public static float DEV_CHAT_HISTORY_HEIGHT = 250;
public static float DEV_CHAT_TEXTFIELD_HEIGHT = 40;


const string CHAT_TEXTFIELD_CONTROLNAME = "ChatField";

static bool scrollbar_is_being_interacted = false;
static Nullable<Rect> scrollbar_area = null;

static bool mouse_is_in_chat_area = false;
static double focustime = 0;

static bool _chatinput_changed = false;
static float _chatinput_timer = 0;
static string _preview_distorted_message = "";

// Use the same content, style and rectangle width for measuring, painting and item hit testing.
static readonly GUIContent bodyContent = new();
static readonly GUIContent nameContent = new();
static readonly GUIContent tabContent = new();
static GUISkin chatSkin;
static GUIStyle bodyStyle, nameStyle, tabStyle, inputStyle;

static void PrepareChatStyles(float scale) {
    if (chatSkin != GUI.skin || bodyStyle == null) {
        chatSkin = GUI.skin;
        bodyStyle = new GUIStyle(chatSkin.label) {
            alignment = TextAnchor.UpperLeft, wordWrap = true, clipping = TextClipping.Clip,
            fixedHeight = 0, fixedWidth = 0, padding = new RectOffset(),
        };
        nameStyle = new GUIStyle(bodyStyle) { richText = true };
        tabStyle = new GUIStyle(bodyStyle) { richText = false, alignment = TextAnchor.MiddleCenter };
        inputStyle = new GUIStyle(chatSkin.textField) {
            alignment = TextAnchor.MiddleLeft, fixedHeight = 0, fixedWidth = 0, richText = false,
        };
        foreach (var state in new[] { inputStyle.normal, inputStyle.hover, inputStyle.active, inputStyle.focused,
                     inputStyle.onNormal, inputStyle.onHover, inputStyle.onActive, inputStyle.onFocused })
            state.background = null;
    }
    Font face = UIBullshit.FocusedChatFont() ?? chatSkin.label.font ?? chatSkin.font;
    bodyStyle.font = nameStyle.font = tabStyle.font = inputStyle.font = face;
    bodyStyle.fontSize = nameStyle.fontSize = tabStyle.fontSize = inputStyle.fontSize = _GUI_RealChatFontsize;
    int inset = Mathf.Max(2, Mathf.RoundToInt(5 * scale));
    tabStyle.padding.left = tabStyle.padding.right = inset;
    tabStyle.padding.top = tabStyle.padding.bottom = inset;
}

static float IconStep => _GUI_RealChatFontsize + Mathf.Max(2, 4 * UIBullshit.uiScale);

static float ChatIconStrip(ScavPlayer player) {
    if (player == null)
        return 0;
    float width = player.IconAnySmallToLarge != null ? IconStep : 0;
    foreach (var icon in player.KnownUserTagIcons)
        width += IconStep;
    return width;
}

static float MeasureHistory(float width, float gap) {
    float total = 0;
    foreach (var entry in ActiveHistory.JustGiveTheQueue()) {
        nameContent.text = entry.result_nametag;
        entry.iconsWidth = entry.lineOnly ? 0 : Mathf.Min(ChatIconStrip(entry.plr), width * 0.4f);
        entry.nameWidth = entry.lineOnly ? 0 : Mathf.Min(width - entry.iconsWidth, nameStyle.CalcSize(nameContent).x);
        entry.nameHeight = entry.lineOnly ? 0 : Mathf.Ceil(nameStyle.CalcHeight(nameContent, Mathf.Max(1, entry.nameWidth)));
        float nameEnd = entry.iconsWidth + entry.nameWidth + gap;
        bool ownLine = !entry.lineOnly && nameEnd > width * 0.46f;
        entry.bodyOffset = entry.lineOnly || ownLine ? 0 : nameEnd;
        float headerHeight = Mathf.Max(entry.nameHeight, entry.iconsWidth > 0 ? _GUI_RealChatFontsize : 0);
        entry.bodyTop = ownLine ? headerHeight + gap : 0;
        bodyStyle.richText = !entry.lineOnly && entry.rich;
        bodyContent.text = entry.msg;
        entry.bodyHeight = Mathf.Ceil(bodyStyle.CalcHeight(bodyContent, Mathf.Max(1, width - entry.bodyOffset)));
        entry.height = Mathf.Max(headerHeight, entry.bodyTop + entry.bodyHeight) + gap;
        total += entry.height;
    }
    return total;
}

static void DrawChatMessage(ChatMsgContainer entry, Rect clip, float y) {
    if (!entry.lineOnly) {
        float x = 0;
        float size = _GUI_RealChatFontsize;
        void DrawIcon(Texture texture) {
            if (texture != null && x + size <= entry.iconsWidth) {
                GUI.DrawTexture(new Rect(x, y, size, size), texture);
                x += IconStep;
            }
        }
        if (entry.plr != null) {
            foreach (var icon in entry.plr.KnownUserTagIcons)
                DrawIcon(icon.texture);
            DrawIcon(entry.plr.IconAnySmallToLarge);
        }
        nameContent.text = entry.result_nametag;
        GUI.Label(new Rect(entry.iconsWidth, y, entry.nameWidth, entry.nameHeight), nameContent, nameStyle);
    }

    bodyStyle.richText = !entry.lineOnly && entry.rich;
    bodyContent.text = entry.msg;
    var label = new Rect(entry.bodyOffset, y + entry.bodyTop, Mathf.Max(1, clip.width - entry.bodyOffset), entry.bodyHeight);
    GUI.Label(label, bodyContent, bodyStyle);
    ChatItemLinks.DrawLinks(label, clip, bodyContent, bodyStyle, entry.links);
}

public static int _GUI_RealChatFontsize => Mathf.Max(11, UIBullshit.GetCurFontSize(0.82f * SETTING_scale));

static Rect ChatWindow() {
    float scale = SETTING_scale * UIBullshit.uiScale;
    float width = Mathf.Min(Screen.width, Mathf.Max(_GUI_RealChatFontsize * 12, DEV_CHAT_FULL_WIDTH * scale * SETTING_sizeX));
    float inputHeight = Mathf.Max(_GUI_RealChatFontsize * 1.6f, DEV_CHAT_TEXTFIELD_HEIGHT * scale);
    float height = Mathf.Min(Screen.height, Mathf.Max(_GUI_RealChatFontsize * 4, DEV_CHAT_HISTORY_HEIGHT * scale * SETTING_sizeY) + inputHeight);
    return new Rect((Screen.width - width) * SETTING_posX, (Screen.height - height) * SETTING_posY, width, height);
}

static bool PreviewInSettings => !Net.IsRunning && UIMainMenu.IsInSettings() &&
    UIMainMenu.cur_settings_tab == UIMainMenu._chat_setting_tab;
static bool ChatVisible => Channel != ChatChannel.Hidden && (PreviewInSettings || !Con._DEV_HIDEHUD) &&
    SETTING_scale > 0 && SETTING_sizeX > 0 && SETTING_sizeY > 0;

// This query also runs outside OnGUI.
internal static bool WantsGui() {
    if (!ChatVisible)
        return false;
    var window = ChatWindow();
    float hoverPadding = Mathf.Max(16, 35 * UIBullshit.uiScale);
    window.min -= Vector2.one * hoverPadding;
    window.max += Vector2.one * hoverPadding;
    mouse_is_in_chat_area = UIBullshit.IsCursorInGUIRect(window);
    return HasDraftFocus || mouse_is_in_chat_area || Time.realtimeSinceStartupAsDouble - focustime < 5;
}

internal static void _GUI_DrawChat() {
    SyncChatChannel();
    if (!ChatVisible) {
        CHATforceinputfocus = CHAT_textbox_input_focused = false;
        scrollbar_area = null;
        return;
    }
    if (!WantsGui()) {
        scrollbar_area = null;
        return;
    }
    ChatItemLinks.BeginGui();
    if (Channel == ChatChannel.World) MedicalChat.RecheckAuditAccess();
    float scale = SETTING_scale * UIBullshit.uiScale;
    PrepareChatStyles(scale);
    Rect window = ChatWindow();
    if (window.Contains(Event.current.mousePosition))
        ShowChat();

    ChatItemLinks.TrackTarget(window);
    float inputHeight = Mathf.Max(inputStyle.lineHeight + inputStyle.padding.vertical, DEV_CHAT_TEXTFIELD_HEIGHT * scale);
    var input = new Rect(window.x, window.yMax - inputHeight, window.width, inputHeight);
    var history = Rect.MinMaxRect(window.x, window.y, window.xMax, input.y);
    Rect tabRow = default;
    if (Channel == ChatChannel.World) {
        float half = window.width * 0.5f;
        tabContent.text = Lang.Get("p6_chat_tab");
        float leftHeight = tabStyle.CalcHeight(tabContent, half);
        tabContent.text = Lang.Get("p6_chat_med_tab") + " *";
        float tabs = Mathf.Ceil(Mathf.Max(leftHeight, tabStyle.CalcHeight(tabContent, half)));
        tabRow = new Rect(window.x, window.y, window.width, tabs);
        DrawChatTabs(tabRow);
        history.yMin += tabs;
        if (medicalPane)
            history.yMax = window.yMax;
    }
    if (!medicalPane) {
        DrawChatInput(input);
        DrawSpeechPreview(input, ref history);
    }

    if (history.height <= 0) {
        scrollbar_area = null;
        return;
    }
    UIBullshit._GUI_9SlicePanel(history, 1, 0.65f, false, UIBullshit.unscaled_uiBlockNano);
    float inset = Mathf.Min(Mathf.Max(2, 5 * scale), history.height * 0.25f);
    history.min += Vector2.one * inset;
    history.max -= Vector2.one * inset;
    float gap = Mathf.Max(2, 4 * scale);
    float total = MeasureHistory(history.width, gap);
    if (total > history.height) {
        float width = Mathf.Max(8, GUI.skin.verticalScrollbar.fixedWidth);
        var scrollbar = new Rect(history.xMax - width, history.y, width, history.height);
        scrollbar_area = scrollbar;
        history.xMax = Mathf.Max(history.x + 1, scrollbar.x - gap);
        total = MeasureHistory(history.width, gap);
        ActiveScroll = GUI.VerticalScrollbar(scrollbar, Mathf.Clamp(ActiveScroll, 0, total - history.height), history.height, total, 0);
    } else {
        ActiveScroll = 0;
        scrollbar_area = null;
    }

    GUI.BeginGroup(history);
    try {
        var clip = new Rect(0, 0, history.width, history.height);
        float y = clip.yMax + ActiveScroll;
        var queue = ActiveHistory.JustGiveTheQueue();
        for (int i = queue.Count - 1; i >= 0; i--) {
            var entry = queue.ElementAt(i);
            y -= entry.height;
            if (y + entry.height <= 0)
                break;
            if (y < clip.yMax)
                DrawChatMessage(entry, clip, y);
        }
    } finally {
        GUI.EndGroup();
    }
    if (!medicalPane)
        ChatItemLinks.DrawTooltip(bodyStyle);
    if (tabRow.width > 0 && Event.current.type == EventType.Repaint && ChatItemLinks.CanInteract)
        DrawShortcutHint(tabRow);
}

static void DrawShortcutHint(Rect tabs) {
    if (!new Rect(tabs.x, tabs.y, tabs.width * 0.5f, tabs.height).Contains(Event.current.mousePosition))
        return;
    bodyStyle.richText = false;
    bodyContent.text = Lang.Get("p6_chat_item_shortcut");
    float pad = 6 * Mathf.Max(1, UIBullshit.uiScale);
    float width = Mathf.Min(Screen.width, tabs.width);
    float height = Mathf.Ceil(bodyStyle.CalcHeight(bodyContent, Mathf.Max(1, width - pad * 2))) + pad * 2;
    float y = tabs.y >= height ? tabs.y - height : tabs.yMax;
    var box = new Rect(tabs.x, Mathf.Clamp(y, 0, Mathf.Max(0, Screen.height - height)), width, height);
    UIBullshit._GUI_9SlicePanel(box, 1, 0.95f, false, UIBullshit.unscaled_uiBlockNano);
    box.min += Vector2.one * pad;
    box.max -= Vector2.one * pad;
    GUI.Label(box, bodyContent, bodyStyle);
}

static void DrawChatInput(Rect input) {
    bool canType = !InputDisabled && !Con.IsConsoleOpen() &&
        (Channel != ChatChannel.World || !UIMainMenu.IsOpen() || PreviewInSettings);
    if (!canType) {
        CHATforceinputfocus = CHAT_textbox_input_focused = false;
        if (GUI.GetNameOfFocusedControl() == CHAT_TEXTFIELD_CONTROLNAME)
            GUI.FocusControl("");
    }
    UIBullshit._GUI_9SlicePanel(input, 1, 0.65f, false, UIBullshit.unscaled_uiBlockNano);
    if (!canType || !HasDraftFocus) {
        var caption = new Rect(input);
        caption.xMin += inputStyle.padding.left;
        caption.xMax -= inputStyle.padding.right;
        tabContent.text = InputDisabled ? Lang.Get("p6_chat_disabled") :
            string.IsNullOrEmpty(CHAT_current_input) ? string.Format(Lang.Get("chat_keybind"), KeyBinds.GetBindName(CoopKeybinds.chat)) :
            CHAT_current_input;
        GUI.Label(caption, tabContent, tabStyle);
        if (!canType || Event.current.type != EventType.MouseDown ||
            Event.current.button != 0 || !input.Contains(Event.current.mousePosition))
            return;
        CHATforceinputfocus = true;
    }

    if (HasDraftFocus && Event.current.type == EventType.KeyDown) {
        switch (Event.current.keyCode) {
            case KeyCode.UpArrow:
            case KeyCode.DownArrow:
                if (ActiveDraftHistory.Count > 0) {
                    int step = Event.current.keyCode == KeyCode.UpArrow ? -1 : 1;
                    MyMessageLog_Index = Mathf.Clamp(MyMessageLog_Index + step, 0, ActiveDraftHistory.Count - 1);
                    CHAT_current_input = ActiveDraftHistory.ElementAt(MyMessageLog_Index);
                    _chatinput_changed = true;
                }
                Event.current.Use();
                break;
            case KeyCode.Return:
            case KeyCode.KeypadEnter:
                if (!string.IsNullOrEmpty(CHAT_current_input))
                    OnEnteredUserMessage();
                goto case KeyCode.Escape;
            case KeyCode.Escape:
                CHATforceinputfocus = CHAT_textbox_input_focused = false;
                GUI.FocusControl("");
                Event.current.Use();
                break;
        }
    }

    GUI.SetNextControlName(CHAT_TEXTFIELD_CONTROLNAME);
    string draft = GUI.TextField(input, CHAT_current_input, MAX_MESSAGE_LENGTH, inputStyle);
    if (draft != CHAT_current_input) {
        CHAT_current_input = draft;
        _chatinput_changed = true;
    }
    // Give the control an ID before requesting focus after a world click or chat hotkey.
    if (CHATforceinputfocus) {
        GUI.FocusControl(CHAT_TEXTFIELD_CONTROLNAME);
        if (GUI.GetNameOfFocusedControl() == CHAT_TEXTFIELD_CONTROLNAME)
            CHATforceinputfocus = false;
    }
    CHAT_textbox_input_focused = GUI.GetNameOfFocusedControl() == CHAT_TEXTFIELD_CONTROLNAME;
    if (CHAT_textbox_input_focused) {
        ShowChat();
    } else if (string.IsNullOrEmpty(CHAT_current_input)) {
        var label = new Rect(input);
        label.xMin += inputStyle.padding.left;
        label.xMax -= inputStyle.padding.right;
        bodyStyle.richText = false;
        GUI.Label(label, string.Format(Lang.Get("chat_keybind"), KeyBinds.GetBindName(CoopKeybinds.chat)), bodyStyle);
    }
}

static void DrawSpeechPreview(Rect input, ref Rect history) {
    if (Channel != ChatChannel.World || !_DEV_ENABLE_PREVIEW || !HasDraftFocus || !Util.IsLocalBodyAlive() || !Multiplayer.rules.SpeechImpairedChat ||
        string.IsNullOrWhiteSpace(CHAT_current_input) || CHAT_current_input.StartsWith("/") ||
        string.IsNullOrWhiteSpace(_preview_distorted_message) || _preview_distorted_message == CHAT_current_input)
        return;

    float inset = Mathf.Max(3, 5 * SETTING_scale * UIBullshit.uiScale);
    bodyStyle.richText = false;
    bodyContent.text = Lang.Get("chat_preview") + ChatItemLinks.Render(_preview_distorted_message, out _);
    float height = Mathf.Ceil(bodyStyle.CalcHeight(bodyContent, Mathf.Max(1, input.width - inset * 2))) + inset * 2;
    var preview = new Rect(input.x, input.y - height, input.width, height);
    if (_DEV_PREVIEW_ON_SIDE) {
        preview.x += SETTING_posX > 0.5f ? -input.width : input.width;
        preview.y = input.yMax - height;
    } else {
        history.yMax = Mathf.Max(history.y, preview.y);
    }
    UIBullshit._GUI_9SlicePanel(preview, 1, 0.65f, false, UIBullshit.unscaled_uiBlockNano);
    preview.min += Vector2.one * inset;
    preview.max -= Vector2.one * inset;
    GUI.Label(preview, bodyContent, bodyStyle);
}

public class ChatMsgContainer {
public ScavPlayer plr;
public string name;
public string tag;
public string msg;
public string result_nametag;
public string result_nametag_sanitized;
public bool rich;
internal bool lineOnly;
internal bool medicalAuditOnly;
internal List<ChatItemLinks.Span> links;
//public string result;
//public string result_sanitized;
internal float iconsWidth, nameWidth, nameHeight, bodyOffset, bodyTop, bodyHeight, height;
public ChatMsgContainer(in ScavPlayer plr, in string tag, string s, in bool rich = false) {
this.plr = plr;

this.rich = rich;
//if (!rich) s = Multiplayer.SanitizeRichText(s);

msg = s;
this.tag = tag;
this.name = plr.playerName;
Compile();
}
public ChatMsgContainer(in string name, in string tag, string s, in bool rich = false) {
this.rich = rich;
//if (!rich) s = Multiplayer.SanitizeRichText(s);
msg = s;
this.tag = tag;
this.name = name;
Compile();
}
public void Compile() {
string nnnnnn = "";
if (plr != null) {
nnnnnn = TagName($"<color=#{ColorUtility.ToHtmlStringRGB(plr.playerColor)}>{name}</color>", tag, true);
} else {
nnnnnn = TagName(name, tag, true);
}
result_nametag = $"[{nnnnnn}]: ";
result_nametag_sanitized = Multiplayer.SanitizeRichText(result_nametag); ;
//result = $"[{nnnnnn}]: {msg}";
//result_sanitized = Multiplayer.SanitizeRichText(result);
}

internal void ReadItemLinks() {
msg = ChatItemLinks.Render(msg, out links, addIcons: true);
}

internal static ChatMsgContainer MedicalLine(string line, bool auditOnly) =>
new ChatMsgContainer("", null, line) { lineOnly = true, medicalAuditOnly = auditOnly, result_nametag = "" };
}


internal static MaxCapacityQueue<string> MyMessageLog = new(20);
internal static int MyMessageLog_Index = 0;

internal const int MAX_MESSAGES_HISTORY_COUNT = 100;
private static MaxCapacityQueue<ChatMsgContainer> CHAT_LOG = new(MAX_MESSAGES_HISTORY_COUNT);
static readonly MaxCapacityQueue<ChatMsgContainer> LobbyHistory = new(MAX_MESSAGES_HISTORY_COUNT);
static readonly MaxCapacityQueue<ChatMsgContainer> MenuHistory = new(MAX_MESSAGES_HISTORY_COUNT);
static readonly MaxCapacityQueue<string> MenuDraftHistory = new(20), LobbyDraftHistory = new(20);
static ChatChannel lastChannel;
static ulong historyLobby;
static float lobbyScroll, menuScroll;
private static string CHAT_current_input = "";
private static float CHATScrollPosition;
static bool medicalPane, medicalUnread;
static float medicalScroll;
static MaxCapacityQueue<ChatMsgContainer> ActiveHistory => Channel switch {
    ChatChannel.Lobby => LobbyHistory,
    ChatChannel.Menu => MenuHistory,
    _ => medicalPane ? MedicalChat.History : CHAT_LOG
};
static MaxCapacityQueue<string> ActiveDraftHistory => Channel switch {
    ChatChannel.Lobby => LobbyDraftHistory,
    ChatChannel.Menu => MenuDraftHistory,
    _ => MyMessageLog
};
static float ActiveScroll {
get => Channel switch {
    ChatChannel.Lobby => lobbyScroll,
    ChatChannel.Menu => menuScroll,
    _ => medicalPane ? medicalScroll : CHATScrollPosition
};
set {
    if (Channel == ChatChannel.Lobby) lobbyScroll = value;
    else if (Channel == ChatChannel.Menu) menuScroll = value;
    else if (medicalPane) medicalScroll = value;
    else CHATScrollPosition = value;
}
}
public static bool CHAT_textbox_input_focused = false;
public static bool CHATforceinputfocus = false;

static void SelectLobby(ulong lobby) {
    if (historyLobby == lobby) return;
    historyLobby = lobby;
    LobbyHistory.Clear();
    LobbyDraftHistory.Clear();
    lobbyScroll = 0;
}

static void SyncChatChannel() {
    var current = Channel;
    ulong lobby = KSteam.IS_IN_LOBBY ? KSteam.LobbyId.m_SteamID : 0;
    bool changedLobby = historyLobby != lobby;
    SelectLobby(lobby);
    if (lastChannel == current && !(changedLobby && current == ChatChannel.Lobby)) return;
    lastChannel = current;
    CHAT_current_input = "";
    CHAT_textbox_input_focused = CHATforceinputfocus = false;
    scrollbar_area = null;
    medicalPane = false;
    MyMessageLog_Index = ActiveDraftHistory.Count;
}

internal static void ReceiveLobbyMessage(ulong lobby, string sender, string message) {
    SyncChatChannel();
    SelectLobby(lobby);
    // Lobby messages are plain text. The name style is shared with rich world chat.
    LobbyHistory.Enqueue(new ChatMsgContainer(Multiplayer.SanitizeRichText(sender), null, message));
    lobbyScroll = 0;
    if (Channel == ChatChannel.Lobby) ShowChat();
}

static void DrawChatTabs(Rect row) {
    var talk = new Rect(row.x, row.y, row.width * 0.5f, row.height);
    var medical = new Rect(talk.xMax, row.y, row.width - talk.width, row.height);
    Color original = GUI.color;
    bool interact = ChatItemLinks.CanInteract;
    try {
        GUI.color = medicalPane ? original * new Color(0.62f, 0.62f, 0.62f) : original;
        if (interact ? GUI.Button(talk, GUIContent.none) : false)
            medicalPane = false;
        else if (!interact)
            GUI.Box(talk, GUIContent.none);
        tabContent.text = Lang.Get("p6_chat_tab");
        GUI.Label(talk, tabContent, tabStyle);

        GUI.color = medicalPane ? original : original * new Color(0.62f, 0.62f, 0.62f);
        if (interact ? GUI.Button(medical, GUIContent.none) : false) {
            medicalPane = true;
            medicalUnread = false;
            CHAT_textbox_input_focused = CHATforceinputfocus = false;
            GUI.FocusControl("");
        } else if (!interact) {
            GUI.Box(medical, GUIContent.none);
        }
        tabContent.text = Lang.Get("p6_chat_med_tab") + (medicalUnread && !medicalPane ? " *" : "");
        GUI.Label(medical, tabContent, tabStyle);
    } finally {
        GUI.color = original;
    }
}

internal static void OnMedicalMessage() {
focustime = Math.Max(focustime, Time.realtimeSinceStartupAsDouble - 2.1f);
medicalScroll = 0;
if (!medicalPane) medicalUnread = true;
}

internal static void OnMedicalAuditRevoked() {
medicalScroll = 0;
medicalUnread = false;
}

internal static void ResetSessionHistory() {
MedicalChat.Reset();
ChatItemLinks.Reset();
foreach (var entry in CHAT_LOG.JustGiveTheQueue())
entry.links = null;
medicalPane = medicalUnread = false;
medicalScroll = 0;
CHAT_current_input = "";
MyMessageLog.Clear();
MyMessageLog_Index = 0;
CHAT_textbox_input_focused = CHATforceinputfocus = false;
}

internal static bool HasDraftFocus => CHAT_textbox_input_focused || CHATforceinputfocus;

internal static bool CanInsertItemLink => Channel == ChatChannel.World && ChatVisible && !InputDisabled && ChatItemLinks.CanInteract &&
!CHAT_current_input.StartsWith("/", StringComparison.Ordinal);

internal static bool TryInsertItemLink(Item item) {
if (!CanInsertItemLink || !ChatItemLinks.TryToken(item, out string token))
return false;
string separator = CHAT_current_input.Length == 0 || char.IsWhiteSpace(CHAT_current_input[CHAT_current_input.Length - 1]) ? "" : " ";
if (CHAT_current_input.Length + separator.Length + token.Length > MAX_MESSAGE_LENGTH)
return false;
CHAT_current_input += separator + token;
medicalPane = false;
CHAT_textbox_input_focused = CHATforceinputfocus = _chatinput_changed = true;
ShowChat();
return true;
}


public static void OnLogMessage() {
focustime = Math.Max(focustime, Time.realtimeSinceStartupAsDouble - 2.1f);
CHATScrollPosition = 0;
}
public static void LogMessage(string plrname, string msg, in bool richtext = false) {
var msgContainer = new ChatMsgContainer(plrname, null, msg, richtext);
CHAT_LOG.Enqueue(msgContainer);
OnLogMessage();
}

static void LogPlayerMessage(ChatMsgContainer message) {
message.ReadItemLinks();
CHAT_LOG.Enqueue(message);
OnLogMessage();
}

public const string NAMELABEL_LOCALSYSTEM = "*SYSTEM*";
public const string NAMELABEL_SERVER = "*SERVER*";


static private bool CheckForCommandInMessageInput() {

var splited = new List<string>(CHAT_current_input.Trim().TrimStart("/").Split(' '));
if (splited[0] == ("?") || splited[0] == ("help")) {

LogMessage(NAMELABEL_LOCALSYSTEM, "Main commands:" +
"\n/[console command] // run a console command" +
"\n/clear // clear chat history" +
"\n/team [message] // team message (If teams are enabled)" +
"\n/whisper [plr] [message] // whisper" +
$"\n{Lang.Get("p6_chat_item_help")}" +
$"\n// Use console for console commands. ({KeyBinds.GetBindName("console")})"
);

return true;
} else {

var cmdname = splited[0];
if (cmdname == "clear") {
CHAT_LOG.Clear();
} else if(cmdname == "team" || cmdname == "t") {

var msg = String.Join(" ", splited.Skip(1));
if (!InputVerifyChatMessage(msg)) return true;

var teammates = new List<ScavPlayer>();
if (ScavPlayer.LocalPlayer != null) {
teammates = ScavPlayer.LocalPlayer.GetTeamPlayers();
}
if (ScavPlayer.LocalPlayer == null || !Multiplayer.rules.Teams || (teammates.Count <= 1)) {
LogMessage(NAMELABEL_LOCALSYSTEM, $"You don't have a team.");
} else {
Client_SendChatMessage(msg, true);
}
} else if (cmdname == "whisper" || cmdname == "w") {

if (splited.Count < 3) return true;
var msg = String.Join(" ", splited.Skip(2));
if (!InputVerifyChatMessage(msg)) return true;

if (ScavPlayer.LocalPlayer != null) {
var targetplr = Con.GetPlayersForCommand(splited[1], ScavPlayer.LocalPlayer, true, true);
if (targetplr != null && targetplr.Count > 0) {
Client_SendChatMessage(msg, false, true, targetplr[0].playerId);
}
} else {
var targetplr = Con.GetPlayersForCommand(splited[1], ScavPlayer.LocalPlayer, true, true);
if (targetplr != null && targetplr.Count > 0) {
Server_ChatAnnouncement("SERVER", Lang.MarkMsgAsLocaleKey("plr_chattag_whisper"), msg, new List<knetid> { targetplr[0].playerId });
}
}
} else if (cmdname == "me") {
return false;
} else {
var cmd = ConsoleScript.SearchExact(cmdname);
if (cmd != null && false) {
LogMessage(NAMELABEL_LOCALSYSTEM, cmdname);
} else {
LogMessage(NAMELABEL_LOCALSYSTEM, $"Unknown command: {cmdname}");
}
}


return true;
}

return false;
}



public static void OnEnteredUserMessage(string text) {
CHAT_current_input = text;
OnEnteredUserMessage();
}
static void OnEnteredUserMessage() {
if (Channel == ChatChannel.Hidden) return;
if (Channel == ChatChannel.World) {
    if (!CHAT_current_input.StartsWith("/") || !CheckForCommandInMessageInput())
        SendChatMessage(CHAT_current_input);
} else if (CHAT_current_input.Trim() == "/clear") {
    ActiveHistory.Clear();
} else {
    SendChatMessage(CHAT_current_input);
}

_chatinput_changed = true;

if (!ActiveDraftHistory.Contains(CHAT_current_input)) {
ActiveDraftHistory.Enqueue(CHAT_current_input);
}
MyMessageLog_Index = ActiveDraftHistory.Count;

CHAT_current_input = "";
}



internal const ushort MAX_MESSAGE_LENGTH = RoomChat.MaxLength;

public static bool ValidateChatMessage(in string msg) {
if (msg == null || msg.Contains('\r') || msg.Contains('\0')) {
return false;
}
if (msg.Length > MAX_MESSAGE_LENGTH) {
return false;
}
return true;
}
public static bool CharCanBeReplacedWithBlank(in char c) {
return !(char.IsWhiteSpace(c) || c == '?' || c == '!' || c == '.' || c == '-');
}

// 3 is the upstream broadcast medical string. This branch uses a targeted typed record.
internal const byte PrivateMedicalMessageType = 4;
enum MessageType :byte {
PlayerMessage,
ServerAnnouncement,
ServerAnnouncementCustomName,
PrivateMedicalEvent = PrivateMedicalMessageType
}


public static string TagName(string name, string tag, bool rich = false) {
if (!String.IsNullOrWhiteSpace(tag)) {
Lang.MsgTryParse(ref tag);
if (!rich) {
tag = Multiplayer.SanitizeRichText(tag);
}
name = $"*{tag}* {name}";
}
return name;
}
public static string TagNameMask(string name, string tag, bool showName = false) {
if (!String.IsNullOrWhiteSpace(tag)) {
Lang.MsgTryParse(ref tag);
if (showName) {
tag = Multiplayer.SanitizeRichText(tag);
name = $"<color=#00000000>*{tag}* </color>{name}";
} else {
name = $"*{tag}* <color=#00000000>{name}</color>";
}
}
return name;
}


[ClientReceiver((byte)NetmsgId.CLIENT_ChatMessage, false)]
static void Client_ChatMessageReceive(knetid sender, LiteNetLib.Utils.NetDataReader reader) {

// Read the data
reader.Get(out byte msgType______________);
MessageType msgType = (MessageType)msgType______________;


switch (msgType) {
case MessageType.PlayerMessage: {

reader.Get(out knetid speakerId);
reader.Get(out string tag);
reader.Get(out string msg);
if (!ValidateChatMessage(msg)) return;

string plrname = speakerId.ToString();


if (ScavPlayer.TryGetPlayerFromClientId(speakerId, out var plr)) {
plrname = plr.playerName;

if (plr.IsAlive()) {
Talker_Talk_MultiplayerPatch.ForceNoSpeechImpairment(plr.body.talker, ChatItemLinks.Render(msg, out _), true);
}
}

if (Net.IsClient) {
try {
OnPlayerChatMessage?.Invoke(plr, msg);
} catch (Exception e) {
log.error("CLIENT: OnPlayerChatMessage: " + e.ToString());
}
}



if (Net.IsClient && SHOULD_LOG_CHAT) Plugin.log.LogInfo(log.do_timestamp($"CLIENT: CHAT PLAYER MESSAGE: {plrname}: {msg}"));

var will_show_this_in_history = true;

if (
will_show_this_in_history
) {
Util.PlayUISound(PlayerCamera.UISoundType.MiniClick,0.95f,0.3f);

LogPlayerMessage(
plr != null ?
new ChatMsgContainer(plr, tag, msg, false) :
new ChatMsgContainer(plrname, tag, msg, false)
);
}


break;
}
case MessageType.ServerAnnouncement: {

reader.Get(out string msg);

Lang.MsgTryParse(ref msg);

if (Net.IsClient && SHOULD_LOG_CHAT) Plugin.log.LogInfo($"CLIENT: SERVER ANNOUNCEMENT MESSAGE: {msg}");

Util.PlayUISound(PlayerCamera.UISoundType.MiniClick, 0.86f, 0.9f);
LogMessage(NAMELABEL_SERVER, msg,true);

break;
}
case MessageType.ServerAnnouncementCustomName: {

reader.Get(out string name);
reader.Get(out string tag);
reader.Get(out string msg);


if (Net.IsClient && SHOULD_LOG_CHAT) Plugin.log.LogInfo($"CLIENT: SERVER NAMED MESSAGE: {name}: {msg}");

Lang.MsgTryParse(ref msg);

Util.PlayUISound(PlayerCamera.UISoundType.MiniClick, 0.95f, 0.7f);
LogMessage(TagName(name,tag), msg, true);

break;
}

case MessageType.PrivateMedicalEvent:
MedicalChat.Receive(reader);
break;

default: {

//TODO error msg
break;
}
}


}





[ServerReceiver((byte)NetmsgId.SERVER_PlayerChatMessageSend)]
static void Server_PlayerChatMessageSend(knetid clientId, LiteNetLib.Utils.NetDataReader reader) {

reader.Get(out bool only_for_team);
reader.Get(out bool whisper);
reader.Get(out knetid whisperTargetPlrId);
reader.Get(out string message);

if (String.IsNullOrWhiteSpace(message)) { // they said nothing, do nothing
return;
}

if (ScavPlayer.TryGetPlayerFromClientId(clientId, out var yapper) ) {
if (!Multiplayer.rules.EnableChatbox && Util.IsWorldGenerated() && yapper.body != null && yapper.body.alive) return;

if (yapper.server_mute_tc) {

var writer = Net.CreateWriter(NetmsgId.CLIENT_ChatMessage);
writer.Put((byte)MessageType.ServerAnnouncement);
writer.Put("You're muted by the server!");
Net.Server_SendToClients(DeliveryMethod.Unreliable, writer, yapper.playerId);

return;
}

if (!ValidateChatMessage(message)) {
yapper.Server_DoAlertSingle("SERVER: Invalid chat message.",false);
return;
}
if (  SHOULD_LOG_CHAT) Plugin.log.LogInfo($"SERVER: \"{yapper}\" CHAT MESSAGE: {message}");
if (DedicatedServer.Active) DedicatedConsole.Chat(yapper.playerName, message);

try {
OnPlayerChatMessage?.Invoke(yapper, message);
} catch (Exception e) {
log.error("SERVER: OnPlayerChatMessage: " + e.ToString());
}


var chatspy = Con._DEV_CHATSPY;
var forceseelocally = chatspy || Net.IsDedicatedServer;


var yappertag = "";
if (yapper.IsDead()) {
yappertag = Lang.MarkMsgAsLocaleKey("plr_chattag_dead");
}


// if spy is enabled, always route unfiltered message to myself
if (forceseelocally) {
LogPlayerMessage(new ChatMsgContainer(yapper, yappertag, message));
}

// make speech impairment effect on the message
if (yapper.IsAlive() && Multiplayer.rules.SpeechImpairedChat) {
message = DistortPlayerSpeech(yapper.body, message);
}

// still visualise the message for myself
if (forceseelocally) {
yapper.body?.talker?.ForceNoSpeechImpairment(ChatItemLinks.Render(message, out _), true);
}

var targetlisteners = ScavPlayer.AllPlayers.ToList();
if (only_for_team) {
targetlisteners = yapper.GetTeamPlayers();
yappertag = $"<color={yapper.playerColor.ToHex()}><key:plr_chattag_team></color>";
}
ScavPlayer whisperTargetPlr = null;
if (whisper) {
if (!ScavPlayer.TryGetPlayerFromClientId(whisperTargetPlrId, out whisperTargetPlr)) {
yapper.Server_DoAlertSingle("SERVER: Invalid chat message. (Whisper player not found?)", false);
return;
}
targetlisteners = new List<ScavPlayer> { whisperTargetPlr, yapper };
yappertag = "<key:plr_chattag_whisper>";// Lang.MarkMsgAsLocaleKey("plr_chattag_whisper");
}


foreach (var plr in targetlisteners) {

if (chatspy && plr.IsLocal) {
continue;
}

var individualmessage = message;
var individualtag = yappertag;

if (plr == yapper) {
if (whisper) {
individualtag = $"{individualtag} <key:plr_chat_to> <plr:{whisperTargetPlr.playerId}>";
}
} else {
if (Util.IsWorldGenerated()) {

if (!yapper.CanCommunicateWith_TextChat(plr)) {
continue;
}


// distort the message even more
if (plr.IsAlive()) {
string masked = ChatItemLinks.Mask(individualmessage, out var links);
plr.netBody.HearinglossDistortMessage(yapper.netBody, ref masked, ref individualtag);
individualmessage = ChatItemLinks.Restore(individualmessage, masked, links);
}

if (String.IsNullOrWhiteSpace(individualmessage)) {
continue;
}

}
}

var writer = Net.CreateWriter(NetmsgId.CLIENT_ChatMessage);

writer.Put((byte)MessageType.PlayerMessage);
writer.Put(clientId);
writer.Put(individualtag);
writer.Put(individualmessage);

Net.Server_SendToClients(DeliveryMethod.ReliableOrdered, writer, plr.playerId);

// WRITER END;

}


}
}

public static bool InputVerifyChatMessage(in string message) {

if (string.IsNullOrEmpty(message)) {
return false;
}

if (!ValidateChatMessage(message)) {
LogMessage(NAMELABEL_LOCALSYSTEM, "Message is invalid.");
return false;
}

if (!Net.IsRunning) {
return false;
}
return true;
}

public static void SendChatMessage(in string message, bool force_server_if_server = false) {

if (Channel == ChatChannel.Hidden) return;
if (Channel != ChatChannel.World) {
    if (string.IsNullOrWhiteSpace(message)) return;
    string key = null;
    if (Channel != ChatChannel.Lobby) key = "chat_room_disconnected";
    else if (IsWorldChatCommand(message)) key = "chat_room_world_only";
    else if (!KSteam.TrySendRoomChat(message)) key = "chat_room_send_failed";
    if (key != null) {
        ActiveHistory.Enqueue(new ChatMsgContainer(NAMELABEL_LOCALSYSTEM, null, Lang.Get(key)));
        ActiveScroll = 0;
        ShowChat();
    }
    return;
}
if (!InputVerifyChatMessage(message)) return;

if (
Net.IsDedicatedServer || (force_server_if_server && Net.IsServer)
) {
Server_ChatAnnouncement(message);
} else {
Client_SendChatMessage(message);
}
}

static bool IsWorldChatCommand(string text) {
    string command = text.TrimStart().Split(' ', '\t')[0].ToLowerInvariant();
    return command is "/team" or "/t" or "/whisper" or "/w";
}

public static void Client_SendChatMessage(in string message, bool team = false, bool whisper = false, ushort whisperTargetPlrId = 0) {
if (Channel != ChatChannel.World || !ValidateChatMessage(message)) return;
var writer = Net.CreateWriter(NetmsgId.SERVER_PlayerChatMessageSend);

writer.Put(team);
writer.Put(whisper);
writer.Put(whisperTargetPlrId);
writer.Put(message);

Net.Client_Send(DeliveryMethod.ReliableUnordered, writer);

// WRITER END;
}
public static void Server_ChatAnnouncement(in string message) {

if (Net.IsDedicatedServer) {
string localized = Lang.ParseTaggedString(message);
if (DedicatedServer.Active) DedicatedConsole.Chat("SERVER", localized);
LogMessage(NAMELABEL_SERVER, localized);
}
if (SHOULD_LOG_CHAT) log.l($"SERVER: SENDING CHAT ANNOUNCEMENT: {message.Replace("\r","")}");

var writer = Net.CreateWriter(NetmsgId.CLIENT_ChatMessage);
writer.Put((byte)MessageType.ServerAnnouncement);
writer.Put(message);
Net.Server_SendToClients(DeliveryMethod.ReliableOrdered, writer, ServerMain.AllClientIds);

// WRITER END;
}
public static void Server_ChatAnnouncement(string name, string tag, string message, IReadOnlyList<knetid> targets = null) {
if (targets == null) {
targets = ServerMain.AllClientIds;
}
if (Net.IsDedicatedServer) {
if (DedicatedServer.Active) DedicatedConsole.Chat(name, message);
LogMessage(TagName(name,tag), message);
}
if (SHOULD_LOG_CHAT) log.l($"SERVER: SENDING NAMED CHAT ANNOUNCEMENT: NAME:\"{name}\" TAG:\"{tag}\": {message}");


var writer = Net.CreateWriter(NetmsgId.CLIENT_ChatMessage);

writer.Put((byte)MessageType.ServerAnnouncementCustomName);
writer.Put(name);
writer.Put(tag);
writer.Put(message);

Net.Server_SendToClients(DeliveryMethod.ReliableUnordered, writer, targets);

// WRITER END;
}


}

