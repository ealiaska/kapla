using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace GlassIsland;

/// <summary>
/// Конвертер файлов DragShift (исходники без изменений в папке dragshift). Работает отдельным процессом со своим значком в трее,
/// запускается и закрывается вместе с виджетом.
/// </summary>
public sealed class Converter : IDisposable
{
    private const int ExtendedLimits = 9, PowerThrottlingClass = 4;
    private const uint ExecutionSpeed = 1;
    private const uint KillOnClose = 0x2000, SilentBreakaway = 0x1000;

    private readonly nint _job;
    private readonly Process _process;

    private Converter(string exe)
    {
        // Windows закроет конвертер, даже если виджет упадёт. Программы, которые он открыл сам (например, Word), это не касается.
        _job = CreateJobObject(0, null);
        var limits = new JobLimits { Flags = KillOnClose | SilentBreakaway };
        if (_job == 0 || !SetInformationJobObject(_job, ExtendedLimits, ref limits, Marshal.SizeOf<JobLimits>())) throw new Win32Exception();
        _process = Process.Start(new ProcessStartInfo(exe, "--quiet") { UseShellExecute = false, WorkingDirectory = Path.GetDirectoryName(exe) })!;
        if (!AssignProcessToJobObject(_job, _process.Handle)) Settings.Log(new Win32Exception());
        // Программу без окон Windows 11 считает фоновой и придерживает ради экономии. Конвертер должен отвечать на жест сразу.
        var fullSpeed = new PowerThrottling { Version = 1, Mask = ExecutionSpeed };
        if (!SetProcessInformation(_process.Handle, PowerThrottlingClass, ref fullSpeed, Marshal.SizeOf<PowerThrottling>())) Settings.Log(new Win32Exception());
    }

    /// <summary>Возвращает null, если конвертера рядом нет или он не запустился: виджет работает и без него.</summary>
    public static Converter? Start()
    {
        string exe = Path.Combine(AppContext.BaseDirectory, "dragshift", "DragShift.exe");
        if (!File.Exists(exe)) return null;
        try
        {
            // Окно первого запуска по умолчанию включает собственный автозапуск, а DragShift здесь запускает виджет.
            using (var key = Registry.CurrentUser.CreateSubKey(@"Software\DragShift\DragShift"))
                if (key.GetValue("welcomed") is null) key.SetValue("welcomed", "true");
            return new Converter(exe);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Security.SecurityException or Win32Exception)
        {
            Settings.Log(e);
            return null;
        }
    }

    /// <summary>Команды выхода у DragShift нет, его закрывает Windows вместе с заданием. Готовые файлы он пишет через временные, оригиналы не меняет.</summary>
    public void Dispose()
    {
        CloseHandle(_job);
        _process.Dispose();
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PowerThrottling
    {
        public uint Version, Mask, State;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct JobLimits
    {
        public long ProcessTime, JobTime;
        public uint Flags;
        public nuint MinimumWorkingSet, MaximumWorkingSet;
        public uint ActiveProcesses;
        public nuint Affinity;
        public uint PriorityClass, SchedulingClass;
        public ulong ReadOperations, WriteOperations, OtherOperations, ReadBytes, WriteBytes, OtherBytes;
        public nuint ProcessMemory, JobMemory, PeakProcessMemory, PeakJobMemory;
    }

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)] private static extern nint CreateJobObject(nint security, string? name);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern bool SetInformationJobObject(nint job, int kind, ref JobLimits limits, int size);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern bool AssignProcessToJobObject(nint job, nint process);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern bool SetProcessInformation(nint process, int kind, ref PowerThrottling value, int size);
    [DllImport("kernel32.dll")] private static extern bool CloseHandle(nint handle);
}
