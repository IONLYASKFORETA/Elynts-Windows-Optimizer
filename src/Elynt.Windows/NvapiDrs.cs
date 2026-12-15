using System.Runtime.InteropServices;
using Elynt.Core.Drivers;

namespace Elynt.Windows;

/// <summary>
/// NVIDIA's driver settings database (DRS) through NVAPI (<c>nvapi64.dll</c>), loaded at runtime from the installed
/// driver, which puts it in System32. It is never shipped with the app. Functions are found through
/// <c>nvapi_QueryInterface</c> by the ids in NVIDIA's public <c>nvapi_interface.h</c>, and the structures are laid out
/// as NVIDIA's public <c>nvapi.h</c> declares them (github.com/NVIDIA/nvapi); only DWORD settings are read or written.
/// One session serves the service's whole life, and <see cref="NvidiaDriverSettings"/>, which takes turns on it, loads
/// it before each read or change. Saving needs admin, which the service has.
/// Not yet verified on real NVIDIA hardware.
/// </summary>
public sealed unsafe partial class NvapiDrs : INvidiaDrs, IDisposable
{
    // Function ids, from nvapi_interface.h.
    private const uint Initialize = 0x0150E828;
    private const uint GetErrorMessage = 0x6C2D048C;
    private const uint CreateSession = 0x0694D52E;
    private const uint DestroySession = 0xDAD9CFF8;
    private const uint LoadSettings = 0x375DBD6B;
    private const uint SaveSettings = 0xFCBC7E14;
    private const uint CreateProfile = 0xCC176068;
    private const uint DeleteProfileId = 0x17093206;
    private const uint GetCurrentGlobalProfile = 0x617BFF9F;
    private const uint GetProfileInfo = 0x61CD6FD6;
    private const uint FindProfileByName = 0x7E4A9A0B;
    private const uint CreateApplication = 0x4347A9DE;
    private const uint FindApplicationByName = 0xEEE566B2;
    private const uint SetSettingId = 0x577DD202;
    private const uint GetSettingId = 0x73BF8338;
    private const uint DeleteProfileSetting = 0xE4A26362;
    private const uint RestoreProfileDefaultSetting = 0x53F0381E;

    // NvAPI_Status values.
    private const int Ok = 0;
    private const int SettingNotFound = -160;
    private const int ProfileNotFound = -163;
    private const int ExecutableNotFound = -166;

    /// <summary>NVAPI_UNICODE_STRING_MAX: an NvAPI_UnicodeString is this many UTF-16 units.</summary>
    private const int UnicodeChars = 2048;

    private const int UnicodeBytes = UnicodeChars * sizeof(char);

    // NVDRS_SETTING_V1: version, settingName, settingId, settingType, settingLocation, isCurrentPredefined,
    // isPredefinedValid, then the predefined and current values, each a 4100-byte union.
    private const int SettingSize = 12320;
    private const uint SettingVersion = SettingSize | (1u << 16);
    private const int SettingIdAt = 4 + UnicodeBytes;
    private const int SettingTypeAt = SettingIdAt + 4;
    private const int SettingLocationAt = SettingTypeAt + 4;
    private const int IsCurrentPredefinedAt = SettingLocationAt + 4;
    private const int CurrentValueAt = IsCurrentPredefinedAt + 8 + 4100;
    private const uint DwordType = 0;

    // NVDRS_PROFILE_V1: version, profileName, gpuSupport, isPredefined, numOfApps, numOfSettings.
    private const int ProfileSize = 4116;
    private const uint ProfileVersion = ProfileSize | (1u << 16);
    private const int ProfileNameAt = 4;
    private const int NumOfSettingsAt = ProfileNameAt + UnicodeBytes + 12;

    // NVDRS_APPLICATION_V4: version, isPredefined, appName, userFriendlyName, launcher, fileInFolder, flags, commandLine.
    private const int ApplicationSize = 20492;
    private const uint ApplicationVersion = ApplicationSize | (4u << 16);
    private const int AppNameAt = 8;
    private const int UserFriendlyNameAt = AppNameAt + UnicodeBytes;

    private readonly nint _queryInterface;
    private readonly Dictionary<uint, nint> _functions = [];
    private nint _session;

    public string? UnavailableReason { get; }

