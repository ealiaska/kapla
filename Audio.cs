using System.Diagnostics;
using System.Runtime.InteropServices;

namespace GlassIsland;

public sealed record AudioDevice(string Id, string Name, bool IsDefault);
public sealed record AppVolume(string Name, double Volume);

/// <summary>Громкость, микрофон и устройства вывода через Core Audio. Без устройства методы возвращают null.</summary>
public static class Audio
{
    private const int Render = 0, Capture = 1, Active = 1, ClsctxAll = 23;
    private static Guid _context = Guid.NewGuid();

    public static (double Volume, bool Muted)? GetMaster() => Read<(double, bool)>(Render, v =>
    {
        v.GetMasterVolumeLevelScalar(out float level);
        v.GetMute(out bool muted);
        return (level, muted);
    });

    public static void SetMaster(double volume) => Read(Render, v =>
    {
        v.SetMasterVolumeLevelScalar((float)Math.Clamp(volume, 0, 1), ref _context);
        v.SetMute(volume <= 0, ref _context);
        return true;
    });

    /// <summary>null, если микрофона нет.</summary>
    public static bool? IsMicMuted() => Read(Capture, v => { v.GetMute(out bool muted); return muted; });

    public static void SetMicMuted(bool muted)
    {
        // У Windows может быть два микрофона по умолчанию: обычный и для звонков. Глушим оба.
        foreach (int role in new[] { 0, 2 })
            Read(Capture, v => { v.SetMute(muted, ref _context); return true; }, role);
    }

    /// <summary>Основное устройство вывода; null, если его нет.</summary>
    public static string? OutputId()
    {
        if (Enumerator().GetDefaultAudioEndpoint(Render, 0, out var device) != 0) return null;
        device.GetId(out string id);
        return id;
    }

    /// <summary>Открывает службу основного устройства вывода. Ошибки COM обрабатывает вызывающий.</summary>
    public static (string Id, object Service)? OpenOutput(Guid service)
    {
        if (Enumerator().GetDefaultAudioEndpoint(Render, 0, out var device) != 0) return null;
        device.GetId(out string id);
        Check(device.Activate(ref service, ClsctxAll, 0, out object result));
        return (id, result);
    }

    public static List<AudioDevice> GetOutputs() => Try(() =>
    {
        var enumerator = Enumerator();
        string current = "";
        if (enumerator.GetDefaultAudioEndpoint(Render, 0, out var def) == 0) def.GetId(out current);
        Check(enumerator.EnumAudioEndpoints(Render, Active, out var all));
        all.GetCount(out int count);
        var result = new List<AudioDevice>();
        for (int i = 0; i < count; i++)
        {
            all.Item(i, out var device);
            device.GetId(out string id);
            result.Add(new AudioDevice(id, NameOf(device), id == current));
        }
        return result;
    }) ?? [];

    public static void SetOutput(string id) => Try(() =>
    {
        // Публичного способа сменить устройство у Windows нет; этим интерфейсом пользуются и системные настройки.
        var config = (IPolicyConfig)new PolicyConfigClient();
        for (int role = 0; role < 3; role++) Check(config.SetDefaultEndpoint(id, role));
        return config;
    });

    /// <summary>Программы, у которых сейчас открыт звук. Несколько сеансов одной программы сводятся в один.</summary>
    public static List<AppVolume> GetApps() => [.. Sessions()
        .GroupBy(s => s.Name, StringComparer.OrdinalIgnoreCase)
        .Select(g => new AppVolume(g.Key, g.Max(s => { s.Control.GetMasterVolume(out float v); return v; })))
        .OrderBy(a => a.Name, StringComparer.CurrentCultureIgnoreCase)];

    public static void SetApp(string name, double volume)
    {
        foreach (var session in Sessions().Where(s => s.Name.Equals(name, StringComparison.OrdinalIgnoreCase)))
        {
            session.Control.SetMasterVolume((float)Math.Clamp(volume, 0, 1), ref _context);
            session.Control.SetMute(volume <= 0, ref _context);
        }
    }

