using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEngine;

internal sealed class SkinCheckResult {
    internal readonly List<string> Errors = new List<string>();
    internal readonly List<string> Warnings = new List<string>();
    internal int BodyCount;
    internal int HeadCount;
    internal int WoundViewCount;
    internal int ItemCount;

    internal bool Ok => Errors.Count == 0;
    internal int TotalCount => BodyCount + HeadCount + WoundViewCount + ItemCount;
}

internal static class SkinImporter {
    internal static bool InstallCatalog(byte[] bytes, string slot, int species, out string error) {
        if (!SkinEditorArtwork.TryReadPayload(bytes, species, out _, out error))
            return false;
        return SkinCatalogSlot.Replace(bytes, slot, species, out error);
    }

    internal static readonly HashSet<string> BodyNames = new HashSet<string>(StringComparer.Ordinal)
    {
        "experimentCrus",
        "experimentDownArm",
        "experimentDownTorso",
        "experimentFoot",
        "experimentHandB",
        "experimentHandF",
        "experimentTail",
        "experimentThigh",
        "experimentUpArm",
        "experimentUpTorso"
    };

    internal static readonly HashSet<string> HeadNames = new HashSet<string>(StringComparer.Ordinal)
    {
        "experimentEyeClosed",
        "experimentEyeGone",
        "experimentEyeGoneHealed",
        "experimentEyeHalfClosed",
        "experimentEyeHalfClosedBack",
        "experimentEyeHappy",
        "experimentEyeLookBack",
        "experimentEyeLockedIn",
        "experimentEyeLockedInBack",
        "experimentEyeOpen",
        "experimentEyePanic",
        "experimentEyeSad",
        "experimentEyeSadBack",
        "experimentEyeScared",
        "experimentEyeScaredBack",
        "experimentHead",
        "experimentHeadBack",
        "experimentHeadBackMouth",
        "experimentHeadBackMouthMini",
        "experimentHeadDisfigured1",
        "experimentHeadDisfigured1Healed",
        "experimentHeadDisfigured2",
        "experimentHeadDisfigured2Healed",
        "experimentHeadDisfigured3",
        "experimentHeadDisfigured3Healed",
        "experimentNosebleed"
    };

    internal static readonly HashSet<string> KnownNames = new HashSet<string>(
        BodyNames.Concat(HeadNames), StringComparer.Ordinal);

    internal static readonly HashSet<string> WoundViewNames = new HashSet<string>(StringComparer.Ordinal)
    {
        "abdomenMiddle",
        "abdomenOutline",
        "armMiddle",
        "armOutline",
        "crusMiddle",
        "crusOutline",
        "disfiguredExpWound",
        "eyeGoneExpWound",
        "footMiddle",
        "footOutline",
        "forearmMiddle",
        "forearmOutline",
        "handMiddle",
        "handOutline",
        "headMiddle",
        "headMiddleDune",
        "headOuterDune",
        "headoutline",
        "milkheadmiddle",
        "milkheadouter",
        "thighMiddle",
        "thighOutline",
        "thoraxMiddle",
        "thoraxOutline"
    };

    // milky/dune slots store the live limb names. the zip used to keep only experiment
    // names, so peers received the wound pngs and none of the body.
    internal static readonly HashSet<string> SpeciesLiveNames = new HashSet<string>(StringComparer.Ordinal)
    {
        "duneCrus", "duneDownArm", "duneDownArmAlt", "duneDownTorso", "duneFoot",
        "duneHand", "duneHandAlt", "duneTail", "duneThigh", "duneThighAlt",
        "duneUpArm", "duneUpArmAlt", "duneUpTorso",
        "duneEyesClosed", "duneEyeGone", "duneEyeGoneHealed", "duneEyesHalfClosed",
        "duneEyeHappy", "duneeyelockedin", "duneEyes", "duneEyePanic", "duneEyeSad", "duneEyeScared",
        "duneHeadBack", "duneHeadMouth", "duneHeadMouthHalf",
        "duneDisfigured", "duneDisfiguredHealed", "headMiddleDune", "headOuterDune",
        "milkycrus", "mildownarm", "milkydowntorso", "milkyfoot",
        "milkyhandb", "milkyhandf", "milkytail", "milkythigh", "milkyuparm", "milkytorso",
        "milkyeyeclosed", "milkyeyegone", "milkyeyegonehealed", "milkyeyehalfclosed", "milkyeyehalfclosedback",
        "milkyeyehappy", "milkyeyehappyback", "milkyeyelockedin", "milkyeyelockedinback",
        "milkyeyeopen", "milkyeyeopenback", "milkyeyepanic", "milkyeyesad", "milkyeyesadback",
        "milkyeyescared", "milkyeyescaredback", "milkyheadback", "milkyheadbackmouthopen",
        "milkyheadbackmouthhalfopen", "milkydisfigure1", "milkydisfigure1healed",
        "milkydisfigure2", "milkydisfigure2healed", "milkheadmiddle", "milkheadouter"
    };

