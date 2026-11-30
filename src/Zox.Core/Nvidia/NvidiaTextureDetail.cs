using System.Globalization;
using System.Runtime.InteropServices;
using System.Text.Json;
using Zox.Core.Storage;

namespace Zox.Core.Nvidia;

/// <summary>
/// The NVIDIA "texture detail" control: the driver's Texture filtering LOD Bias
/// for the Roblox profile — what Voidstrap's NVIDIA page slider sets
/// (<c>NvidiaFastFlagsViewModel.TextureLodBias</c>).
///
/// Positive bias makes the GPU sample lower-resolution mips — textures lose
/// detail and, at the top of the range, effectively vanish into flat colour.
/// Negative bias sharpens them. 0 is the driver's own choice.
///
/// This writes the profile that already owns RobloxPlayerBeta.exe, the one the
/// NVIDIA Control Panel shows, rather than inventing a second profile that would
/// silently fight it. Only when no profile owns Roblox does it create "Zox" and
/// attach the executables.
///
/// The four settings are written together because the driver clamps a LOD bias
/// unless texture-filtering quality is "High quality", anisotropy is point
/// sampled and transparency supersampling is off (the same set Voidstrap
/// writes). The ORIGINAL values are saved before the first write and restored on
/// reset, so this never wipes a setting somebody chose in the Control Panel.
///
/// Values are stored in eighths (the driver's native unit): 8 = 1.0 bias.
/// </summary>
public static class NvidiaTextureDetail
{
    /// <summary>-4.0 bias — sharper than the driver default.</summary>
    public const int MinValue = -32;

    /// <summary>+15.0 bias — the lowest texture detail the driver accepts.</summary>
    public const int MaxValue = 120;

    private const string ProfileName = "Zox";

    private static readonly string[] RobloxExecutables =
        ["RobloxPlayerBeta.exe", "RobloxStudioBeta.exe"];

    // NVAPI setting ids. Names are the NVIDIA Control Panel's.
    private const uint SettingLodBias = 7573135;          // Texture filtering - LOD Bias
    private const uint SettingTextureQuality = 13510289;  // Texture filtering - Quality
    private const uint SettingAnisotropic = 282245910;    // Anisotropic filtering mode
    private const uint SettingTransparency = 282364549;   // Antialiasing - Transparency Supersampling

    private static readonly uint[] AllSettings =
        [SettingLodBias, SettingTextureQuality, SettingAnisotropic, SettingTransparency];

    /// <summary>True when an NVIDIA driver answered NVAPI on this machine.</summary>
    public static bool IsAvailable => NvApi.IsAvailable;

    /// <summary>Why <see cref="IsAvailable"/> is false. Empty when it is true.</summary>
    public static string UnavailableReason => NvApi.Failure;

    /// <summary>
    /// "Driver default" or the human bias, e.g. "LOD bias 15" for +15.0.
    /// Pure so the label can be unit-tested without a GPU.
    /// </summary>
    public static string Describe(int value) =>
        value == 0
            ? "Driver default"
            : string.Format(CultureInfo.InvariantCulture, "LOD bias {0:0.###}", value / 8.0);

    public static int Clamp(int value) => Math.Clamp(value, MinValue, MaxValue);

    /// <summary>Where the pre-Zox values are kept between sessions.</summary>
    public static string BackupPath =>
        Path.Combine(AppPaths.Instance.CacheDir, "nvidia_texture_detail.json");

    /// <summary>
    /// The LOD bias currently on the Roblox profile, in eighths. 0 when the
    /// setting is absent (driver default) or NVAPI is unavailable.
    /// </summary>
    public static int Read()
    {
        if (!NvApi.IsAvailable)
            return 0;

        if (NvApi.CreateSession(out IntPtr session) != NvStatus.Ok || session == IntPtr.Zero)
            return 0;

        try
        {
            if (NvApi.LoadSettings(session) != NvStatus.Ok)
                return 0;

            IntPtr profile = ResolveProfile(session, create: false);
            if (profile == IntPtr.Zero)
                return 0;

            // Verify it is a DWORD before trusting the union as a number.
            return TryReadSettings(session, profile, [SettingLodBias], out var values)
                   && values.TryGetValue(SettingLodBias, out var setting)
                   && setting is not null
                ? unchecked((int)setting.Value)
                : 0;
        }
        finally
        {
            NvApi.DestroySession(session);
        }
    }

