// Quick handshake: connect the RFCOMM control channel, ask battery,
// expect 0x4007/0xE001. Tries each known channel (it differs per model).

using NothingBuds.Bluetooth;

namespace NothingBuds.Services;

public static class NothingProbe
{
    public static async Task<bool> IsNothingDeviceAsync(string mac, int timeoutMs = 4500)
    {
        foreach (int ch in ControlChannels.For(mac))
        {
            if (await ProbeChannelAsync(mac, ch, timeoutMs))
            {
                Log.Info($"Probe {mac}: Nothing device ({(ch < 0 ? "service lookup" : $"channel {ch}")})");
                return true;
            }
        }
        return false;
    }

    private static async Task<bool> ProbeChannelAsync(string mac, int channel, int timeoutMs)
    {
        using var rf = new RfcommClient();
        var tcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        void Handler(ushort cmd, byte[] _) {
            if (cmd == Cmd.RespBattery || cmd == Cmd.EventBattery)
                tcs.TrySetResult(true);
        }
        rf.FrameReceived += Handler;
        try
        {
            await Task.Run(() => rf.Connect(mac, channel, Math.Min(timeoutMs, 4000)));
            rf.Send(Cmd.Battery);
            using var cts = new CancellationTokenSource(timeoutMs);
            bool ok;
            using (cts.Token.Register(() => tcs.TrySetResult(false)))
                ok = await tcs.Task;
            if (ok) ControlChannels.Remember(mac, rf.Channel);
            return ok;
        }
        catch { return false; }
    }
}