    internal static bool IsPackableSpriteName(string name) {
        return !string.IsNullOrEmpty(name)
            && (KnownNames.Contains(name) || WoundViewNames.Contains(name) || SpeciesLiveNames.Contains(name));
    }

    internal static bool IsPackageName(string folder, string name, bool supportsLeft) {
        if (folder == SkinArt.ItemsFolder)
            return SkinArtworkNames.IsItem(name);
        if (!SkinArt.IsLeft(name))
            return IsPackableSpriteName(name);
        string right = SkinArt.BaseName(name);
        return supportsLeft && (folder == "Body" || folder == "Head") &&
            IsPackableSpriteName(right) && !WoundViewNames.Contains(right);
    }

    // A decoded PNG is source art. Tail pivot and PPU are set against the
    // target body's stock renderer when either a local or a received skin binds.
    internal static Sprite CreateSourceSprite(Texture2D texture, string name) {
        var sprite = Sprite.Create(texture, new Rect(0, 0, texture.width, texture.height),
            new Vector2(0.5f, 0.5f), 8f);
        sprite.name = name;
        return sprite;
    }

    // which species folder the open menu tab is writing into. -1 is the live body.
    static int _species = -1;

    static string TargetSlot(string slot) {
        return SpriteReplacerPlugin.SlotDirectory(slot, _species);
    }

