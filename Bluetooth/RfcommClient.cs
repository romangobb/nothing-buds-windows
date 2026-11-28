// WinRT RFCOMM client. Newer CMF devices reject the legacy AF_BTH socket.
using System.IO;
using System.Runtime.InteropServices.WindowsRuntime;
using Windows.Devices.Bluetooth;
using Windows.Devices.Bluetooth.Rfcomm;
using Windows.Networking.Sockets;
using Windows.Storage.Streams;

namespace NothingBuds.Bluetooth;

public static class BluetoothEndPoint
{
    public static string Normalize(string mac)
    {
        string hex = mac.Replace(":", "").Replace("-", "");
        if (hex.Length != 12 || !hex.All(Uri.IsHexDigit))
            throw new ArgumentException("MAC must be 12 hexadecimal digits", nameof(mac));
        return string.Join(":", Enumerable.Range(0, 6)
            .Select(i => hex.Substring(i * 2, 2))).ToUpperInvariant();
    }
}

public sealed class RfcommClient : IDisposable
{
    private static readonly Guid NothingServiceUuid = Guid.Parse("aeac4a03-dff5-498f-843a-34487cf133eb");
    private StreamSocket? _socket;
    private DataReader? _reader;
    private DataWriter? _writer;
    private BluetoothDevice? _device;
    private RfcommDeviceService? _service;
    private Thread? _readerThread;
    private volatile bool _running;
    private readonly List<byte> _rx = new();
    private readonly object _rxLock = new();
    private readonly object _txLock = new();
    private byte _opId;

    public event Action<ushort, byte[]>? FrameReceived;
    public event Action? Disconnected;
    public bool Connected => _socket is not null;
    public string? RemoteMac { get; private set; }
    public int Channel { get; private set; }

    public void Connect(string mac, int channel = 15, int timeoutMs = 8000)
    {
        Disconnect();
        mac = BluetoothEndPoint.Normalize(mac);
        ulong address = Convert.ToUInt64(mac.Replace(":", ""), 16);
        _device = BluetoothDevice.FromBluetoothAddressAsync(address).AsTask().GetAwaiter().GetResult()
            ?? throw new IOException($"Windows cannot open Bluetooth device {mac}");
        var serviceId = RfcommServiceId.FromUuid(NothingServiceUuid);
        var services = _device.GetRfcommServicesForIdAsync(serviceId, BluetoothCacheMode.Uncached)
            .AsTask().GetAwaiter().GetResult();
        _service = services.Services.FirstOrDefault()
            ?? throw new IOException($"Nothing control service is unavailable on {mac}");
        _socket = new StreamSocket();
        using var cancel = new CancellationTokenSource(timeoutMs);
        _socket.ConnectAsync(_service.ConnectionHostName, _service.ConnectionServiceName)
            .AsTask(cancel.Token).GetAwaiter().GetResult();
        _reader = new DataReader(_socket.InputStream) { InputStreamOptions = InputStreamOptions.Partial };
        _writer = new DataWriter(_socket.OutputStream);
        RemoteMac = mac;
        Channel = channel;
        _running = true;
        _readerThread = new Thread(ReadLoop) { IsBackground = true, Name = "winrt-rfcomm-reader" };
        _readerThread.Start();
    }

    public void Send(ushort command, ReadOnlySpan<byte> payload = default)
    {
        if (_writer is null) throw new InvalidOperationException("Not connected");
        lock (_txLock)
        {
            _opId++;
            if (_opId == 0 || _opId >= 250) _opId = 1;
            _writer.WriteBytes(NothingPacket.Build(command, payload, _opId));
            _writer.StoreAsync().AsTask().GetAwaiter().GetResult();
        }
    }

    private void ReadLoop()
    {
        try
        {
            while (_running && _reader is not null)
            {
                uint count = _reader.LoadAsync(1024).AsTask().GetAwaiter().GetResult();
                if (count == 0) break;
                var bytes = new byte[count];
                _reader.ReadBytes(bytes);
                Dispatch(bytes);
            }
        }
        catch when (!_running) { }
        finally { _running = false; try { Disconnected?.Invoke(); } catch { } }
    }

    private void Dispatch(byte[] bytes)
    {
        List<(ushort, byte[])> frames = new();
        lock (_rxLock)
        {
            _rx.AddRange(bytes);
            while (true)
            {
                while (_rx.Count > 0 && _rx[0] != 0x55) _rx.RemoveAt(0);
                if (_rx.Count < 10) break;
                int total = 8 + _rx[5] + 2;
                if (_rx.Count < total) break;
                byte[] candidate = _rx.GetRange(0, total).ToArray();
                _rx.RemoveRange(0, total);
                if (NothingPacket.TryParse(candidate, out ushort cmd, out _, out byte[] payload)) frames.Add((cmd, payload));
            }
            if (_rx.Count > 4096) _rx.Clear();
        }
        foreach (var (cmd, payload) in frames) try { FrameReceived?.Invoke(cmd, payload); } catch { }
    }

    public void Disconnect()
    {
        _running = false;
        try { _reader?.DetachStream(); } catch { }
        try { _writer?.DetachStream(); } catch { }
        try { _socket?.Dispose(); } catch { }
        try { _service?.Dispose(); } catch { }
        try { _device?.Dispose(); } catch { }
        _reader = null; _writer = null; _socket = null; _service = null; _device = null;
        lock (_rxLock) _rx.Clear();
    }

    public void Dispose() => Disconnect();

}
