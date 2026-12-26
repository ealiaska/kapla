using System.Runtime.InteropServices;
using Windows.Devices.Bluetooth;
using Windows.Devices.Enumeration;

namespace GlassIsland;

/// <param name="Percent">null, если устройство не сообщает заряд.</param>
/// <param name="Connected">Заряд стал известен впервые после подключения.</param>
public sealed record PhoneState(string Name, PhoneKind Kind, int? Percent, bool Charging, bool Connected);

/// <summary>Подключённые наушники и колонки Bluetooth и наушники с USB-приёмником, их вид и заряд.</summary>
public sealed class Headphones : IDisposable
{
    // Те же свойства, по которым заряд показывают «Параметры» Windows. Открытого имени у первого нет.
    private const string BatteryKey = "{104EA319-6EE2-4701-BD47-8DDBF425BBE5} 2", ContainerKey = "System.Devices.ContainerId", AepContainerKey = "System.Devices.Aep.ContainerId";
    private static readonly TimeSpan Refresh = TimeSpan.FromMinutes(5), Retry = TimeSpan.FromSeconds(4);
    private static readonly TimeSpan UsbRefresh = TimeSpan.FromSeconds(15), UsbRetry = TimeSpan.FromSeconds(5);
    private const int Attempts = 6, UsbMisses = 2;

    private readonly CancellationTokenSource _stop = new();
    private readonly Dictionary<string, CancellationTokenSource> _connected = [];
    private DeviceWatcher? _watcher;
    private volatile bool _listed; // подключённые до запуска виджета уже перечислены

    /// <summary>Приходит из фонового потока.</summary>
    public event Action<PhoneState>? Level;
    /// <summary>Наушники отключились. Приходит из фонового потока.</summary>
    public event Action<string>? Gone;

    public void Start()
    {
        _ = Task.Run(FollowUsbAsync);
        try
        {
            _watcher = DeviceInformation.CreateWatcher(BluetoothDevice.GetDeviceSelectorFromConnectionStatus(BluetoothConnectionStatus.Connected), [AepContainerKey]);
            _watcher.Added += (_, device) => Follow(device, _listed);
            _watcher.Updated += (_, _) => { }; // без этого обработчика Windows не присылает Removed
            _watcher.Removed += (_, device) => Forget(device.Id);
            _watcher.EnumerationCompleted += (_, _) => _listed = true;
            _watcher.Start();
        }
        catch (COMException e) { Settings.Log(e); } // Bluetooth в компьютере может не быть
    }

    /// <summary>Приёмник остаётся в компьютере и когда наушники выключены, поэтому их приходится спрашивать.</summary>
    private async Task FollowUsbAsync()
    {
        string? name = null;
        int misses = 0;
        bool first = true;
        try
        {
            while (true)
            {
                if (await UsbHeadset.ReadAsync(_stop.Token) is { } state)
                {
                    if (name is not null && name != state.Name) Gone?.Invoke(name);
                    Level?.Invoke(new PhoneState(state.Name, PhoneKind.Headset, state.Percent, state.Charging, !first && name is null));
                    (name, misses) = (state.Name, 0);
                }
                else if (name is not null && ++misses >= UsbMisses) // один пропущенный ответ ещё не отключение
                {
                    Gone?.Invoke(name);
                    name = null;
                }
                first = false;
                await Task.Delay(name is null || misses > 0 ? UsbRetry : UsbRefresh, _stop.Token);
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception e) { Settings.Log(e); }
    }

    private void Follow(DeviceInformation device, bool justConnected)
    {
        var stop = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token);
        lock (_connected)
        {
            if (!_connected.TryAdd(device.Id, stop)) return;
        }
        _ = FollowAsync(device, justConnected, stop.Token);
    }

    private void Forget(string id)
    {
        lock (_connected)
        {
            if (!_connected.Remove(id, out var stop)) return;
            stop.Cancel();
        }
    }

    private async Task FollowAsync(DeviceInformation device, bool justConnected, CancellationToken stop)
    {
        bool known = false, shown = false;
        PhoneKind kind;
        try
        {
            using (var bluetooth = await BluetoothDevice.FromIdAsync(device.Id))
            {
                if (bluetooth?.ClassOfDevice is not { MajorClass: BluetoothMajorClass.AudioVideo } type) return;
                kind = PhoneIcon.KindOf(device.Name, type.MinorClass);
            }
            stop.ThrowIfCancellationRequested();
            Level?.Invoke(new PhoneState(device.Name, kind, null, false, false)); // значок виден сразу, заряд придёт позже
            shown = true;
            if (!device.Properties.TryGetValue(AepContainerKey, out var value) || value is not Guid container) return;

            // Сразу после подключения заряд ещё не известен.
            for (int attempt = 0; ; attempt++)
            {
                if (await ReadAsync(container) is { } percent)
                {
                    stop.ThrowIfCancellationRequested();
                    Level?.Invoke(new PhoneState(device.Name, kind, percent, false, justConnected && !known));
                    known = true;
                }
                await Task.Delay(known || attempt >= Attempts ? Refresh : Retry, stop);
            }
        }
        catch (OperationCanceledException) { if (shown) Gone?.Invoke(device.Name); }
        catch (Exception e) when (e is COMException or UnauthorizedAccessException) { Settings.Log(e); }
    }

    /// <summary>Заряд хранится не у самого устройства, а у одной из его служб. Их объединяет общий контейнер.</summary>
    private static async Task<int?> ReadAsync(Guid container)
    {
        var parts = await DeviceInformation.FindAllAsync($"{ContainerKey}:=\"{{{container}}}\"", [BatteryKey], DeviceInformationKind.Device);
        foreach (var part in parts)
            if (part.Properties.TryGetValue(BatteryKey, out var value) && value is byte percent and <= 100) return percent;
        return null;
    }

    public void Dispose()
    {
        _stop.Cancel();
        if (_watcher?.Status is DeviceWatcherStatus.Started or DeviceWatcherStatus.EnumerationCompleted) _watcher.Stop();
    }
}