    internal static SkinCheckResult Check(string sourceDir, string slot, int species = -1) {
        _species = species;
        SkinCheckResult result = new SkinCheckResult();

        string normalized = SlotFolders.Normalize(slot);
        if (normalized == null) {
            result.Errors.Add(SkinLocale.T("Invalid slot: ", "无效槽位：") + slot);
            return result;
        }
        slot = normalized;

        if (string.IsNullOrWhiteSpace(sourceDir)) {
            result.Errors.Add(SkinLocale.T("No folder was selected.", "未选择文件夹。"));
            return result;
        }

        string editor = SkinEditorArtwork.Find(sourceDir);
        if (!Directory.Exists(sourceDir) && editor == null) {
            result.Errors.Add(SkinLocale.T("Folder not found: ", "找不到文件夹：") + sourceDir);
            return result;
        }

        string bodyDir = Path.Combine(sourceDir, "Body");
        string headDir = Path.Combine(sourceDir, "Head");
        string woundViewDir = Path.Combine(sourceDir, "WoundView");
        string itemsDir = Path.Combine(sourceDir, SkinArt.ItemsFolder);
        bool hasBody = Directory.Exists(bodyDir);
        bool hasHead = Directory.Exists(headDir);
        bool hasWoundView = Directory.Exists(woundViewDir);

        if (!hasBody && !hasHead && !hasWoundView && !Directory.Exists(itemsDir) && editor == null) {
            result.Errors.Add(SkinLocale.T("Expected Body, Head, WoundView, Items, or skin.json.", "需要 Body、Head、WoundView、Items 或 skin.json。"));
            return result;
        }

        string targetRoot = TargetSlot(slot);
        if (SamePath(Directory.Exists(sourceDir) ? sourceDir : Path.GetDirectoryName(sourceDir), targetRoot)) {
            result.Errors.Add(SkinLocale.T("The source folder is the target slot. Choose a different folder.", "来源文件夹与目标槽位相同，请选择其他文件夹。"));
            return result;
        }

        if (editor != null) {
            if (!SkinEditorArtwork.TryRead(editor, species < 0 ? SpriteReplacerPlugin.ActiveSpecies : species,
                out var art, out var error)) {
                result.Errors.Add(error);
                return result;
            }
            result.BodyCount = art.Keys.Count(p => p.StartsWith("Body/", StringComparison.Ordinal));
            result.HeadCount = art.Keys.Count(p => p.StartsWith("Head/", StringComparison.Ordinal));
            result.WoundViewCount = art.Keys.Count(p => p.StartsWith("WoundView/", StringComparison.Ordinal));
            result.ItemCount = art.Keys.Count(p => p.StartsWith(SkinArt.ItemsFolder + "/", StringComparison.Ordinal));
            string adjacent = Path.Combine(Path.GetDirectoryName(editor), SkinArt.ItemsFolder);
            if (Directory.Exists(adjacent)) {
                var items = new HashSet<string>(StringComparer.Ordinal);
                CheckFolder(adjacent, SkinArt.ItemsFolder, slot, null, items, result);
                result.ItemCount += items.Count(name => !art.ContainsKey(SkinArt.ItemsFolder + "/" + name + ".png"));
            }
            return result;
        }

        HashSet<string> bodySet = new HashSet<string>(StringComparer.Ordinal);
        HashSet<string> headSet = new HashSet<string>(StringComparer.Ordinal);
        HashSet<string> woundViewSet = new HashSet<string>(StringComparer.Ordinal);

        if (hasBody) {
            CheckFolder(bodyDir, "Body", slot, BodyNames, bodySet, result);
        }

        if (hasHead) {
            CheckFolder(headDir, "Head", slot, HeadNames, headSet, result);
        }

        if (hasWoundView) {
            CheckFolder(woundViewDir, "WoundView", slot, WoundViewNames, woundViewSet, result);
        }

        if (Directory.Exists(itemsDir)) {
            var items = new HashSet<string>(StringComparer.Ordinal);
            CheckFolder(itemsDir, SkinArt.ItemsFolder, slot, null, items, result);
            result.ItemCount = items.Count;
        }

        foreach (string name in bodySet) {
            if (headSet.Contains(name)) {
                result.Errors.Add(SkinLocale.T("Sprite name appears in both Body and Head: ", "Body 和 Head 中存在同名图片：") + name);
            }
        }
        foreach (string name in bodySet.Concat(headSet)) {
            if (!SkinArt.IsLeft(name))
                continue;
            string right = SkinArt.BaseName(name);
            if (!bodySet.Contains(right) && !headSet.Contains(right))
                result.Warnings.Add(SkinLocale.T("Left sprite needs a matching right sprite: ", "左向图缺少对应的右向图：") + name);
        }

        result.BodyCount = bodySet.Count;
        result.HeadCount = headSet.Count;
        result.WoundViewCount = woundViewSet.Count;

        if (result.TotalCount == 0) {
            result.Errors.Add(SkinLocale.T("No PNG files with known sprite names were found.", "未找到名称可识别的 PNG 图片。"));
        }

        if (woundViewSet.Count == 0 && HasAnyTargetFolder(slot, "WoundView")) {
            result.Warnings.Add(SkinLocale.T("No WoundView PNG files: the import removes the current wound view.", "未包含 WoundView 图片：导入会移除当前自定义伤情视图。"));
        }

        int present = 0;
        foreach (string name in KnownNames) {
            if (bodySet.Contains(name) || headSet.Contains(name)) {
                present++;
            }
        }

        int missing = KnownNames.Count - present;
        if (missing > 0 && result.TotalCount > 0) {
            result.Warnings.Add(SkinLocale.T("Partial skin: ", "皮肤不完整：") + missing + SkinLocale.T(" of ", " / ") + KnownNames.Count +
                                SkinLocale.T(" names are missing. Missing parts keep the current sprite.", " 个图片名称缺失；缺少的部位保留当前图片。"));
        }

        return result;
    }

