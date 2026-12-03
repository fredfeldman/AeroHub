using System.Buffers.Binary;
using System.Text;

namespace AeroHub.Infrastructure.Hardware;

/// <summary>The 12-byte greeting rtl_tcp sends on connect: "RTL0", tuner type, gain count.</summary>
public sealed record RtlTcpDongleInfo(uint TunerType, uint GainCount)
{
    public string TunerName => TunerType switch
    {
        1 => "E4000",
        2 => "FC0012",
        3 => "FC0013",
        4 => "FC2580",
        5 => "R820T",
        6 => "R828D",
        _ => $"unknown tuner ({TunerType})",
    };

    public string Describe() => $"{TunerName}, {GainCount} gain steps";
}

/// <summary>Level of one buffer of unsigned 8-bit interleaved IQ.</summary>
public readonly record struct IqLevel(double PowerDbfs, double ClippedFraction);

/// <summary>
/// The rtl_tcp wire protocol (librtlsdr's rtl_tcp.c). The server greets with
/// <see cref="HeaderLength"/> bytes, then streams unsigned 8-bit I/Q pairs. The client sends
/// 5-byte commands: a command byte and a big-endian 32-bit parameter. The server never
/// acknowledges commands.
/// </summary>
public static class RtlTcpProtocol
{
    public const int HeaderLength = 12;
    public const byte SetFrequency = 0x01;
    public const byte SetSampleRate = 0x02;
    public const byte SetGainMode = 0x03;
    public const byte SetGain = 0x04;

    private static readonly byte[] Magic = Encoding.ASCII.GetBytes("RTL0");

    public static RtlTcpDongleInfo ParseHeader(ReadOnlySpan<byte> header)
    {
        if (header.Length < HeaderLength || !header[..4].SequenceEqual(Magic))
        {
            throw new InvalidDataException("The server did not answer with an rtl_tcp greeting (expected \"RTL0\").");
        }

        return new RtlTcpDongleInfo(BinaryPrimitives.ReadUInt32BigEndian(header[4..8]), BinaryPrimitives.ReadUInt32BigEndian(header[8..12]));
    }

    public static byte[] Command(byte command, uint parameter)
    {
        var bytes = new byte[5];
        bytes[0] = command;
        BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(1), parameter);
        return bytes;
    }

    /// <summary>
    /// The commands that tune the dongle for a session, in the order rtl_tcp clients send them:
    /// sample rate, frequency, then gain mode (0 = automatic, 1 = manual) and the manual gain
    /// in tenths of a dB.
    /// </summary>
    public static IReadOnlyList<byte[]> TuneCommands(double sampleRateHz, double frequencyMHz, double? gainDb)
    {
        var commands = new List<byte[]>
        {
            Command(SetSampleRate, (uint)Math.Round(sampleRateHz)),
            Command(SetFrequency, (uint)Math.Round(frequencyMHz * 1_000_000)),
            Command(SetGainMode, gainDb is null ? 0u : 1u),
        };

        if (gainDb is { } gain)
        {
            commands.Add(Command(SetGain, (uint)Math.Max(0, Math.Round(gain * 10))));
        }

        return commands;
    }

    /// <summary>
    /// Mean power of the buffer relative to a full-scale sample (I and Q each at ±1), and the
    /// share of samples pinned at 0 or 255, which means the ADC is clipping.
    /// </summary>
    public static IqLevel MeasureLevel(ReadOnlySpan<byte> iq)
    {
        if (iq.Length < 2)
        {
            return new IqLevel(double.NegativeInfinity, 0);
        }

        double power = 0;
        var clipped = 0;
        var samples = iq.Length & ~1;

        for (var index = 0; index < samples; index += 2)
        {
            var i = (iq[index] - 127.5) / 127.5;
            var q = (iq[index + 1] - 127.5) / 127.5;
            power += i * i + q * q;

            if (iq[index] is 0 or 255)
            {
                clipped++;
            }

            if (iq[index + 1] is 0 or 255)
            {
                clipped++;
            }
        }

        var meanPower = power / (samples / 2);
        return new IqLevel(meanPower > 0 ? 10 * Math.Log10(meanPower) : double.NegativeInfinity, (double)clipped / samples);
    }
}
