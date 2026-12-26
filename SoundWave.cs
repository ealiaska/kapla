using System.Numerics;
using System.Runtime.InteropServices;

namespace GlassIsland;

/// <summary>
/// Уровни пяти полос частот того, что сейчас звучит на компьютере. Звук не сохраняется: в памяти живут последние 43 мс.
/// </summary>
public sealed class SoundWave : IDisposable
{
    public const int Bands = 5;
    private const int Size = 2048, Period = 33; // отсчётов в одном замере и миллисекунд между замерами
    private const double Range = 24, Quietest = -58; // дБ: высота столбика и порог тишины
    private static readonly double[] Edges = [40, 130, 400, 1200, 3600, 12000];

    private readonly float[] _ring = new float[Size];
    private readonly Complex[] _spectrum = new Complex[Size];
    private readonly double[] _loudest = new double[Bands], _levels = new double[Bands];
    private CancellationTokenSource? _stop;
    private int _at;

    /// <summary>Новые уровни от 0 до 1. Приходит из фонового потока и только когда что-то изменилось.</summary>
    public event Action<double[]>? Changed;

    public void Run(bool on)
    {
        if (on == _stop is not null) return;
        if (!on)
        {
            _stop!.Cancel();
            _stop = null;
            return;
        }
        _stop = new CancellationTokenSource();
        var token = _stop.Token;
        new Thread(() => Listen(token)) { IsBackground = true, Name = "Эквалайзер", Priority = ThreadPriority.BelowNormal }.Start();
    }

    public void Dispose() => Run(false);

    private void Listen(CancellationToken token)
    {
        lock (_ring) // прежний поток мог ещё не закончить
        {
            Array.Fill(_loudest, Quietest);
            while (!token.IsCancellationRequested)
            {
                try { ListenToDevice(token); }
                catch (Exception e) when (e is COMException or InvalidCastException) { } // устройство отключили или сменили
                Array.Clear(_ring);
                Array.Clear(_levels);
                if (!token.IsCancellationRequested) Changed?.Invoke(new double[Bands]);
                token.WaitHandle.WaitOne(1000);
            }
        }
    }

    /// <summary>Слушает устройство вывода, пока оно остаётся основным.</summary>
    private void ListenToDevice(CancellationToken token)
    {
        if (Audio.OpenOutput(typeof(IAudioClient).GUID) is not { } output) return;
        var client = (IAudioClient)output.Service;
        IAudioCaptureClient? capture = null;
        Marshal.ThrowExceptionForHR(client.GetMixFormat(out nint formatPointer));
        try
        {
            var format = Marshal.PtrToStructure<WaveFormat>(formatPointer);
            // Windows смешивает звук в числах float; другой формат бывает только у экзотических драйверов.
            bool isFloat = format.Tag == 3 || format.Tag == 0xFFFE && Marshal.ReadInt32(formatPointer, 24) == 3;
            if (!isFloat || format.Bits != 32) { token.WaitHandle.WaitOne(30_000); return; }

            const int shared = 0, loopback = 0x20000;
            Marshal.ThrowExceptionForHR(client.Initialize(shared, loopback, 2_000_000, 0, formatPointer, 0));
            var iid = typeof(IAudioCaptureClient).GUID;
            Marshal.ThrowExceptionForHR(client.GetService(ref iid, out object service));
            capture = (IAudioCaptureClient)service;
            Marshal.ThrowExceptionForHR(client.Start());

            int silent = 0;
            for (int tick = 1; !token.WaitHandle.WaitOne(Period); tick++)
            {
                if (tick % 30 == 0 && Audio.OutputId() != output.Id) return;
                // Когда ничего не звучит, Windows не присылает данных вовсе.
                silent = Read(capture, format.Channels) ? 0 : silent + 1;
                if (silent == 3) Array.Clear(_ring);
                if (silent < 40) Measure(format.Rate);
            }
        }
        finally
        {
            Marshal.FreeCoTaskMem(formatPointer);
            client.Stop();
            if (capture is not null) Marshal.ReleaseComObject(capture);
            Marshal.ReleaseComObject(client);
        }
    }