    internal static bool Import(string sourceDir, string slot, out string backupPath, out string error, int species = -1) {
        backupPath = null;
        error = null;
        _species = species;

        string normalized = SlotFolders.Normalize(slot);
        if (normalized == null) {
            error = SkinLocale.T("Invalid slot: ", "无效槽位：") + slot;
            return false;
        }
        slot = normalized;

        SkinCheckResult check = Check(sourceDir, slot, species);
        if (!check.Ok) {
            error = string.Join("\n", check.Errors);
            return false;
        }

        string targetRoot = TargetSlot(slot);

        try {
            if (HasAnyTargetFiles(targetRoot)) {
                backupPath = CreateBackup(targetRoot, slot);
            }

            string editor = SkinEditorArtwork.Find(sourceDir);
            string targetEditor = Path.Combine(targetRoot, SkinEditorArtwork.FileName);
            if (editor != null) {
                Directory.CreateDirectory(targetRoot);
                File.Copy(editor, targetEditor, true);
                string fromItems = Path.Combine(Path.GetDirectoryName(editor), SkinArt.ItemsFolder);
                string targetItems = Path.Combine(targetRoot, SkinArt.ItemsFolder);
                if (Directory.Exists(targetItems))
                    DeletePngAndTxt(targetItems);
                if (Directory.Exists(fromItems))
                    CopyKnownPngs(fromItems, targetItems, SkinArt.ItemsFolder);
                return true;
            }

            foreach (string subfolder in SkinArt.Folders) {
                string sourceSub = Path.Combine(sourceDir, subfolder);
                if (!Directory.Exists(sourceSub)) {
                    continue;
                }

                CopyKnownPngs(sourceSub, Path.Combine(targetRoot, subfolder), subfolder);
            }

            string sourceWoundDir = Path.Combine(sourceDir, "WoundView");
            bool sourceHasWoundPngs = Directory.Exists(sourceWoundDir) &&
                GetPngFiles(sourceWoundDir).Any(png => WoundViewNames.Contains(Path.GetFileNameWithoutExtension(png)));
            if (!sourceHasWoundPngs) {
                string targetWoundDir = Path.Combine(targetRoot, "WoundView");
                if (Directory.Exists(targetWoundDir)) {
                    Directory.Delete(targetWoundDir, true);
                }
            }

            if (File.Exists(targetEditor))
                File.Delete(targetEditor);
            return true;
        } catch (Exception ex) {
            error = ex.Message;
            if (!string.IsNullOrEmpty(backupPath)) {
                try {
                    RestoreBackup(backupPath, targetRoot);
                } catch (Exception restoreEx) {
                    error += "\nBackup restore failed: " + restoreEx.Message;
                }
            }
            return false;
        }
    }

    static void CopyKnownPngs(string source, string target, string subfolder) {
        HashSet<string> allowed = AllowedNamesFor(subfolder);
        string[] files = GetPngFiles(source).Where(file =>
            IsAllowedName(subfolder, allowed, Path.GetFileNameWithoutExtension(file))).ToArray();
        if (files.Length == 0)
            return;
        Directory.CreateDirectory(target);
        DeletePngAndTxt(target);
        foreach (string file in files)
            File.Copy(file, Path.Combine(target, Path.GetFileName(file)), true);
    }

