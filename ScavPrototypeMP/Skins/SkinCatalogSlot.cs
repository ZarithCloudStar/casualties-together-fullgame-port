using System;
using System.IO;
using Together;

internal static class SkinCatalogSlot {
    internal static bool CanInstall => SkinLock.CanChangeLocal && !MpSkinSync.IsCoolingDown;

    internal static bool Replace(byte[] bytes, string slot, int species, out string error) {
        error = null;
        slot = SlotFolders.Normalize(slot);
        if (slot == null || species < 0 || species >= SkinCatalogFiles.Species.Length ||
            bytes == null || bytes.Length == 0 || bytes.Length > SkinCatalogFiles.MaxSkinBytes || !CanInstall) {
            error = "Skin slot, package or lock state is invalid.";
            return false;
        }

        string root = SpriteReplacerPlugin.SpeciesRoot(species);
        string target = SpriteReplacerPlugin.SlotDirectory(slot, species);
        string backups = SpriteReplacerPlugin.BackupRootFor(species);
        string pending = Pending(backups, slot);
        string stage = Path.Combine(root, ".catalog-" + Guid.NewGuid().ToString("N"));
        bool oldMoved = false, newMoved = false, activationStarted = false;
        bool activeSpecies = SpriteReplacerPlugin.ActiveSpecies == species;
        string previous = activeSpecies ? SpriteReplacerPlugin.ActiveSlot : SpriteReplacerPlugin.FolderForSpecies(species);
        try {
            SkinCatalogFiles.CheckPath(target);
            SkinCatalogFiles.CheckPath(pending);
            SkinCatalogFiles.CheckPath(stage);
            Directory.CreateDirectory(backups);
            Recover(target, pending, backups, slot);
            Directory.CreateDirectory(stage);
            SkinCatalogFiles.CheckPath(stage);
            SkinCatalogFiles.WriteNew(Path.Combine(stage, SkinEditorArtwork.FileName), bytes);
            if (!CanInstall)
                throw new IOException("Skins locked by host.");

            if (Directory.Exists(target)) {
                Directory.Move(target, pending);
                oldMoved = true;
            }
            Directory.Move(stage, target);
            newMoved = true;

            activationStarted = true;
            if (activeSpecies) {
                if (!SpriteReplacerPlugin.SwitchToSlot(slot, forceReload: true))
                    throw new IOException("Could not activate the installed skin.");
            } else {
                SkinSettings.Remember(species, slot);
            }
        } catch (Exception ex) {
            error = ex.Message;
            try {
                if (newMoved)
                    Directory.Move(target, stage);
                if (oldMoved)
                    Directory.Move(pending, target);
                if (activationStarted) {
                    if (activeSpecies)
                        SpriteReplacerPlugin.SwitchToSlot(previous, forceReload: true);
                    else
                        SkinSettings.Remember(species, previous);
                }
            } catch (Exception restore) {
                // Leave the previous directory in the recovery path if a filesystem error persists.
                log.warn("Skin catalog rollback: " + restore.Message);
                error += " Previous slot recovery is pending.";
            }
            return false;
        } finally {
            CleanStage(stage);
        }

        if (oldMoved) {
            try {
                Archive(pending, backups, slot);
            } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) {
                log.warn("Previous catalog slot saved in the recovery directory: " + ex.Message);
            }
        }
        return true;
    }

    internal static void RecoverSpecies(int species) {
        string backups = SpriteReplacerPlugin.BackupRootFor(species);
        if (!Directory.Exists(backups))
            return;
        for (int i = 1; i <= SpriteReplacerPlugin.SlotCount; i++) {
            string slot = SlotFolders.SlotId(i);
            string target = SpriteReplacerPlugin.SlotDirectory(slot, species);
            string pending = Pending(backups, slot);
            if (!Directory.Exists(pending))
                continue;
            try {
                Recover(target, pending, backups, slot);
            } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) {
                log.warn("Skin catalog recovery: " + ex.Message);
            }
        }
    }

    static string Pending(string backups, string slot) => Path.Combine(backups, ".catalog-" + slot + "-pending");

    static void Recover(string target, string pending, string backups, string slot) {
        SkinCatalogFiles.CheckPath(pending);
        SkinCatalogFiles.CheckPath(target);
        if (!Directory.Exists(pending))
            return;
        if (Directory.Exists(target))
            Archive(pending, backups, slot);
        else
            Directory.Move(pending, target);
    }

    static void Archive(string pending, string backups, string slot) {
        SkinCatalogFiles.CheckPath(pending);
        string name = $"{slot}_{DateTime.Now:yyyyMMdd_HHmmss}_catalog_{Guid.NewGuid():N}";
        Directory.Move(pending, Path.Combine(backups, name));
    }

    static void CleanStage(string stage) {
        if (!Directory.Exists(stage))
            return;
        try {
            SkinCatalogFiles.CheckPath(stage);
            SkinCatalogFiles.TryDeleteFile(Path.Combine(stage, SkinEditorArtwork.FileName));
            Directory.Delete(stage, recursive: false);
        } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) {
            log.warn("Skin catalog staging cleanup: " + ex.Message);
        }
    }
}
