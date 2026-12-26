using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace GlassIsland;

/// <summary>
/// Заряд игровых наушников MCHOSE, подключённых через свой USB-приёмник: Windows о нём не знает, его сообщает сам приёмник.
/// Запрос только читает состояние, настройки наушников не меняются. Фирменной программе он не мешает.
/// </summary>
public static class UsbHeadset
{
    // Один и тот же приёмник у V9, V9 PRO, S9 PRO и G9 PRO.
    private const string Receiver = "vid_291d&pid_385d";
    private const ushort StatusPage = 0xFF90;
    private const byte Report = 0x55, BatteryCommand = 0x65, ChargingState = 3, FullState = 4, AsleepState = 26;
    private const uint ReadWrite = 0xC0000000, ShareAll = 3, OpenExisting = 3, Overlapped = 0x40000000;
    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(1);

    public sealed record State(string Name, int Percent, bool Charging);

    /// <summary>null, если приёмника нет или наушники выключены.</summary>
    public static async Task<State?> ReadAsync(CancellationToken stop)
    {
        foreach (string path in Paths().Where(p => p.Contains(Receiver, StringComparison.OrdinalIgnoreCase)))
        {
            using var handle = CreateFile(path, ReadWrite, ShareAll, 0, OpenExisting, Overlapped, 0);
            if (handle.IsInvalid || LengthsOf(handle) is not { } size) continue;
            var name = new StringBuilder(126);
            string title = HidD_GetProductString(handle, name, name.Capacity * 2) && name.Length > 0 ? name.ToString().Trim() : "Наушники";
            try
            {
                using var limit = CancellationTokenSource.CreateLinkedTokenSource(stop);
                limit.CancelAfter(Wait);
                using var stream = new FileStream(handle, FileAccess.ReadWrite, 0, isAsync: true);
                var request = new byte[size.Output];
                (request[0], request[1], request[2]) = (Report, BatteryCommand, 1);
                await stream.WriteAsync(request, limit.Token);
                var answer = new byte[size.Input];
                while (await stream.ReadAsync(answer, limit.Token) >= 4)
                {
                    if (answer[0] != Report || answer[1] != BatteryCommand) continue; // сообщение о другом
                    if (answer[3] == AsleepState || answer[2] > 100) return null;
                    return new State(title, answer[2], answer[3] is ChargingState or FullState);
                }
            }
            catch (OperationCanceledException) when (!stop.IsCancellationRequested) { } // наушники молчат
            catch (IOException) { } // приёмник вынули
        }
        return null;
    }

    private static (int Input, int Output)? LengthsOf(SafeFileHandle handle)
    {
        if (!HidD_GetPreparsedData(handle, out nint data)) return null;
        var caps = new ushort[32]; // HIDP_CAPS: usage, страница, длины отчётов, дальше не нужно
        _ = HidP_GetCaps(data, caps);
        HidD_FreePreparsedData(data);
        return caps[1] == StatusPage && caps[2] >= 4 && caps[3] >= 3 ? (caps[2], caps[3]) : null;
    }

    private static string[] Paths()
    {
        HidD_GetHidGuid(out var hid);
        if (CM_Get_Device_Interface_List_Size(out int length, in hid, null, 0) != 0 || length <= 1) return [];
        var list = new char[length];
        return CM_Get_Device_Interface_List(in hid, null, list, length, 0) != 0 ? [] : new string(list).Split('\0', StringSplitOptions.RemoveEmptyEntries);
    }

    [DllImport("hid.dll")] private static extern void HidD_GetHidGuid(out Guid guid);
    [DllImport("hid.dll", CharSet = CharSet.Unicode)] private static extern bool HidD_GetProductString(SafeFileHandle device, StringBuilder text, int bytes);
    [DllImport("hid.dll")] private static extern bool HidD_GetPreparsedData(SafeFileHandle device, out nint data);
    [DllImport("hid.dll")] private static extern bool HidD_FreePreparsedData(nint data);
    [DllImport("hid.dll")] private static extern int HidP_GetCaps(nint data, [Out] ushort[] caps);
    [DllImport("cfgmgr32.dll", EntryPoint = "CM_Get_Device_Interface_List_SizeW", CharSet = CharSet.Unicode)] private static extern int CM_Get_Device_Interface_List_Size(out int length, in Guid kind, string? device, int flags);
    [DllImport("cfgmgr32.dll", EntryPoint = "CM_Get_Device_Interface_ListW", CharSet = CharSet.Unicode)] private static extern int CM_Get_Device_Interface_List(in Guid kind, string? device, [Out] char[] list, int length, int flags);
    [DllImport("kernel32.dll", EntryPoint = "CreateFileW", CharSet = CharSet.Unicode, SetLastError = true)] private static extern SafeFileHandle CreateFile(string path, uint access, uint share, nint security, uint creation, uint flags, nint template);
}
