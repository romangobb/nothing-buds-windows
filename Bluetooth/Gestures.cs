// Touch / button controls for every Nothing and CMF family. Tables from
// radiance-project/ear-web (one.js, sticks.js, two.js, twos.js, cleffa.js,
// corsola.js, crobat.js, donphan.js, espeon.js, elekid.js, feraligator.js,
// flaaffy.js, forretress.js, hoppip.js, igglybuff.js, jumpluff.js, lanturn.js).
// Wire format: GET 0xC018 -> 0x4018 [count, count x (device, control, gesture, action)];
// SET 0xF003 [0x01, device, control, gesture, action], acked by 0x7003.
// device: 2 left bud, 3 right bud, 6 one-body devices (headphones, neckband).
// control: 1 for buds (and headphone rollers), 10 headphone button, 5 slider.
// Verified live on CMF Buds 2a (B185); the other families follow ear-web.

namespace NothingBuds.Bluetooth;

public sealed record GestureAction(byte Code, string Label)
{
    public override string ToString() => Label;
}

public sealed record GestureKind(byte Code, byte Control, string Label, GestureAction[] Actions);

public sealed record GestureFamily(string Name, bool SingleBody, GestureKind[] Kinds);

public static class Gestures
{
    public const byte Left = 0x02, Right = 0x03, Body = 0x06;

    private static readonly Dictionary<byte, string> Labels = new()
    {
        [1] = "No action", [2] = "Play / pause", [8] = "Previous track", [9] = "Next track",
        [10] = "ANC → Transparency → Off", [11] = "Voice assistant", [18] = "Volume up", [19] = "Volume down",
        [20] = "ANC ↔ Off", [21] = "Transparency ↔ Off", [22] = "ANC ↔ Transparency",
        [24] = "Camera shutter", [27] = "Spatial audio", [29] = "Mic mute", [31] = "News",
        [32] = "Channel hop", [33] = "Essential Space", [34] = "EQ preset", [35] = "Bass tuning",
        [36] = "Treble tuning", [37] = "Voice recording",
    };

    private const byte NC = 0; // placeholder: expands to the four noise-control cycles
    private static GestureAction[] A(params byte[] codes)
    {
        var list = new List<GestureAction>();
        foreach (var c in codes)
        {
            if (c == NC) foreach (var n in new byte[] { 22, 10, 20, 21 }) list.Add(new(n, Labels[n]));
            else list.Add(new(c, Labels[c]));
        }
        return list.ToArray();
    }
    private static GestureKind K(byte code, string label, byte[] actions, byte control = 1) =>
        new(code, control, label, A(actions));