    public NvapiDrs()
    {
        if (!OperatingSystem.IsWindows())
        {
            UnavailableReason = "NVIDIA's driver settings need Windows.";
            return;
        }
        if (!NativeLibrary.TryLoad(Path.Combine(Environment.SystemDirectory, "nvapi64.dll"), out var library) ||
            !NativeLibrary.TryGetExport(library, "nvapi_QueryInterface", out _queryInterface))
        {
            UnavailableReason = "NVIDIA's driver settings aren't available: no NVIDIA driver was found.";
            return;
        }

        try
        {
            var status = ((delegate* unmanaged[Cdecl]<int>)Function(Initialize))();
            if (status == Ok)
            {
                nint session;
                status = ((delegate* unmanaged[Cdecl]<nint*, int>)Function(CreateSession))(&session);
                _session = status == Ok ? session : 0;
            }
            if (status != Ok)
                UnavailableReason = $"NVIDIA's driver settings aren't available: the NVIDIA driver didn't start them ({ErrorText(status)}).";
        }
        catch (EntryPointNotFoundException)
        {
            UnavailableReason = "NVIDIA's driver settings aren't available: the NVIDIA driver is too old.";
        }
    }

    public void Load() => Check(((delegate* unmanaged[Cdecl]<nint, int>)Function(LoadSettings))(Session), "load its settings");

    public void Save() => Check(((delegate* unmanaged[Cdecl]<nint, int>)Function(SaveSettings))(Session), "save its settings");

    public string GlobalProfile()
    {
        nint profile;
        Check(((delegate* unmanaged[Cdecl]<nint, nint*, int>)Function(GetCurrentGlobalProfile))(Session, &profile), "find its global profile");
        return Info(profile).Name;
    }

    public string? FindApplication(string exePath)
    {
        var name = Unicode(AppPath(exePath));
        var application = new byte[ApplicationSize];
        nint profile;
        int status;
        fixed (char* appName = name)
        fixed (byte* app = application)
        {
            *(uint*)app = ApplicationVersion;
            status = ((delegate* unmanaged[Cdecl]<nint, char*, nint*, byte*, int>)Function(FindApplicationByName))(Session, appName, &profile, app);
        }
        if (status == ExecutableNotFound)
            return null;
        Check(status, $"look up {Path.GetFileName(exePath)}");
        return Info(profile).Name;
    }

    /// <summary>
    /// Adds the .exe by its file name, as NVIDIA Control Panel's "Add" does, so the driver matches the game wherever it
    /// is installed.
    /// </summary>
    public void AddApplication(string profile, string exePath)
    {
        var handle = TryProfile(profile) ?? NewProfile(profile);
        var application = new byte[ApplicationSize];
        fixed (byte* app = application)
        {
            *(uint*)app = ApplicationVersion;
            WriteText(app + AppNameAt, Path.GetFileName(exePath).ToLowerInvariant());
            WriteText(app + UserFriendlyNameAt, Path.GetFileNameWithoutExtension(exePath));
            Check(((delegate* unmanaged[Cdecl]<nint, nint, byte*, int>)Function(CreateApplication))(Session, handle, app),
                $"add {Path.GetFileName(exePath)} to a profile");
        }
    }

    public void DeleteProfile(string profile) =>
        Check(((delegate* unmanaged[Cdecl]<nint, nint, int>)Function(DeleteProfileId))(Session, Profile(profile)), "delete a profile");

    public int SettingCount(string profile) => Info(Profile(profile)).Settings;

    public NvidiaSetting? GetSetting(string profile, uint setting)
    {
        var handle = Profile(profile);
        var buffer = new byte[SettingSize];
        fixed (byte* read = buffer)
        {
            *(uint*)read = SettingVersion;
            var status = ((delegate* unmanaged[Cdecl]<nint, nint, uint, byte*, int>)Function(GetSettingId))(Session, handle, setting, read);
            if (status == SettingNotFound)
                return null;
            Check(status, $"read setting {setting:X8}");
            if (*(uint*)(read + SettingTypeAt) != DwordType)
                throw new InvalidOperationException($"NVIDIA's setting {setting:X8} isn't a number, so the app can't read it.");
            var location = *(uint*)(read + SettingLocationAt) switch
            {
                0 => NvidiaSettingLocation.CurrentProfile,
                1 => NvidiaSettingLocation.GlobalProfile,
                2 => NvidiaSettingLocation.BaseProfile,
                _ => NvidiaSettingLocation.Default,
            };
            return new NvidiaSetting(*(uint*)(read + CurrentValueAt), location, *(uint*)(read + IsCurrentPredefinedAt) != 0);
        }
    }

    public void SetSetting(string profile, uint setting, uint value)
    {
        var handle = Profile(profile);
        var buffer = new byte[SettingSize];
        fixed (byte* write = buffer)
        {
            *(uint*)write = SettingVersion;
            *(uint*)(write + SettingIdAt) = setting;
            *(uint*)(write + SettingTypeAt) = DwordType;
            *(uint*)(write + CurrentValueAt) = value;
            Check(((delegate* unmanaged[Cdecl]<nint, nint, byte*, int>)Function(SetSettingId))(Session, handle, write), $"change setting {setting:X8}");
        }
    }

