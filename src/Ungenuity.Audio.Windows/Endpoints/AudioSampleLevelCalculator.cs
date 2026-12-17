using System.Buffers.Binary;
using NAudio.Wave;

namespace Ungenuity.Audio.Windows.Endpoints;

internal static class AudioSampleLevelCalculator
{
    private const float NoiseFloorLinear = 0.0015f; // ~ -56.5 dB
    private const float ReleaseCurrentWeight = 0.72f;
    private const float ReleaseTargetWeight = 0.28f;
    private const float ZeroSnapThreshold = 0.005f;

    private static readonly Guid IeeeFloatSubFormatGuid = new("00000003-0000-0010-8000-00aa00389b71");

    public static float ComputePeakLinear(ReadOnlySpan<byte> buffer, WaveFormat format)
    {
        ArgumentNullException.ThrowIfNull(format);

        if (buffer.IsEmpty)
        {
            return 0.0f;
        }

        if (IsIeeeFloatFormat(format))
        {
            return ComputeFloat32Peak(buffer);
        }

        return format.BitsPerSample switch
        {
            16 => ComputePcm16Peak(buffer),
            24 => ComputePcm24Peak(buffer),
            32 => ComputePcm32Peak(buffer),
            _ => 0.0f,
        };
    }

    public static float LinearToMeterScalar(float linearPeak)
    {
        if (float.IsNaN(linearPeak) || float.IsInfinity(linearPeak) || linearPeak <= NoiseFloorLinear)
        {
            return 0.0f;
        }

        float clamped = Math.Clamp(linearPeak, 0.0f, 1.0f);
        double db = 20.0 * Math.Log10(clamped);

        if (db <= -48.0)
        {
            return 0.0f;
        }

        if (db < -24.0)
        {
            return (float)(0.25 * ((db + 48.0) / 24.0));
        }

        if (db < -12.0)
        {
            return (float)(0.25 + 0.25 * ((db + 24.0) / 12.0));
        }

        if (db < -6.0)
        {
            return (float)(0.50 + 0.22 * ((db + 12.0) / 6.0));
        }

        if (db < -3.0)
        {
            return (float)(0.72 + 0.13 * ((db + 6.0) / 3.0));
        }

        return (float)Math.Clamp(0.85 + 0.15 * ((db + 3.0) / 3.0), 0.0, 1.0);
    }

    public static float SmoothLevel(float currentLevel, float targetLevel)
    {
        float current = float.IsNaN(currentLevel) || float.IsInfinity(currentLevel)
            ? 0.0f
            : Math.Clamp(currentLevel, 0.0f, 1.0f);
        float target = float.IsNaN(targetLevel) || float.IsInfinity(targetLevel)
            ? 0.0f
            : Math.Clamp(targetLevel, 0.0f, 1.0f);

        if (target >= current)
        {
            return target;
        }

        float smoothed = current * ReleaseCurrentWeight + target * ReleaseTargetWeight;
        return smoothed < ZeroSnapThreshold ? 0.0f : Math.Clamp(smoothed, 0.0f, 1.0f);
    }

    private static bool IsIeeeFloatFormat(WaveFormat format)
    {
        if (format.Encoding == WaveFormatEncoding.IeeeFloat)
        {
            return format.BitsPerSample == 32;
        }

        return format is WaveFormatExtensible extensible &&
               extensible.SubFormat == IeeeFloatSubFormatGuid &&
               format.BitsPerSample == 32;
    }

    private static float ComputeFloat32Peak(ReadOnlySpan<byte> buffer)
    {
        float peak = 0.0f;
        int sampleCount = buffer.Length / 4;
        for (int i = 0; i < sampleCount; i++)
        {
            float sample = BinaryPrimitives.ReadSingleLittleEndian(buffer.Slice(i * 4, 4));
            if (float.IsNaN(sample) || float.IsInfinity(sample))
            {
                continue;
            }

            float abs = MathF.Abs(sample);
            if (abs > peak)
            {
                peak = abs;
            }
        }

        return Math.Clamp(peak, 0.0f, 1.0f);
    }

    private static float ComputePcm16Peak(ReadOnlySpan<byte> buffer)
    {
        float peak = 0.0f;
        int sampleCount = buffer.Length / 2;
        for (int i = 0; i < sampleCount; i++)
        {
            short sample = BinaryPrimitives.ReadInt16LittleEndian(buffer.Slice(i * 2, 2));
            float abs = MathF.Abs(sample == short.MinValue ? 1.0f : sample / 32768.0f);
            if (abs > peak)
            {
                peak = abs;
            }
        }

        return Math.Clamp(peak, 0.0f, 1.0f);
    }

    private static float ComputePcm24Peak(ReadOnlySpan<byte> buffer)
    {
        float peak = 0.0f;
        int sampleCount = buffer.Length / 3;
        for (int i = 0; i < sampleCount; i++)
        {
            ReadOnlySpan<byte> slice = buffer.Slice(i * 3, 3);
            int raw = slice[0] | (slice[1] << 8) | (slice[2] << 16);
            if ((raw & 0x800000) != 0)
            {
                raw |= unchecked((int)0xFF000000);
            }

            float abs = MathF.Abs(raw / 8388608.0f);
            if (abs > peak)
            {
                peak = abs;
            }
        }

        return Math.Clamp(peak, 0.0f, 1.0f);
    }

    private static float ComputePcm32Peak(ReadOnlySpan<byte> buffer)
    {
        float peak = 0.0f;
        int sampleCount = buffer.Length / 4;
        for (int i = 0; i < sampleCount; i++)
        {
            int sample = BinaryPrimitives.ReadInt32LittleEndian(buffer.Slice(i * 4, 4));
            float abs = (float)(sample == int.MinValue ? 1.0 : Math.Abs((double)sample) / 2147483648.0);
            if (abs > peak)
            {
                peak = abs;
            }
        }

        return Math.Clamp(peak, 0.0f, 1.0f);
    }
}
