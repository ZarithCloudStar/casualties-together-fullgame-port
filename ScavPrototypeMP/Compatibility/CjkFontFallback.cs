#if FULLGAME
using System;
using System.Collections.Generic;
using TMPro;
using UnityEngine;

namespace Together;

// CJK names are allowed now (we no longer replace missing glyphs with '?'), so the
// pixel font used by nametags/chat may have no glyphs for Chinese. Attach a runtime
// dynamic TMP font built from the game's own CJK font as a fallback. No font file
// has to be shipped with the mod.
internal static class CjkFontFallback {
    static bool applied;
    static TMP_FontAsset cached;

    internal static void AttachTo(TMP_FontAsset font) {
        Ensure();
        Attach(font, cached);
    }
    static int attempts;

    internal static void Ensure() {
        if (applied || attempts >= 8) return;
        attempts++;
        try {
            var all = Resources.FindObjectsOfTypeAll<TMP_FontAsset>();
            TMP_FontAsset cjk = null;
            if (attempts <= 2) log.l($"CJK: attempt {attempts}, loaded TMP fonts={all.Length}");

            // 1) The game ships CJK glyphs for its Chinese localization. Prefer reusing
            // one of its own TMP font assets so the look matches and no font file is needed.
            foreach (var font in all) {
                if (font == null) continue;
                try {
                    if (font.HasCharacter('中') && font.HasCharacter('文')) {
                        cjk = font;
                        break;
                    }
                } catch { }
            }

            // 2) The game's Chinese UI may run on a legacy Font. Build the fallback
            // from it; this avoids OS dynamic fonts entirely (this Unity build cannot
            // load them and logs "Unable to load font face" every attempt).
            if (cjk == null) {
                var legacyFonts = Resources.FindObjectsOfTypeAll<Font>();
                foreach (var lf in legacyFonts) {
                    if (lf == null) continue;
                    try {
                        if (lf.HasCharacter('中') && lf.HasCharacter('文')) {
                            lf.RequestCharactersInTexture("中文名字测试Aa", 36, FontStyle.Normal);
                            cjk = TMP_FontAsset.CreateFontAsset(lf, 90, 9,
                                UnityEngine.TextCore.LowLevel.GlyphRenderMode.SDFAA,
                                1024, 1024,
                                TMPro.AtlasPopulationMode.Dynamic, true);
                            if (cjk != null) {
                                cjk.name = "TogetherCjkFromGameFont";
                                break;
                            }
                        }
                    } catch { }
                }
                if (cjk != null) log.l($"CJK: built fallback from game font '{cjk.sourceFontFile?.name ?? "legacy"}'.");
            }

            // 3) Last resort only: an OS CJK font. This Unity build logs a font-face
            // error for OS fonts, so only try when the game's own fonts never show up.
            if (cjk == null && attempts >= 4) {
                Font os = null;
                string[] candidates = {
                    "Microsoft YaHei", "Microsoft YaHei UI", "SimHei", "SimSun",
                    "Noto Sans CJK SC", "Source Han Sans SC", "Arial Unicode MS",
                };
                foreach (var name in candidates) {
                    try { os = Font.CreateDynamicFontFromOSFont(name, 36); } catch { os = null; }
                    if (os != null) break;
                }
                if (os != null) {
                    try {
                        os.RequestCharactersInTexture("中文名字测试Aa", 36, FontStyle.Normal);
                        cjk = TMP_FontAsset.CreateFontAsset(os, 90, 9,
                            UnityEngine.TextCore.LowLevel.GlyphRenderMode.SDFAA,
                            1024, 1024,
                            TMPro.AtlasPopulationMode.Dynamic, true);
                    } catch (Exception e) {
                        if (attempts >= 8) log.warn("CJK: CreateFontAsset failed: " + e.Message);
                        cjk = null;
                    }
                    if (cjk != null) cjk.name = "TogetherCjkFallback";
                    else if (attempts >= 8) log.warn($"CJK: CreateFontAsset returned null for OS font '{os.name}'.");
                } else {
                    if (attempts >= 8) log.warn("CJK: no OS CJK font could be created.");
                }
            }

            if (cjk == null) {
                if (attempts >= 8) log.warn("CJK: no CJK-capable font found; non-latin names may show boxes in nametags.");
                return;
            }
            cached = cjk;
            applied = true;

            int attached = 0;
            foreach (var font in all) {
                if (Attach(font, cjk)) attached++;
            }
            if (Attach(TMP_Settings.defaultFontAsset, cjk)) attached++;
            log.l($"CJK: fallback '{cjk.name}' attached to {attached} font asset(s).");
        } catch (Exception e) {
            log.warn("CJK: runtime fallback setup failed: " + e.Message);
        }
    }

    static bool Attach(TMP_FontAsset font, TMP_FontAsset cjk) {
        if (font == null || cjk == null || font == cjk) return false;
        if (font.fallbackFontAssetTable == null) font.fallbackFontAssetTable = new List<TMP_FontAsset>();
        if (font.fallbackFontAssetTable.Contains(cjk)) return false;
        font.fallbackFontAssetTable.Add(cjk);
        return true;
    }
}
#endif