    public void DeleteSetting(string profile, uint setting)
    {
        var status = ((delegate* unmanaged[Cdecl]<nint, nint, uint, int>)Function(DeleteProfileSetting))(Session, Profile(profile), setting);
        if (status != SettingNotFound)
            Check(status, $"clear setting {setting:X8}");
    }

    public void RestoreDefaultSetting(string profile, uint setting)
    {
        var status = ((delegate* unmanaged[Cdecl]<nint, nint, uint, int>)Function(RestoreProfileDefaultSetting))(Session, Profile(profile), setting);
        if (status != SettingNotFound)
            Check(status, $"put back NVIDIA's value of setting {setting:X8}");
    }

    public void Dispose()
    {
        if (_session == 0)
            return;
        ((delegate* unmanaged[Cdecl]<nint, int>)Function(DestroySession))(_session);
        _session = 0;
    }

    private nint Session => _session != 0 ? _session : throw new InvalidOperationException(UnavailableReason ?? "NVIDIA's driver settings are closed.");

    /// <summary>A full path the way NVAPI's FindApplicationByName asks for it, with forward slashes.</summary>
    private static string AppPath(string exePath) => exePath.Replace('\\', '/');

    private nint Profile(string name) =>
        TryProfile(name) ?? throw new InvalidOperationException($"NVIDIA's driver has no profile named \"{name}\".");

    private nint? TryProfile(string name)
    {
        var text = Unicode(name);
        nint profile;
        int status;
        fixed (char* profileName = text)
            status = ((delegate* unmanaged[Cdecl]<nint, char*, nint*, int>)Function(FindProfileByName))(Session, profileName, &profile);
        if (status == ProfileNotFound)
            return null;
        Check(status, "look up a profile");
        return profile;
    }

    private nint NewProfile(string name)
    {
        var buffer = new byte[ProfileSize];
        nint profile;
        fixed (byte* info = buffer)
        {
            *(uint*)info = ProfileVersion;
            WriteText(info + ProfileNameAt, name);
            Check(((delegate* unmanaged[Cdecl]<nint, byte*, nint*, int>)Function(CreateProfile))(Session, info, &profile), "make a profile");
        }
        return profile;
    }

    private (string Name, int Settings) Info(nint profile)
    {
        var buffer = new byte[ProfileSize];
        fixed (byte* info = buffer)
        {
            *(uint*)info = ProfileVersion;
            Check(((delegate* unmanaged[Cdecl]<nint, nint, byte*, int>)Function(GetProfileInfo))(Session, profile, info), "read a profile");
            return (ReadText(info + ProfileNameAt), (int)*(uint*)(info + NumOfSettingsAt));
        }
    }

    /// <summary>An NvAPI_UnicodeString: the text, then zeros to its full length.</summary>
    private static char[] Unicode(string text)
    {
        if (text.Length >= UnicodeChars)
            throw new InvalidOperationException("The name is too long for NVIDIA's driver settings.");
        var buffer = new char[UnicodeChars];
        text.CopyTo(buffer);
        return buffer;
    }

    private static void WriteText(byte* at, string text) => Unicode(text).CopyTo(new Span<char>(at, UnicodeChars));

    private static string ReadText(byte* at)
    {
        var text = new ReadOnlySpan<char>(at, UnicodeChars);
        var end = text.IndexOf('\0');
        return new string(end < 0 ? text : text[..end]);
    }

    /// <summary>
    /// The NVAPI function with this id. Once the settings are known to be unavailable, every call says why: a call
    /// looks its function up before its session, and NVAPI gives no functions out when it didn't start.
    /// </summary>
    private nint Function(uint id)
    {
        if (UnavailableReason is not null)
            throw new InvalidOperationException(UnavailableReason);
        if (_functions.TryGetValue(id, out var known))
            return known;
        var function = _queryInterface == 0 ? 0 : ((delegate* unmanaged[Cdecl]<uint, nint>)_queryInterface)(id);
        return function != 0 ? _functions[id] = function : throw new EntryPointNotFoundException($"nvapi64.dll has no function {id:X8}.");
    }

    private void Check(int status, string what)
    {
        if (status != Ok)
            throw new InvalidOperationException($"NVIDIA's driver couldn't {what} ({ErrorText(status)}).");
    }

    private string ErrorText(int status)
    {
        var text = stackalloc byte[64];
        try
        {
            if (((delegate* unmanaged[Cdecl]<int, byte*, int>)Function(GetErrorMessage))(status, text) == Ok &&
                Marshal.PtrToStringAnsi((nint)text) is { Length: > 0 } message)
                return $"{message}, NVAPI code {status}";
        }
        catch (EntryPointNotFoundException)
        {
        }
        return $"NVAPI code {status}";
    }
}
