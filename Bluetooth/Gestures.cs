// Touch-control (gesture) tables. Codes from radiance-project/ear-web
// (donphan.js, used by its "BUDS 2a"/hoothoot page) and live-verified on
// CMF Buds 2a (B185, fw 1.0.1.60): GET 0xC018 -> 0x4018
// [count, count x (side, 0x01, gesture, action)]; SET 0xF003
// [0x01, side, 0x01, gesture, action], acked by 0x7003.

namespace NothingBuds.Bluetooth;

public sealed record GestureAction(byte Code, string Label)
{
    public override string ToString() => Label;
}

public sealed record GestureKind(byte Code, string Label, GestureAction[] Actions);

public static class Gestures
{
    public const byte Left = 0x02, Right = 0x03;

    /// <summary>Models whose action codes match the table below (live-verified on B185).</summary>
    private static readonly HashSet<string> Supported = new() { "B185", "B168" };
    public static bool IsSupported(string modelId) => Supported.Contains(modelId);

    private static readonly GestureAction PlayPause = new(0x02, "Play / pause");
    private static readonly GestureAction SkipBack = new(0x08, "Previous track");
    private static readonly GestureAction SkipFwd = new(0x09, "Next track");
    private static readonly GestureAction Assistant = new(0x0B, "Voice assistant");
    private static readonly GestureAction VolUp = new(0x12, "Volume up");
    private static readonly GestureAction VolDown = new(0x13, "Volume down");
    private static readonly GestureAction None = new(0x01, "No action");

    // Noise-control cycle variants: which of [Transparency, ANC, Off] the gesture rotates through.
    private static readonly GestureAction NcAll = new(0x0A, "ANC → Transparency → Off");
    private static readonly GestureAction NcAncOff = new(0x14, "ANC ↔ Off");
    private static readonly GestureAction NcTrOff = new(0x15, "Transparency ↔ Off");
    private static readonly GestureAction NcAncTr = new(0x16, "ANC ↔ Transparency");

    public static readonly GestureKind[] Kinds =
    {
        new(0x02, "Double tap", new[] { PlayPause, SkipBack, SkipFwd, Assistant, None }),
        new(0x03, "Triple tap", new[] { SkipBack, SkipFwd, Assistant, None }),
        new(0x07, "Tap & hold", new[] { NcAncTr, NcAll, NcAncOff, NcTrOff, Assistant, None }),
        new(0x09, "Double tap & hold", new[] { VolUp, VolDown, Assistant, None }),
    };

    /// <summary>Find the option for a code, or a placeholder if the buds report an unknown one.</summary>
    public static GestureAction Find(GestureKind kind, byte code) =>
        kind.Actions.FirstOrDefault(a => a.Code == code) ?? new GestureAction(code, $"Other (0x{code:X2})");
}