    internal static bool PrepareSkinFolder(string sourceDir, string slot, out int movedCount, out string error, int species = -1) {
        movedCount = 0;
        error = null;
        _species = species;

        string normalized = SlotFolders.Normalize(slot);
        if (normalized == null) {
            error = SkinLocale.T("Invalid slot: ", "无效槽位：") + slot;
            return false;
        }
        slot = normalized;

        string bodyDir = Path.Combine(sourceDir, "Body");
        string headDir = Path.Combine(sourceDir, "Head");
        if (!Directory.Exists(sourceDir) || !Directory.Exists(bodyDir) || SkinEditorArtwork.Find(sourceDir) != null) {
            return true;
        }

        bool headHasPngs = Directory.Exists(headDir) && GetPngFiles(headDir).Length > 0;
        if (headHasPngs) {
            return true;
        }

        string targetRoot = TargetSlot(slot);
        if (SamePath(sourceDir, targetRoot)) {
            return true;
        }

        List<string> headFiles = new List<string>();
        foreach (string png in GetPngFiles(bodyDir)) {
            if (IsAllowedName("Head", HeadNames, Path.GetFileNameWithoutExtension(png))) {
                headFiles.Add(png);
            }
        }

        if (headFiles.Count == 0) {
            if (GetPngFiles(bodyDir).Any(png => SkinArt.IsLeft(Path.GetFileNameWithoutExtension(png))))
                return true;
            error = SkinLocale.T("No Head folder and no Head sprites in Body. Make a Head folder for the Head PNG files, ", "没有 Head 文件夹，Body 中也没有头部图片。请创建 Head 文件夹并放入头部 PNG，") +
                    "or put them in Body with their exact sprite names.";
            return false;
        }

        try {
            Directory.CreateDirectory(headDir);
            foreach (string png in headFiles) {
                File.Move(png, Path.Combine(headDir, Path.GetFileName(png)));
                string txt = Path.ChangeExtension(png, ".txt");
                if (File.Exists(txt)) {
                    File.Move(txt, Path.Combine(headDir, Path.GetFileName(txt)));
                }

                movedCount++;
            }
        } catch (Exception ex) {
            error = SkinLocale.T("Cannot move the Head sprites into the Head folder: ", "无法将头部图片移入 Head 文件夹：") + ex.Message;
            return false;
        }

        return true;
    }

    private static bool SamePath(string left, string right) {
        try {
            string a = Path.GetFullPath(left).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            string b = Path.GetFullPath(right).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            return string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
        } catch {
            return false;
        }
    }

    private static void CheckFolder(string folder, string subfolder, string slot,
        HashSet<string> allowed, HashSet<string> present, SkinCheckResult result) {
        string[] files;
        try {
            files = Directory.GetFiles(folder);
        } catch (Exception ex) {
            result.Errors.Add(SkinLocale.T("Cannot read ", "无法读取 ") + subfolder + ": " + ex.Message);
            return;
        }

        foreach (string file in files) {
            if (!Path.GetExtension(file).Equals(".png", StringComparison.OrdinalIgnoreCase)) {
                continue;
            }

            string name = Path.GetFileNameWithoutExtension(file);
            if (!IsAllowedName(subfolder, allowed, name)) {
                result.Warnings.Add(SkinLocale.T("Unknown ", "未知 ") + subfolder + SkinLocale.T(" PNG skipped: ", " PNG 已跳过：") + name + ".");
                continue;
            }

            if (!present.Add(name)) {
                continue;
            }

            CheckPng(file, name, subfolder, slot, result);
        }
    }

    private static bool IsAllowedName(string subfolder, HashSet<string> allowed, string name) {
        if (subfolder == SkinArt.ItemsFolder)
            return SkinArtworkNames.IsItem(name);
        if (subfolder == "WoundView")
            return allowed.Contains(name);
        string right = SkinArt.BaseName(name);
        if (allowed.Contains(right) || (subfolder == "Body" && SkinTailAlignment.IsTailName(right)))
            return true;
        if (!SpeciesLiveNames.Contains(right) || WoundViewNames.Contains(right))
            return false;
        foreach (var species in SkinJsonNames.Species) {
            int begin = subfolder == "Head" ? 0 : 3;
            int end = subfolder == "Head" ? 3 : 12;
            for (int i = begin; i < end; i++) {
                if (Array.IndexOf(species[i], right) >= 0)
                    return true;
            }
        }
        return false;
    }

    private static HashSet<string> AllowedNamesFor(string subfolder) {
        if (subfolder == "Body") {
            return BodyNames;
        }

        if (subfolder == "Head") {
            return HeadNames;
        }

        return WoundViewNames;
    }