    /// <summary>
    /// Write the bias to the Roblox driver profile. 0 restores whatever was
    /// there before Zox first wrote, so the reset is not a guess.
    /// </summary>
    public static bool Apply(int value, out string message)
    {
        value = Clamp(value);

        if (!NvApi.IsAvailable)
        {
            message = UnavailableReason.Length > 0
                ? UnavailableReason
                : "NVAPI is unavailable.";
            return false;
        }

        if (NvApi.CreateSession(out IntPtr session) != NvStatus.Ok || session == IntPtr.Zero)
        {
            message = "Could not open an NVIDIA driver settings session.";
            return false;
        }

        try
        {
            NvStatus status = NvApi.LoadSettings(session);
            if (status != NvStatus.Ok)
            {
                message = $"Could not read the NVIDIA driver settings ({status}).";
                return false;
            }

            IntPtr profile = ResolveProfile(session, create: value != 0);
            if (profile == IntPtr.Zero)
            {
                message = value == 0
                    ? "Roblox had no NVIDIA texture settings to reset."
                    : "No NVIDIA profile could be found or created for Roblox.";
                return value == 0;
            }

            var backup = LoadBackup();

            if (value == 0)
            {
                if (backup is null)
                {
                    message = "Texture detail is already at the NVIDIA driver default.";
                    return true;
                }

                foreach (uint id in AllSettings)
                {
                    backup.TryGetValue(id, out uint? original);
                    NvStatus restored = original is uint previous
                        ? NvApi.SetDwordSetting(session, profile, id, previous)
                        : NvApi.DeleteSetting(session, profile, id);

                    if (restored is not NvStatus.Ok and not NvStatus.SettingNotFound)
                    {
                        message = DescribeFailure("restore", id, restored);
                        return false;
                    }
                }
            }
            else
            {
                // First write only: remember what the user had before Zox touched
                // the profile, so reset can put it back exactly.
                if (backup is null)
                {
                    backup = CaptureOriginals(session, profile);
                    if (backup is null)
                    {
                        message = "Could not read the current NVIDIA profile values.";
                        return false;
                    }
                    SaveBackup(backup);
                }

                var values = new (uint Id, uint Value)[]
                {
                    (SettingLodBias, unchecked((uint)value)),
                    (SettingTextureQuality, 20),
                    (SettingAnisotropic, 1),
                    (SettingTransparency, 8),
                };

                foreach (var (id, settingValue) in values)
                {
                    NvStatus set = NvApi.SetDwordSetting(session, profile, id, settingValue);
                    if (set != NvStatus.Ok)
                    {
                        message = DescribeFailure("set", id, set);
                        return false;
                    }
                }
            }

            status = NvApi.SaveSettings(session);
            if (status != NvStatus.Ok)
            {
                message = status == NvStatus.InvalidUserPrivilege
                    ? "Windows only lets an administrator change NVIDIA profiles. Zox is elevated, so this is the driver refusing — try again."
                    : $"The NVIDIA driver rejected the save ({status}).";
                return false;
            }

            if (value == 0)
            {
                DeleteBackup();
                message = "Texture detail restored to the NVIDIA driver default.";
                return true;
            }

            // Read it back: a save the driver "accepted" but did not store is the
            // failure mode a value label would otherwise hide.
            bool stuck = TryReadSettings(session, profile, [SettingLodBias], out var stored)
                         && stored.TryGetValue(SettingLodBias, out var lod)
                         && lod is uint actual
                         && actual == unchecked((uint)value);

            if (!stuck)
            {
                message = "The NVIDIA driver did not keep the texture detail value.";
                return false;
            }

            message = $"Texture detail set to {Describe(value)} — Roblox picks it up on its next launch.";
            return true;
        }
        finally
        {
            NvApi.DestroySession(session);
        }
    }

    /// <summary>
    /// The profile that owns RobloxPlayerBeta.exe (or Studio), falling back to a
    /// "Zox" profile and attaching both executables when asked to create one.
    /// </summary>
    private static IntPtr ResolveProfile(IntPtr session, bool create)
    {
        foreach (string executable in RobloxExecutables)
        {
            if (NvApi.FindApplication(session, executable, out IntPtr owner) == NvStatus.Ok
                && owner != IntPtr.Zero)
            {
                return owner;
            }
        }

        NvStatus status = NvApi.FindProfileByName(session, ProfileName, out IntPtr profile);
        if (status == NvStatus.Ok && profile != IntPtr.Zero)
            return create ? Attach(profile, session) : profile;

        if (!create)
            return IntPtr.Zero;

        if (NvApi.CreateProfile(session, ProfileName, out profile) != NvStatus.Ok
            || profile == IntPtr.Zero)
        {
            return IntPtr.Zero;
        }

        return Attach(profile, session);
    }

