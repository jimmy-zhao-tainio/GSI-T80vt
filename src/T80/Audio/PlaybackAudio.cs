using System.Diagnostics;
using System.Runtime.InteropServices;
using NAudio.CoreAudioApi;
using NAudio.Wave;

namespace T80.Audio;

internal enum ListenSource { Playback, Demo, Mic, Sweep }

internal interface IListenDevice : IDisposable
{
    int Start(ListenSource source,Action<float[]> receive,Action<string> error,string? endpointId=null);
    void Play(float[] mono,int rate,Action<string?> ended,string? endpointId=null);
    void PlaySweep(float[] stereo,int rate,Action<string?> ended,string endpointId);
    void Stop();
}

// One endpoint for loopback, microphone capture or audition. The worker
// owns the native buffers. The window never waits for a WASAPI thread to join.
internal sealed class PlaybackAudio : IListenDevice
{
    private readonly object gate = new();
    private volatile AudioClient? active;

    public int Start(ListenSource source, Action<float[]> receive, Action<string> error, string? endpointId=null) =>
        Open(null, 0, receive, message => error(message ?? "Audio device stopped"), source == ListenSource.Mic,endpointId);

    public void Play(float[] mono, int rate, Action<string?> ended,string? endpointId=null) => Open(mono, rate, null, ended,endpointId:endpointId);

    // Explicit stereo avoids a mono stream being routed to the centre speaker.
    public void PlaySweep(float[] stereo,int rate,Action<string?> ended,string endpointId) =>
        Open(stereo,rate,null,ended,endpointId:endpointId,stereo:true);

    private int Open(float[]? sound, int rate, Action<float[]>? receive, Action<string?> ended, bool mic = false, string? endpointId=null, bool stereo = false)
    {
        Stop();
        AudioClient? client = null;
        try
        {
            using var devices = new MMDeviceEnumerator();
            var flow=mic ? DataFlow.Capture : DataFlow.Render;
            using var endpoint = endpointId==null ? devices.GetDefaultAudioEndpoint(flow,Role.Multimedia) : devices.GetDevice(endpointId);
            if (endpoint.State!=DeviceState.Active || endpoint.DataFlow!=flow)
                throw new IOException("Selected endpoint is offline");
            client = endpoint.AudioClient;
            var flags = AudioClientStreamFlags.AutoConvertPcm | AudioClientStreamFlags.SrcDefaultQuality;
            int channels = stereo ? 2 : 1;
            if (stereo)
            {
                channels=client.MixFormat.Channels;
                if (channels<2) throw new IOException("Sweep requires a stereo output");
                if (channels>2) sound=FrontPair(sound!,channels);
            }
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
                        if (sound == null) Capture(client, rate, channels, receive!,mic && endpointId!=null);
                        else Audition(client, sound, channels, stereo);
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

    private unsafe void Capture(AudioClient client, int rate, int channels, Action<float[]> receive,bool firstChannel)
    {
        void Deliver(float[] mono)
        {
            lock (gate)
                if (active == client) receive(mono);
        }

        bool received=false;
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
                    // WASAPI can mark the first packet discontinuous at startup.
                    if (firstChannel && received && (flags & AudioClientBufferFlags.DataDiscontinuity)!=0)
                        throw new IOException("Microphone gap during sweep");
                    samples = new float[frames];
                    if ((flags & AudioClientBufferFlags.Silent) == 0)
                        Mix(new ReadOnlySpan<float>((void*)data, frames * channels), channels, samples, firstChannel);
                    if ((flags & AudioClientBufferFlags.TimestampError) == 0 && stamp > 0) time = stamp;
                    else time -= frames * TimeSpan.TicksPerSecond / rate;
                }
                finally { source.ReleaseBuffer(frames); }
            }
            int gap = clock.Gap(time, samples?.Length ?? 0);
            if (firstChannel && received && gap>0) throw new IOException("Microphone timing gap during sweep");
            if (samples is { Length: >0 }) received=true;
            for (int n = gap; n > 0 && active == client; n -= rate / 10)
                Deliver(new float[Math.Min(n, rate / 10)]);
            if (samples != null) Deliver(samples);
            else Thread.Sleep(10);
        }
        client.Stop();
    }

    // A multichannel Flex must get the two front channels, with the
    // remaining USB inputs silent. Its own output routing stays in force.
    internal static float[] FrontPair(float[] stereo,int channels)
    {
        var result=new float[stereo.Length/2*channels];
        for (int i=0,j=0;i<stereo.Length;i+=2,j+=channels)
        {
            result[j]=stereo[i];
            result[j+1]=stereo[i+1];
        }
        return result;
    }

    internal static void Mix(ReadOnlySpan<float> input, int channels, Span<float> mono,bool firstChannel=false)
    {
        if (firstChannel)
        {
            for (int i=0;i<mono.Length;i++) mono[i]=input[i*channels];
            return;
        }
        for (int i = 0, j = 0; i < mono.Length; i++)
        {
            float sum = 0;
            for (int c = 0; c < channels; c++) sum += input[j++];
            mono[i] = float.IsFinite(sum) ? sum / channels : 0;
        }
    }

    private void Audition(AudioClient client, float[] sound, int channels, bool sweep)
    {
        var sink = client.AudioRenderClient;
        int size = client.BufferSize, at = 0, frames = sound.Length / channels;
        while (active == client)
        {
            int queued = client.CurrentPadding;
            if (at == frames && queued == 0) break;
            if (sweep && at>0 && at<frames && queued==0)
                throw new IOException("Possible sweep playback interruption");
            int count = Math.Min(size - queued, frames - at);
            if (count > 0)
            {
                var data = sink.GetBuffer(count);
                Marshal.Copy(sound, at * channels, data, count * channels);
                sink.ReleaseBuffer(count, AudioClientBufferFlags.None);
                if (at == 0) client.Start();
                at += count;
            }
            Thread.Sleep(10);
        }
        client.Stop();
    }

    public void Stop()
    {
        lock (gate) active = null;
    }

    public void Dispose() => Stop();
}