    private static void CheckPng(string file, string name, string subfolder, string slot, SkinCheckResult result) {
        Texture2D tex = null;
        try {
            byte[] data = File.ReadAllBytes(file);
            tex = new Texture2D(2, 2, TextureFormat.RGBA32, false);

            if (!ImageConversion.LoadImage(tex, data) || tex.width <= 1 || tex.height <= 1) {
                result.Errors.Add(SkinLocale.T("Cannot decode PNG: ", "无法解码 PNG：") + name + ".png");
                return;
            }

            if (subfolder == "Body" && SkinTailAlignment.IsTailName(SkinArt.BaseName(name))) {
                if (!SkinTailAlignment.HasRoot(tex)) {
                    result.Errors.Add(SkinLocale.T("Tail has no visible pixels (alpha >= 128): ",
                        "尾巴没有可见像素（透明度须至少为 128）：") + name + ".png");
                    return;
                }

                Sprite stock = DefaultSpriteExport.GetStockTail(_species < 0 ? SpriteReplacerPlugin.ActiveSpecies : _species);
                if (stock != null && (stock.rect.width != tex.width || stock.rect.height != tex.height))
                    result.Warnings.Add(SkinArt.IsLeft(name)
                        ? SkinLocale.T("Left tail canvas differs from the stock sprite. The leftmost opaque column defines the tail root.",
                            "左向尾巴画布尺寸与原版不同。以最左侧不透明像素列的中心作为尾根。")
                        : SkinLocale.T("Tail canvas differs from the stock sprite. The rightmost opaque column defines the tail root.",
                            "尾巴画布尺寸与原版不同。以最右侧不透明像素列的中心作为尾根。"));
            }

            int targetWidth;
            int targetHeight;
            if (TryGetTargetSize(slot, subfolder, name, out targetWidth, out targetHeight)) {
                if (targetWidth != tex.width || targetHeight != tex.height) {
                    result.Warnings.Add(SkinLocale.T("Size differs for ", "图片尺寸不一致：") + name + ".png: " + tex.width + "x" + tex.height +
                                        ", slot has " + targetWidth + "x" + targetHeight + ".");
                }
            }
        } catch (Exception ex) {
            result.Errors.Add(SkinLocale.T("Cannot read ", "无法读取 ") + name + ".png: " + ex.Message);
        } finally {
            if (tex != null) {
                UnityEngine.Object.Destroy(tex);
            }
        }
    }

    private static bool TryGetTargetSize(string slot, string subfolder, string name, out int width, out int height) {
        width = 0;
        height = 0;

        string path = Path.Combine(TargetSlot(slot), subfolder, name + ".png");
        if (!File.Exists(path)) {
            return false;
        }

        Texture2D tex = null;
        try {
            tex = new Texture2D(2, 2, TextureFormat.RGBA32, false);
            if (!ImageConversion.LoadImage(tex, File.ReadAllBytes(path))) {
                return false;
            }

            width = tex.width;
            height = tex.height;
            return width > 1 && height > 1;
        } catch {
            return false;
        } finally {
            if (tex != null) {
                UnityEngine.Object.Destroy(tex);
            }
        }
    }

    private static bool HasAnyTargetFiles(string targetRoot) {
        if (File.Exists(Path.Combine(targetRoot, SkinEditorArtwork.FileName)))
            return true;
        foreach (string subfolder in SkinArt.Folders) {
            string path = Path.Combine(targetRoot, subfolder);
            if (Directory.Exists(path) && Directory.GetFiles(path).Length > 0) {
                return true;
            }
        }
        return false;
    }

    private static bool HasAnyTargetFolder(string slot, string subfolder) {
        string path = Path.Combine(TargetSlot(slot), subfolder);
        return Directory.Exists(path) && Directory.GetFiles(path).Length > 0;
    }

    private static string CreateBackup(string targetRoot, string slot) {
        string root = _species < 0 ? SpriteReplacerPlugin.BackupRoot : SpriteReplacerPlugin.BackupRootFor(_species);
        Directory.CreateDirectory(root);

        string stamp = DateTime.Now.ToString("yyyyMMdd_HHmmss");
        string backup = Path.Combine(root, slot + "_" + stamp);
        int suffix = 1;
        while (Directory.Exists(backup)) {
            backup = Path.Combine(root, slot + "_" + stamp + "_" + suffix);
            suffix++;
        }

        Directory.CreateDirectory(backup);

        string editor = Path.Combine(targetRoot, SkinEditorArtwork.FileName);
        if (File.Exists(editor))
            File.Copy(editor, Path.Combine(backup, SkinEditorArtwork.FileName));
        foreach (string subfolder in SkinArt.Folders) {
            string source = Path.Combine(targetRoot, subfolder);
            if (!Directory.Exists(source)) {
                continue;
            }

            string destination = Path.Combine(backup, subfolder);
            Directory.CreateDirectory(destination);
            foreach (string file in Directory.GetFiles(source)) {
                File.Copy(file, Path.Combine(destination, Path.GetFileName(file)), true);
            }
        }

        PruneBackups(slot, SpriteReplacerPlugin.BackupCount);
        return backup;
    }