    private unsafe bool Read(IAudioCaptureClient capture, int channels)
    {
        bool any = false;
        while (true)
        {
            Marshal.ThrowExceptionForHR(capture.GetNextPacketSize(out int waiting));
            if (waiting == 0) return any;
            Marshal.ThrowExceptionForHR(capture.GetBuffer(out nint data, out int frames, out int flags, out _, out _));
            bool silent = (flags & 2) != 0;
            var samples = new ReadOnlySpan<float>((void*)data, silent ? 0 : frames * channels);
            for (int i = 0; i < frames; i++)
            {
                float sum = 0;
                if (!silent) for (int c = 0; c < channels; c++) sum += samples[i * channels + c];
                _ring[_at] = sum / channels;
                _at = (_at + 1) % Size;
            }
            Marshal.ThrowExceptionForHR(capture.ReleaseBuffer(frames));
            any = true;
        }
    }

    private void Measure(int rate)
    {
        for (int i = 0; i < Size; i++)
            _spectrum[i] = _ring[(_at + i) % Size] * (0.5 - 0.5 * Math.Cos(2 * Math.PI * i / Size));
        Transform(_spectrum);

        bool moved = false;
        for (int band = 0; band < Bands; band++)
        {
            int from = Math.Max(1, (int)(Edges[band] * Size / rate)), to = Math.Min(Size / 2, (int)(Edges[band + 1] * Size / rate) + 1);
            double power = 0;
            for (int i = from; i < to; i++) power += _spectrum[i].Real * _spectrum[i].Real + _spectrum[i].Imaginary * _spectrum[i].Imaginary;
            double loudness = 10 * Math.Log10(power * 16 / ((double)Size * Size) + 1e-12);
            // Высота считается от недавнего максимума полосы, поэтому тихая музыка двигает столбики не хуже громкой.
            _loudest[band] = Math.Max(Math.Max(loudness, Quietest), _loudest[band] - 0.08);
            double level = Math.Clamp((loudness - _loudest[band] + Range) / Range, 0, 1);
            if (loudness < Quietest) level = 0;
            // Вверх быстро, вниз плавно.
            double next = level > _levels[band] ? _levels[band] + (level - _levels[band]) * 0.65 : Math.Max(level, _levels[band] * 0.86 - 0.01);
            if (next < 0.02) next = 0;
            moved |= next != _levels[band];
            _levels[band] = next;
        }
        if (moved) Changed?.Invoke([.. _levels]);
    }

    /// <summary>Быстрое преобразование Фурье на месте; длина должна быть степенью двойки.</summary>
    public static void Transform(Complex[] data)
    {
        int n = data.Length;
        for (int i = 1, j = 0; i < n; i++)
        {
            int bit = n >> 1;
            for (; (j & bit) != 0; bit >>= 1) j ^= bit;
            j ^= bit;
            if (i < j) (data[i], data[j]) = (data[j], data[i]);
        }
        for (int length = 2; length <= n; length <<= 1)
        {
            var step = Complex.FromPolarCoordinates(1, -2 * Math.PI / length);
            for (int start = 0; start < n; start += length)
            {
                var turn = Complex.One;
                for (int i = start; i < start + length / 2; i++)
                {
                    var (even, odd) = (data[i], data[i + length / 2] * turn);
                    (data[i], data[i + length / 2]) = (even + odd, even - odd);
                    turn *= step;
                }
            }
        }
    }

    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    private struct WaveFormat { public ushort Tag, Channels; public int Rate, BytesPerSecond; public ushort Block, Bits, Extra; }

    // Порядок методов повторяет системный: по нему COM находит нужный.
    [ComImport, Guid("1CB9AD4C-DBFA-4c32-B178-C2F568A703B2"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioClient
    {
        [PreserveSig] int Initialize(int mode, int flags, long duration, long periodicity, nint format, nint session);
        [PreserveSig] int GetBufferSize(out int frames);
        [PreserveSig] int GetStreamLatency(out long latency);
        [PreserveSig] int GetCurrentPadding(out int frames);
        [PreserveSig] int IsFormatSupported(int mode, nint format, out nint closest);
        [PreserveSig] int GetMixFormat(out nint format);
        [PreserveSig] int GetDevicePeriod(out long normal, out long minimum);
        [PreserveSig] int Start();
        [PreserveSig] int Stop();
        [PreserveSig] int Reset();
        [PreserveSig] int SetEventHandle(nint handle);
        [PreserveSig] int GetService(ref Guid iid, [MarshalAs(UnmanagedType.IUnknown)] out object service);
    }

    [ComImport, Guid("C8ADBD64-E71E-48a0-A4DE-185C395CD317"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioCaptureClient
    {
        [PreserveSig] int GetBuffer(out nint data, out int frames, out int flags, out long position, out long time);
        [PreserveSig] int ReleaseBuffer(int frames);
        [PreserveSig] int GetNextPacketSize(out int frames);
    }
}
