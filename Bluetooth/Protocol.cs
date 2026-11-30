// Nothing/CMF earbuds wire protocol.
// Reverse-engineered from radiance-project/ear-web (GPLv3) + live-verified
// against CMF Buds Pro 2 (B172, fw 1.0.1.74) over RFCOMM channel 15.
//
// Framing: header [0x55,0x60,0x01,cmdLo,cmdHi,len,0x00,opId] + payload + CRC16-Modbus LE.
// SET=0xF0xx, GET=0xC0xx, RESP=0x40xx (GET-0x8000), EVENT=0xE0xx.

namespace NothingBuds.Bluetooth;

public static class Crc16
{
    public static ushort Modbus(ReadOnlySpan<byte> data)
    {
        ushort crc = 0xFFFF;
        foreach (byte b in data)
        {
            crc ^= b;
            for (int i = 0; i < 8; i++)
                crc = (crc & 1) != 0 ? (ushort)((crc >> 1) ^ 0xA001) : (ushort)(crc >> 1);
        }
        return crc;
    }
}

public static class NothingPacket
{
    public static byte[] Build(ushort command, ReadOnlySpan<byte> payload, byte opId)
    {
        byte[] buf = new byte[8 + payload.Length + 2];
        buf[0] = 0x55; buf[1] = 0x60; buf[2] = 0x01;
        buf[3] = (byte)(command & 0xFF);
        buf[4] = (byte)((command >> 8) & 0xFF);
        buf[5] = (byte)payload.Length;
        buf[6] = 0x00; buf[7] = opId;
        payload.CopyTo(buf.AsSpan(8));
        ushort crc = Crc16.Modbus(buf.AsSpan(0, 8 + payload.Length));
        buf[8 + payload.Length] = (byte)(crc & 0xFF);
        buf[8 + payload.Length + 1] = (byte)((crc >> 8) & 0xFF);
        return buf;
    }

    public static bool TryParse(ReadOnlySpan<byte> frame, out ushort command, out byte opId, out byte[] payload)
    {
        command = 0; opId = 0; payload = [];
        if (frame.Length < 10 || frame[0] != 0x55) return false;
        int len = frame[5];
        if (frame.Length < 8 + len + 2) return false;
        // Asymmetry (live-verified): requests CRC-cover header+payload,
        // but buds' responses CRC-cover the payload only (empty => 0xFFFF).
        ushort want = (ushort)(frame[8 + len] | (frame[8 + len + 1] << 8));
        // Two checksum styles exist in the wild: the CMF Buds 2a covers the payload only;
        // the CMF Buds Pro 2 (B172, this unit) covers header + payload like requests do.
        if (Crc16.Modbus(frame.Slice(8, len)) != want && Crc16.Modbus(frame.Slice(0, 8 + len)) != want) return false;
        command = (ushort)(frame[3] | (frame[4] << 8));
        opId = frame[7];
        payload = frame.Slice(8, len).ToArray();
        return true;
    }
}

/// <summary>Command IDs (decimal in comments for ear-web cross-ref).</summary>
public static class Cmd
{
    // GET
    public const ushort Battery = 0xC007;      // 49159
    public const ushort InEarRead = 0xC00E;    // 49166
    public const ushort GetGesture = 0xC018;   // 49176
    public const ushort AncRead = 0xC01E;      // 49182
    public const ushort LegacyEqRead = 0xC01F; // 49183 (legacy presets)
    public const ushort PersonalAncRead = 0xC020; // 49184 (Ear 2 only)
    public const ushort LatencyRead = 0xC041;  // 49217
    public const ushort Firmware = 0xC042;     // 49218
    public const ushort AdvancedEqRead = 0xC04C; // 49228
    public const ushort BassRead = 0xC04E;     // 49230
    public const ushort ListeningRead = 0xC050; // 49232 (B172/B168)
    public const ushort CustomEqRead = 0xC044;  // 49220 (not B181)
    // SET
    public const ushort Ring = 0xF002;         // 61442
    public const ushort SetGesture = 0xF003;   // 61443
    public const ushort SetInEar = 0xF004;     // 61444
    public const ushort SetAnc = 0xF00F;       // 61455
    public const ushort SetLegacyEq = 0xF010;  // 61456 (legacy presets)
    public const ushort SetPersonalAnc = 0xF011; // 61457 (Ear 2 only)
    public const ushort SetCustomEq = 0xF041;    // 61505 (53-byte 3-band curve)
    public const ushort EarFitTest = 0xF014;   // 61460
    public const ushort SetListening = 0xF01D; // 61469 (B172/B168)
    public const ushort SetLatency = 0xF040;   // 61504
    public const ushort SetBass = 0xF051;      // 61521
    // RESP / EVENT
    public const ushort RespBattery = 0x4007;  // 16391
    public const ushort EventBattery = 0xE001; // 57345
    public const ushort RespInEar = 0x400E;    // 16398
    public const ushort RespPersonalAnc = 0x4020; // 16416
    public const ushort RespAnc = 0x401E;      // 16414
    public const ushort EventAnc = 0xE003;     // 57347
    public const ushort RespGesture = 0x4018;  // 16408
    public const ushort RespLatency = 0x4041;  // 16449
    public const ushort RespFirmware = 0x4042; // 16450
    public const ushort RespBass = 0x404E;     // 16462
    public const ushort RespListening = 0x4050; // 16464 (B172)
    public const ushort RespLegacyEq = 0x401F; // 16415
    public const ushort RespCustomEq = 0x4044; // 16452 (3-band curve)
    public const ushort RespAdvancedEq = 0x404C; // 16460
    public const ushort EventEarFit = 0xE00D;  // 57357
    public const ushort RingAck = 0x7002;      // 28674, empty ACK to F002 (side unknown)
    public const ushort GestureAck = 0x7003;   // 28675, empty ACK to F003
    // Wear (ear detection) push, live-captured on CMF Buds Pro 2 (B172):
    // [count, (side 3=right|2=left|4=case, state) x count]. Across every capture
    // (0x81 0x82 0x84 0x89 0x8A 0x8C 0x0C) bit 3 (0x08) marks a bud that is in an ear.
    public const ushort EventWear = 0xE002;
    // Dual connection (multipoint), per ear-web dual_connect.js / bluetooth_socket.js
    public const ushort DualRead = 0xC027;      // 49191 -> 0x4027 [enabled]
    public const ushort RespDual = 0x4027;
    public const ushort DualList = 0xC028;      // 49192 [startIndex] -> 0x4028
    public const ushort RespDualList = 0x4028;
    public const ushort SetDual = 0xF01A;       // 61466 [1|0]
    public const ushort DualConnect = 0xF01B;   // 61467 [1 connect|0 disconnect, mac x6]
    public const ushort EventDual = 0xE00E;     // 57358 [connected, mac x6, ...]
}