    internal static void PruneAllBackups() {
        int keep = SpriteReplacerPlugin.BackupCount;
        if (keep <= 0) {
            return;
        }

        for (int i = 1; i <= SpriteReplacerPlugin.SlotCount; i++) {
            PruneBackups(SlotFolders.SlotId(i), keep);
        }
    }

    private static void PruneBackups(string slot, int keep) {
        if (keep <= 0) {
            return;
        }

        string normalized = SlotFolders.Normalize(slot);
        if (normalized == null) {
            return;
        }

        slot = normalized;

        string root = _species < 0 ? SpriteReplacerPlugin.BackupRoot : SpriteReplacerPlugin.BackupRootFor(_species);
        if (!Directory.Exists(root)) {
            return;
        }

        List<string> dirs = new List<string>();
        try {
            dirs.AddRange(Directory.GetDirectories(root, slot + "_*"));

            string legacy = SlotFolders.LegacySlotId(SlotFolders.Index(slot) + 1);
            if (legacy != slot) {
                dirs.AddRange(Directory.GetDirectories(root, legacy + "_*"));
            }
        } catch (Exception ex) {
            SpriteReplacerPlugin.Log.LogWarning("Could not list old backups for " + slot + ": " + ex.Message);
            return;
        }

        if (dirs.Count <= keep) {
            return;
        }

        List<KeyValuePair<string, DateTime>> entries = new List<KeyValuePair<string, DateTime>>();
        foreach (string dir in dirs) {
            try {
                entries.Add(new KeyValuePair<string, DateTime>(dir, Directory.GetCreationTimeUtc(dir)));
            } catch {
            }
        }

        entries.Sort((left, right) => {
            int result = right.Value.CompareTo(left.Value);
            if (result != 0) {
                return result;
            }

            return string.CompareOrdinal(Path.GetFileName(right.Key), Path.GetFileName(left.Key));
        });

        for (int i = keep; i < entries.Count; i++) {
            try {
                Directory.Delete(entries[i].Key, true);
            } catch (Exception ex) {
                SpriteReplacerPlugin.Log.LogWarning("Could not delete old backup " + entries[i].Key + ": " + ex.Message);
            }
        }
    }

    private static void RestoreBackup(string backup, string targetRoot) {
        string editor = Path.Combine(targetRoot, SkinEditorArtwork.FileName);
        string savedEditor = Path.Combine(backup, SkinEditorArtwork.FileName);
        if (File.Exists(savedEditor))
            File.Copy(savedEditor, editor, true);
        else if (File.Exists(editor))
            File.Delete(editor);
        foreach (string subfolder in SkinArt.Folders) {
            string source = Path.Combine(backup, subfolder);
            string destination = Path.Combine(targetRoot, subfolder);

            if (Directory.Exists(destination)) {
                Directory.Delete(destination, true);
            }

            if (!Directory.Exists(source)) {
                continue;
            }

            Directory.CreateDirectory(destination);
            foreach (string file in Directory.GetFiles(source)) {
                File.Copy(file, Path.Combine(destination, Path.GetFileName(file)), true);
            }
        }
    }

    private static string[] GetPngFiles(string folder) {
        return Directory.GetFiles(folder)
            .Where(file => Path.GetExtension(file).Equals(".png", StringComparison.OrdinalIgnoreCase))
            .ToArray();
    }

    private static void DeletePngAndTxt(string folder) {
        foreach (string file in Directory.GetFiles(folder)) {
            string extension = Path.GetExtension(file);
            if (extension.Equals(".png", StringComparison.OrdinalIgnoreCase) ||
                extension.Equals(".txt", StringComparison.OrdinalIgnoreCase)) {
                File.Delete(file);
            }
        }
    }
}