    private static List<(string Name, ISimpleAudioVolume Control)> Sessions() => Try(() =>
    {
        var result = new List<(string, ISimpleAudioVolume)>();
        if (Enumerator().GetDefaultAudioEndpoint(Render, 0, out var device) != 0) return result;
        var iid = typeof(IAudioSessionManager2).GUID;
        Check(device.Activate(ref iid, ClsctxAll, 0, out object manager));
        Check(((IAudioSessionManager2)manager).GetSessionEnumerator(out var sessions));
        sessions.GetCount(out int count);
        for (int i = 0; i < count; i++)
        {
            sessions.GetSession(i, out object session);
            var control = (IAudioSessionControl2)session;
            control.GetState(out int state);
            control.GetProcessId(out int pid);
            if (state == 2 || pid == 0) continue; // закончился либо системные звуки
            if (ProcessName(pid) is { } name) result.Add((name, (ISimpleAudioVolume)session));
        }
        return result;
    }) ?? [];

    private static string? ProcessName(int pid)
    {
        try
        {
            using var process = Process.GetProcessById(pid);
            string name = process.ProcessName;
            try { name = process.MainModule?.FileVersionInfo.FileDescription is { Length: > 0 and < 40 } text ? text : name; }
            catch (System.ComponentModel.Win32Exception) { } // программа с правами администратора: хватит имени файла
            return name;
        }
        catch (Exception e) when (e is ArgumentException or InvalidOperationException) { return null; }
    }

    private static string NameOf(IMMDevice device)
    {
        Check(device.OpenPropertyStore(0, out var store));
        var key = new PropertyKey { Format = new Guid("a45c254e-df1c-4efd-8020-67d146a850e0"), Id = 14 };
        Check(store.GetValue(ref key, out var value));
        try { return Marshal.PtrToStringUni(value.Pointer) ?? "Устройство"; }
        finally { PropVariantClear(ref value); }
    }

    private static T? Read<T>(int flow, Func<IAudioEndpointVolume, T> action, int role = 0) where T : struct
    {
        try
        {
            if (Enumerator().GetDefaultAudioEndpoint(flow, role, out var device) != 0) return null;
            var iid = typeof(IAudioEndpointVolume).GUID;
            Check(device.Activate(ref iid, ClsctxAll, 0, out object volume));
            return action((IAudioEndpointVolume)volume);
        }
        catch (Exception e) when (e is COMException or InvalidCastException)
        {
            return null; // устройство только что отключили
        }
    }

    private static T? Try<T>(Func<T> action) where T : class
    {
        try { return action(); }
        catch (Exception e) when (e is COMException or InvalidCastException)
        {
            Settings.Log(e);
            return null;
        }
    }

    private static IMMDeviceEnumerator Enumerator() => (IMMDeviceEnumerator)new MMDeviceEnumerator();
    private static void Check(int result) => Marshal.ThrowExceptionForHR(result);

    [DllImport("ole32.dll")] private static extern int PropVariantClear(ref PropVariant value);

    [StructLayout(LayoutKind.Sequential)] private struct PropertyKey { public Guid Format; public int Id; }
    [StructLayout(LayoutKind.Sequential)] private struct PropVariant { public long Type; public nint Pointer; public nint Extra; }

