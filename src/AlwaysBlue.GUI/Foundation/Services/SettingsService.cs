// Ported from Unwrapped: src/Unwrapped.GUI/Foundation/Services/SettingsService.cs - keep near-verbatim; port fixes by diff.
// AlwaysBlue: SavePreferencesAsync (the tenant projection with DPAPI
// encryption) is removed with the tenant list; Load/Save are verbatim.
using System.IO;
using System.Text.Json;
using AlwaysBlue.Models;

namespace AlwaysBlue.Services;

public static class SettingsService
{
    // -----------------------------------------------------------------------
    // Load / save (scalars)
    // -----------------------------------------------------------------------

    // Resolved via PlatformConfig (env var > appsettings.json > default).
    private static readonly string SettingsPath = PlatformConfig.SettingsPath;

    private static readonly JsonSerializerOptions WriteOptions = JsonDefaults.Pretty;
    // ReadOptions carries the same enum converter as Write so enum-typed
    // properties round-trip through string representations -- default
    // JsonSerializer options would expect integer enum values and fail to
    // deserialise the canonical string.
    private static readonly JsonSerializerOptions ReadOptions = JsonDefaults.CaseInsensitive;

    /// <summary>
    /// True when <see cref="Load"/> found the primary settings.json present but
    /// corrupt (parse failure). Startup code can read this after Load to surface
    /// a one-time warning to the user that their settings may have been recovered
    /// from backup or reset to defaults. Reset by a successful <see cref="Save"/>.
    /// </summary>
    public static bool PrimaryWasCorruptOnLoad { get; private set; }

    public static AppSettings Load()
    {
        // Serialized against concurrent instance saves so the primary/.bak
        // recovery logic never runs against a mid-cycle pair.
        AppSettings result = new();
        CrossProcessLock.Run("Settings", () => result = LoadCore());
        return result;
    }

    private static AppSettings LoadCore()
    {
        var backup = SettingsPath + ".bak";

        // Isolate the primary read+parse in its OWN try so
        // a CORRUPT (not merely missing) primary falls through to the .bak
        // recovery below. Previously both attempts shared one try, so a parse
        // failure on the primary jumped straight to "return defaults" and
        // silently discarded all saved settings AND the usable backup.
        if (File.Exists(SettingsPath))
        {
            try
            {
                // A settings.json in the MB range is corrupt, not big.
                var size = new FileInfo(SettingsPath).Length;
                if (size > 5 * 1024 * 1024)
                    throw new InvalidOperationException($"settings.json is {size / 1024} KB - refusing as corrupt");

                var json = File.ReadAllText(SettingsPath);
                var result = JsonSerializer.Deserialize<AppSettings>(json, ReadOptions);
                if (result is not null)
                    return result;
            }
            catch (Exception ex)
            {
                PrimaryWasCorruptOnLoad = true;
                AppLogger.Warn($"SettingsService.Load: primary settings.json is unreadable/corrupt " +
                               $"({ex.Message}); attempting backup recovery before falling back to defaults");
            }
        }

        // Recovery: torn-write on a prior save, OR a corrupt primary (above).
        if (File.Exists(backup))
        {
            try
            {
                AppLogger.Warn($"SettingsService.Load: falling back to backup {backup}");
                var json = File.ReadAllText(backup);
                var result = JsonSerializer.Deserialize<AppSettings>(json, ReadOptions);
                if (result is not null)
                    return result;
            }
            catch (Exception ex)
            {
                AppLogger.Exception("Settings: backup also unreadable; returning defaults", ex);
            }
        }

        return new AppSettings();
    }

    public static void Save(AppSettings settings)
    {
        try
        {
            var json = JsonSerializer.Serialize(settings, WriteOptions);
            // Whole write cycle under the cross-process settings lock.
            CrossProcessLock.Run("Settings", () => AtomicFile.WriteAllText(SettingsPath, json));
            PrimaryWasCorruptOnLoad = false; // a clean write clears the recovery flag
        }
        catch (Exception ex)
        {
            AppLogger.Exception("Settings: save failed", ex);
        }
    }
}