    private static IntPtr Attach(IntPtr profile, IntPtr session)
    {
        if (session == IntPtr.Zero)
            return profile;

        foreach (string executable in RobloxExecutables)
        {
            NvStatus status = NvApi.CreateApplication(session, profile, executable);
            if (status is not NvStatus.Ok and not NvStatus.ExecutableAlreadyInProfile)
            {
                // A profile we cannot attach Roblox to would never apply, so say
                // so by failing the resolve rather than writing a dead setting.
                return IntPtr.Zero;
            }
        }

        return profile;
    }

    // ------------------------------------------------------------- backup

    /// <summary>id → the value the user had before Zox wrote (null = absent).</summary>
    private static Dictionary<uint, uint?>? CaptureOriginals(IntPtr session, IntPtr profile)
    {
        if (!TryReadSettings(session, profile, AllSettings, out var live))
            return null;

        var backup = new Dictionary<uint, uint?>();
        foreach (uint id in AllSettings)
        {
            // A predefined value is the profile's own default, not a user choice:
            // recording it as "absent" makes reset delete the override, which
            // lands back on that same default.
            backup[id] = live.TryGetValue(id, out uint? value) && value is uint present
                ? present
                : null;
        }
        return backup;
    }

    private static Dictionary<uint, uint?>? LoadBackup()
    {
        try
        {
            if (!File.Exists(BackupPath))
                return null;
            return JsonSerializer.Deserialize<Dictionary<uint, uint?>>(
                File.ReadAllText(BackupPath));
        }
        catch (Exception)
        {
            // A corrupt backup is not a reason to wipe a profile: pretend there is
            // none and let the next apply take fresh originals.
            return null;
        }
    }

    private static void SaveBackup(Dictionary<uint, uint?> backup)
    {
        try
        {
            Directory.CreateDirectory(AppPaths.Instance.CacheDir);
            string temporary = BackupPath + ".tmp";
            File.WriteAllText(temporary, JsonSerializer.Serialize(backup));
            File.Move(temporary, BackupPath, overwrite: true);
        }
        catch (Exception)
        {
            // Best effort: the write itself can still succeed; only the exact
            // reset value is lost.
            DeleteBackup();
        }
    }

    private static void DeleteBackup()
    {
        try
        {
            File.Delete(BackupPath);
        }
        catch (Exception)
        {
            // Leaving a stale backup only means the next reset restores an older
            // value; it must never fail the user's action.
        }
    }

    // ------------------------------------------------------------- NVAPI read

    /// <summary>
    /// Read the requested DWORD settings off a profile. Each id is present only
    /// when the driver has a DWORD for it; null marks a predefined value.
    /// </summary>
    private static bool TryReadSettings(
        IntPtr session, IntPtr profile, IReadOnlyCollection<uint> wanted,
        out Dictionary<uint, uint?> values)
    {
        values = [];
        var ids = new HashSet<uint>(wanted);
        const int chunk = 128;
        IntPtr buffer = Marshal.AllocHGlobal(NvApi.SettingSize * chunk);
        try
        {
            uint index = 0;
            while (true)
            {
                uint count = chunk;
                for (int i = 0; i < chunk; i++)
                    NvApi.WriteSettingVersion(buffer, i);

                NvStatus status = NvApi.EnumSettings(session, profile, index, ref count, buffer);
                if (status == NvStatus.EndEnumeration)
                    return true;
                if (status != NvStatus.Ok || count > chunk)
                    return false;
                if (count == 0)
                    return true;

                for (int i = 0; i < (int)count; i++)
                {
                    uint id = NvApi.ReadSettingId(buffer, i);
                    if (!ids.Contains(id))
                        continue;
                    if (NvApi.ReadSettingType(buffer, i) != NvSettingType.Dword)
                        continue;      // a string setting of the same id is not ours
                    values[id] = NvApi.ReadSettingIsPredefined(buffer, i)
                        ? null
                        : NvApi.ReadSettingValue(buffer, i);
                }

                if (count < chunk)
                    return true;
                index += count;
            }
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }
    }

    private static string DescribeFailure(string verb, uint id, NvStatus status) =>
        status == NvStatus.InvalidUserPrivilege
            ? "Windows only lets an administrator change NVIDIA profiles."
            : $"Could not {verb} NVIDIA setting 0x{id:X8} ({status}).";
}