    [ComImport, Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")] private class MMDeviceEnumerator;
    [ComImport, Guid("870af99c-171d-4f9e-af0d-e63df40c2bc9")] private class PolicyConfigClient;

    [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDeviceEnumerator
    {
        [PreserveSig] int EnumAudioEndpoints(int flow, int states, out IMMDeviceCollection devices);
        [PreserveSig] int GetDefaultAudioEndpoint(int flow, int role, out IMMDevice device);
    }

    [ComImport, Guid("0BD7A1BE-7A1A-44DB-8397-CC5392387B5E"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDeviceCollection
    {
        void GetCount(out int count);
        void Item(int index, out IMMDevice device);
    }

    [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDevice
    {
        [PreserveSig] int Activate(ref Guid iid, int context, nint parameters, [MarshalAs(UnmanagedType.IUnknown)] out object result);
        [PreserveSig] int OpenPropertyStore(int access, out IPropertyStore store);
        void GetId([MarshalAs(UnmanagedType.LPWStr)] out string id);
    }

    [ComImport, Guid("886d8eeb-8cf2-4446-8d02-cdba1dbdcf99"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IPropertyStore
    {
        void GetCount(out int count);
        void GetAt(int index, out PropertyKey key);
        [PreserveSig] int GetValue(ref PropertyKey key, out PropVariant value);
    }

    // Порядок методов повторяет системный: по нему COM находит нужный.
    [ComImport, Guid("5CDF2C82-841E-4546-9722-0CF74078229A"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioEndpointVolume
    {
        void RegisterControlChangeNotify(nint notify);
        void UnregisterControlChangeNotify(nint notify);
        void GetChannelCount(out int count);
        void SetMasterVolumeLevel(float level, ref Guid context);
        void SetMasterVolumeLevelScalar(float level, ref Guid context);
        void GetMasterVolumeLevel(out float level);
        void GetMasterVolumeLevelScalar(out float level);
        void SetChannelVolumeLevel(int channel, float level, ref Guid context);
        void SetChannelVolumeLevelScalar(int channel, float level, ref Guid context);
        void GetChannelVolumeLevel(int channel, out float level);
        void GetChannelVolumeLevelScalar(int channel, out float level);
        [PreserveSig] int SetMute([MarshalAs(UnmanagedType.Bool)] bool mute, ref Guid context);
        void GetMute([MarshalAs(UnmanagedType.Bool)] out bool mute);
    }

    [ComImport, Guid("77AA99A0-1BD6-484F-8BC7-2C654C9A9B6F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioSessionManager2
    {
        void GetAudioSessionControl(nint id, int flags, out nint control);
        void GetSimpleAudioVolume(nint id, int flags, out nint volume);
        [PreserveSig] int GetSessionEnumerator(out IAudioSessionEnumerator sessions);
    }

    [ComImport, Guid("E2F5BB11-0570-40CA-ACDD-3AA01277DEE8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioSessionEnumerator
    {
        void GetCount(out int count);
        void GetSession(int index, [MarshalAs(UnmanagedType.IUnknown)] out object session);
    }

    [ComImport, Guid("bfb7ff88-7239-4fc9-8fa2-07c950be9c6d"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioSessionControl2
    {
        void GetState(out int state);
        void GetDisplayName(out nint name);
        void SetDisplayName(nint name, nint context);
        void GetIconPath(out nint path);
        void SetIconPath(nint path, nint context);
        void GetGroupingParam(out Guid group);
        void SetGroupingParam(nint group, nint context);
        void RegisterAudioSessionNotification(nint notify);
        void UnregisterAudioSessionNotification(nint notify);
        void GetSessionIdentifier(out nint id);
        void GetSessionInstanceIdentifier(out nint id);
        [PreserveSig] int GetProcessId(out int id);
    }

    [ComImport, Guid("87CE5498-68D6-44E5-9215-6DA47EF883D8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface ISimpleAudioVolume
    {
        [PreserveSig] int SetMasterVolume(float level, ref Guid context);
        [PreserveSig] int GetMasterVolume(out float level);
        [PreserveSig] int SetMute([MarshalAs(UnmanagedType.Bool)] bool mute, ref Guid context);
    }

    [ComImport, Guid("f8679f50-850a-41cf-9c72-430f290290c8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IPolicyConfig
    {
        void Unused1(); void Unused2(); void Unused3(); void Unused4(); void Unused5();
        void Unused6(); void Unused7(); void Unused8(); void Unused9(); void Unused10();
        [PreserveSig] int SetDefaultEndpoint([MarshalAs(UnmanagedType.LPWStr)] string id, int role);
    }
}