    // ---- families ----
    private static readonly GestureFamily TapBuds = new("tap", false, new[]
    {
        K(2, "Double tap", new byte[] { 2, 8, 9, 11, 1 }),
        K(3, "Triple tap", new byte[] { 8, 9, 11, 1 }),
        K(7, "Tap & hold", new byte[] { NC, 11, 1 }),
        K(9, "Double tap & hold", new byte[] { 18, 19, 11, 1 }),
    });
    private static readonly GestureFamily PinchStems = new("pinch", false, new[]
    {
        K(2, "Double pinch", new byte[] { 8, 9, 11 }),
        K(3, "Triple pinch", new byte[] { 8, 9, 11 }),
        K(7, "Pinch & hold", new byte[] { NC, 18, 19, 11 }),
        K(9, "Double pinch & hold", new byte[] { NC, 18, 19, 11, 1 }),
    });
    private static readonly GestureFamily Ear3 = new("pinch", false, new[]
    {
        K(2, "Double pinch", new byte[] { 8, 9, 11 }),
        K(3, "Triple pinch", new byte[] { 8, 9, 11, 1 }),
        K(7, "Pinch & hold", new byte[] { NC, 18, 19, 11, 29, 1 }),
        K(9, "Double pinch & hold", new byte[] { NC, 18, 19, 11, 1 }),
    });
    private static readonly GestureFamily EarOpen = new("pinch", false, new[]
    {
        K(2, "Double pinch", new byte[] { 8, 9, 11 }),
        K(3, "Triple pinch", new byte[] { 8, 9, 11 }),
        K(7, "Pinch & hold", new byte[] { 18, 19, 11 }),
        K(9, "Double pinch & hold", new byte[] { 18, 19, 11, 1 }),
    });
    private static readonly GestureFamily EarStick = new("pinch", false, new[]
    {
        K(2, "Double pinch", new byte[] { 8, 9, 11 }),
        K(3, "Triple pinch", new byte[] { 8, 9, 11 }),
        K(7, "Pinch & hold", new byte[] { 18, 19, 11, 10 }),
        K(9, "Double pinch & hold", new byte[] { 1, 18, 19, 11, 10 }),
    });
    private static readonly GestureFamily EarOne = new("tap", false, new[]
    {
        K(3, "Triple tap", new byte[] { 8, 9, 11, 1 }),
        K(7, "Tap & hold", new byte[] { 10, 1 }),
    });
    private static readonly GestureFamily Ear3a = new("press", false, new[]
    {
        K(2, "Double press", new byte[] { 9, 8, 11, 31 }),
        K(3, "Triple press", new byte[] { 9, 8, 11, 31, 1 }),
        K(7, "Press & hold", new byte[] { NC, 18, 19, 37, 11, 31, 29, 1 }),
        K(9, "Double press & hold", new byte[] { NC, 18, 19, 37, 11, 31, 1 }),
    });
    private static readonly GestureFamily ClipPro = new("press", false, new[]
    {
        K(2, "Double press", new byte[] { 8, 9, 11, 1 }),
        K(3, "Triple press", new byte[] { 8, 9, 11, 1 }),
        K(7, "Press & hold", new byte[] { 18, 19, 11, 1 }),
        K(9, "Double press & hold", new byte[] { 18, 19, 11, 1 }),
    });
    private static readonly GestureFamily Neckband = new("press", true, new[]
    {
        K(2, "Double press", new byte[] { 8, 9, 11 }),
        K(3, "Triple press", new byte[] { 8, 9, 11 }),
        K(7, "Press & hold", new byte[] { NC }),
    });
    private static readonly GestureFamily Headphone1 = new("button", true, new[]
    {
        K(1, "Button press", new byte[] { 32, 11, 31, NC, 27, 29, 34, 1 }, 10),
        K(7, "Button hold", new byte[] { 32, 11, 31, NC, 27, 33, 29, 34, 1 }, 10),
        K(7, "Roller hold", new byte[] { NC, 1 }, 1),
    });
    private static readonly GestureFamily HeadphoneA = new("button", true, new[]
    {
        K(1, "Button press", new byte[] { 32, 11, 31, NC, 24, 29, 34, 1 }, 10),
        K(7, "Button hold", new byte[] { 32, 11, 31, NC, 33, 29, 34, 1 }, 10),
        K(7, "Roller hold", new byte[] { NC, 1 }, 1),
    });
    private static readonly GestureFamily HeadphonePro = new("button", true, new[]
    {
        K(1, "Button press", new byte[] { 31, 11, NC, 27, 29, 1 }, 10),
        K(7, "Button hold", new byte[] { 31, 11, NC, 27, 33, 29, 1 }, 10),
        K(1, "Slider", new byte[] { 35, 36 }, 5),
        K(7, "Roller hold", new byte[] { NC }, 1),
    });
    private static readonly GestureFamily Headphone1Pro = new("button", true, new[]
    {
        K(1, "Button press", new byte[] { 11, 31, NC, 24, 29, 1 }, 10),
        K(7, "Button hold", new byte[] { 11, NC, 29, 1 }, 10),
        K(7, "Roller hold", new byte[] { NC, 1 }, 1),
    });

    private static readonly Dictionary<string, GestureFamily> ByModel = new()
    {
        ["B185"] = TapBuds, ["B168"] = TapBuds, ["B172"] = TapBuds, ["B179"] = TapBuds,
        ["B184"] = TapBuds, ["B163"] = TapBuds,
        ["B171"] = PinchStems, ["B155"] = PinchStems, ["B162"] = PinchStems,
        ["B173"] = Ear3, ["B174"] = EarOpen, ["B157"] = EarStick, ["B181"] = EarOne,
        ["B190"] = Ear3a, ["B189"] = ClipPro, ["B164"] = Neckband,
        ["B170"] = Headphone1, ["B186"] = HeadphoneA, ["B175"] = HeadphonePro, ["B192"] = Headphone1Pro,
    };

    public static GestureFamily? For(string modelId) =>
        ByModel.TryGetValue(modelId, out var f) ? f : null;

    public static bool IsSupported(string modelId) => ByModel.ContainsKey(modelId);

    public static string ActionLabel(byte code) =>
        Labels.TryGetValue(code, out var l) ? l : $"Other (0x{code:X2})";
}
