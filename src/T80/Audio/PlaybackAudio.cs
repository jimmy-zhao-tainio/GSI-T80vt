using System.Diagnostics;
using System.Runtime.InteropServices;
using NAudio.CoreAudioApi;
using NAudio.Wave;

namespace T80.Audio;

internal enum ListenSource { Playback, Demo, Mic }

// One endpoint for loopback, microphone capture or audition. The worker
// owns the native buffers. The window never waits for a WASAPI thread to join.
internal sealed class PlaybackAudio : IDisposable
{
    private readonly object gate = new();
    private volatile AudioClient? active;

    internal int Start(ListenSource source, Action<float[]> receive, Action<string> error) =>
        Open(null, 0, receive, message => error(message ?? "Audio device stopped"), source == ListenSource.Mic);

    internal void Play(float[] mono, int rate, Action<string?> ended) => Open(mono, rate, null, ended);

    private int Open(float[]? sound, int rate, Action<float[]>? receive, Action<string?> ended, bool mic = false)
    {
        Stop();
        AudioClient? client = null;
        try
        {
            using var devices = new MMDeviceEnumerator();
            using var endpoint = devices.GetDefaultAudioEndpoint(mic ? DataFlow.Capture : DataFlow.Render, Role.Multimedia);
            client = endpoint.AudioClient;
            var flags = AudioClientStreamFlags.AutoConvertPcm | AudioClientStreamFlags.SrcDefaultQuality;
            int channels = 1;
            if (sound == null)
            {
                if (!mic) flags |= AudioClientStreamFlags.Loopback;
                rate = client.MixFormat.SampleRate;
                channels = client.MixFormat.Channels;
            }
            var format = channels > 2 ? new WaveFormatExtensible(rate, 32, channels)
                : WaveFormat.CreateIeeeFloatWaveFormat(rate, channels);
            client.Initialize(AudioClientShareMode.Shared, flags, TimeSpan.TicksPerSecond / 10, 0, format, Guid.Empty);

            var ui = SynchronizationContext.Current ?? new SynchronizationContext();
            active = client;
            var worker = new Thread(() =>
            {
                string? failure = null;
                try
                {
                    using (client)
                    {
                        if (sound == null) Capture(client, rate, channels, receive!);
                        else Audition(client, sound);
                    }
                }
                catch (Exception ex) { failure = ex.Message; }
                if (active == client) ui.Post(_ =>
                {
                    if (active != client) return;
                    active = null;
                    ended(failure);
                }, null);
            }) { IsBackground = true, Name = mic ? "T80 microphone" : "T80 playback audio" };
            worker.Start();
            return rate;
        }
        catch (Exception ex)
        {
            active = null;
            client?.Dispose();
            throw new IOException((mic ? "Microphone unavailable: " : "Playback device unavailable: ") + ex.Message, ex);
        }
    }

    // Both WASAPI packet timestamps and this stopwatch reading are QPC in
    // 100 ns units. No render streams means no packets, even silent ones.
    // Leave a grace period for in-flight packets and align a returning stream
    // to its first frame, not the time we happened to poll the endpoint.
    internal sealed class SampleClock(int rate, long start)
    {
        private long next;
        internal int Gap(long timestamp, int frames)
        {
            // Round positions rather than durations so polling jitter doesn't
            // steadily lengthen or shorten a quiet interval.
            long position = (long)Math.Round((timestamp - start) * (double)rate / TimeSpan.TicksPerSecond);
            if (frames == 0) position -= rate / 15;
            long delta = position - next;
            if (frames == 0 && delta <= 0) return 0;
            next = position + frames;
            if (frames > 0 && delta < rate / 1000) return 0;
            return (int)Math.Clamp(delta, 0, rate * SampleTape.Seconds);
        }
    }

    private unsafe void Capture(AudioClient client, int rate, int channels, Action<float[]> receive)
    {
        void Deliver(float[] mono)
        {
            lock (gate)
                if (active == client) receive(mono);
        }

        var source = client.AudioCaptureClient;
        var clock = new SampleClock(rate, Stopwatch.GetElapsedTime(0).Ticks);
        client.Start();
        while (active == client)
        {
            float[]? samples = null;
            long time = Stopwatch.GetElapsedTime(0).Ticks;
            if (source.GetNextPacketSize() != 0)
            {
                var data = source.GetBuffer(out int frames, out var flags, out _, out long stamp);
                try
                {
                    samples = new float[frames];
                    if ((flags & AudioClientBufferFlags.Silent) == 0)
                        Mix(new ReadOnlySpan<float>((void*)data, frames * channels), channels, samples);
                    if ((flags & AudioClientBufferFlags.TimestampError) == 0 && stamp > 0) time = stamp;
                    else time -= frames * TimeSpan.TicksPerSecond / rate;
                }
                finally { source.ReleaseBuffer(frames); }
            }
            int gap = clock.Gap(time, samples?.Length ?? 0);
            for (int n = gap; n > 0 && active == client; n -= rate / 10)
                Deliver(new float[Math.Min(n, rate / 10)]);
            if (samples != null) Deliver(samples);
            else Thread.Sleep(10);
        }
        client.Stop();
    }

    internal static void Mix(ReadOnlySpan<float> input, int channels, Span<float> mono)
    {
        for (int i = 0, j = 0; i < mono.Length; i++)
        {
            float sum = 0;
            for (int c = 0; c < channels; c++) sum += input[j++];
            mono[i] = float.IsFinite(sum) ? sum / channels : 0;
        }
    }

    private void Audition(AudioClient client, float[] sound)
    {
        var sink = client.AudioRenderClient;
        int size = client.BufferSize, at = 0;
        while (active == client)
        {
            int queued = client.CurrentPadding;
            if (at == sound.Length && queued == 0) break;
            int count = Math.Min(size - queued, sound.Length - at);
            if (count > 0)
            {
                var data = sink.GetBuffer(count);
                Marshal.Copy(sound, at, data, count);
                sink.ReleaseBuffer(count, AudioClientBufferFlags.None);
                if (at == 0) client.Start();
                at += count;
            }
            Thread.Sleep(10);
        }
        client.Stop();
    }

    internal void Stop()
    {
        lock (gate) active = null;
    }

    public void Dispose() => Stop();
}
