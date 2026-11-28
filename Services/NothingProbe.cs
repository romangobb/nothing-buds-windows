// Quick handshake: connect RFCOMM ch15, ask battery, expect 0x4007/0xE001.

using NothingBuds.Bluetooth;

namespace NothingBuds.Services;

public static class NothingProbe
{
    public static async Task<bool> IsNothingDeviceAsync(string mac, int timeoutMs = 4500)
    {
        // Most Nothing/CMF models use 15. Recent CMF models expose their
        // control service on 16, so probe both before rejecting the device.
        foreach (int channel in new[] { 15, 16 })
        {
            using var rf = new RfcommClient();
            var tcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            rf.FrameReceived += (cmd, _) =>
            {
                if (cmd == Cmd.RespBattery || cmd == Cmd.EventBattery)
                    tcs.TrySetResult(true);
            };
            try
            {
                await Task.Run(() => rf.Connect(mac, channel, Math.Min(timeoutMs, 4000)));
                rf.Send(Cmd.Battery);
                using var cts = new CancellationTokenSource(timeoutMs);
                using (cts.Token.Register(() => tcs.TrySetResult(false)))
                    if (await tcs.Task) return true;
            }
            catch (Exception ex)
            {
                System.IO.File.AppendAllText(
                    System.IO.Path.Combine(AppContext.BaseDirectory, "nothingbuds-probe.log"),
                    $"{DateTimeOffset.Now:O} {mac}:{channel}: {ex.GetType().Name}: {ex.Message}{Environment.NewLine}");
            }
        }
        return false;
    }
}