/// <summary>Custom-EQ 3-band float codec, ported from ear-web
/// (formatFloatForEQ / fromFormatFloatForEQ).</summary>
public static class EqFloat
{
    public static byte[] Encode(float f, bool total)
    {
        byte[] le = BitConverter.GetBytes(f);
        Array.Reverse(le); // big-endian
        if (f != 0f && le[0] == 0 && le[1] == 0 && le[2] == 0)
            le[3] = (byte)((le[3] | 0x80) & 0xff);
        Array.Reverse(le); // back to little-endian
        if (total && f >= 0) return new byte[] { 0x00, 0x00, 0x00, 0x80 };
        return le;
    }

    public static float Decode(byte[] le)
    {
        byte b0 = le[3], b1 = le[2], b2 = le[1], b3 = le[0]; // big-endian view
        byte[] raw = new[] { b3, b2, b1, b0 };              // little-endian
        if (b0 == 0 && b1 == 0 && b2 == 0 && (b3 & 0x80) != 0)
        {
            raw[0] = (byte)(b3 & 0x7f);
            return -BitConverter.ToSingle(raw, 0);
        }
        return BitConverter.ToSingle(raw, 0);
    }

    private static readonly byte[] Template = new byte[]
    {
        0x03, 0x00, 0x00, 0x00, 0x00, 0x01, 0x00, 0x00, 0x00,
        0x00, 0x00, 0x00, 0x75, 0x44, 0xc3, 0xf5, 0x28, 0x3f,
        0x02, 0x00, 0x00, 0x00, 0x00, 0x00, 0xc0, 0x5a, 0x45,
        0x00, 0x00, 0x80, 0x3f, 0x00, 0x00, 0x00, 0x00, 0x00,
        0x00, 0x00, 0x0c, 0x43, 0xcd, 0xcc, 0x4c, 0x3f, 0x00,
        0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00
    };

    /// <summary>Builds the 53-byte curve packet. Bands in UI order (bass, mid, treble).</summary>
    public static byte[] BuildCurve(float bass, float mid, float treble)
    {
        if (Template.Length != 53) throw new InvalidOperationException("curve template corrupt");
        float[] packet = { mid, treble, bass };
        float highest = 0;
        foreach (float v in packet) if (v > highest) highest = v;
        byte[] buf = (byte[])Template.Clone();
        Encode(highest / -1, true).CopyTo(buf, 1);
        for (int i = 0; i < 3; i++)
            Encode(packet[i], false).CopyTo(buf, 6 + i * 13);
        return buf;
    }

    /// <summary>Parses a 0x4044 payload into UI order (bass, mid, treble).</summary>
    public static float[] ParseCurve(byte[] payload)
    {
        float[] bands = new float[3];
        for (int i = 0; i < 3; i++)
        {
            int o = 6 + i * 13;
            if (o + 4 > payload.Length) break;
            bands[i] = Decode(payload[o..(o + 4)]);
        }
        return new[] { bands[2], bands[0], bands[1] };
    }
}

/// <summary>B172 (CMF Buds Pro 2) ANC wire values. L1..L6 per ear-web.</summary>
public enum AncMode { Off = 1, Transparency = 2, Low = 3, High = 4, Mid = 5, Adaptive = 6 }

public static class AncWire
{
    public static byte ToWire(AncMode m) => m switch
    {
        AncMode.Off => 0x05,
        AncMode.Transparency => 0x07,
        AncMode.Low => 0x03,
        AncMode.High => 0x01,
        AncMode.Mid => 0x02,
        AncMode.Adaptive => 0x04,
        _ => 0x01,
    };
    public static AncMode FromWire(byte raw) => raw switch
    {
        0x05 => AncMode.Off,
        0x07 => AncMode.Transparency,
        0x03 => AncMode.Low,
        0x01 => AncMode.High,
        0x02 => AncMode.Mid,
        0x04 => AncMode.Adaptive,
        _ => AncMode.High,
    };
}

/// <summary>B172 listening-mode / EQ preset (espeon.js).</summary>
public enum ListeningPreset
{
    Dirac = 0, Rock = 1, Electronic = 2, Pop = 3, Vocals = 4, Classical = 5, Custom = 6,
}

public static class ListeningLabels
{
    public static string Label(ListeningPreset p) => p switch
    {
        ListeningPreset.Dirac => "Dirac OPTEO",
        ListeningPreset.Rock => "Rock",
        ListeningPreset.Electronic => "Electronic",
        ListeningPreset.Pop => "Pop",
        ListeningPreset.Vocals => "Enhance vocals",
        ListeningPreset.Classical => "Classical",
        ListeningPreset.Custom => "Custom",
        _ => p.ToString(),
    };
}
