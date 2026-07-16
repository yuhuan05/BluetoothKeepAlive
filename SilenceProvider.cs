using NAudio.Wave;

namespace BluetoothKeepAlive;

/// <summary>
/// IWaveProvider that continuously outputs digital silence (all-zero samples).
/// Used to keep the A2DP audio stream active without producing any audible sound.
/// </summary>
public sealed class SilenceProvider : IWaveProvider
{
    public WaveFormat WaveFormat { get; }

    public SilenceProvider(WaveFormat waveFormat)
    {
        WaveFormat = waveFormat;
    }

    public int Read(byte[] buffer, int offset, int count)
    {
        // Fill entire buffer with 0x00 = true digital silence
        Array.Clear(buffer, offset, count);
        return count; // Always return full count so playback never ends
    }
}
