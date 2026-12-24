using System.Buffers.Binary;
using System.Diagnostics;
using System.Runtime.InteropServices;
using DotCL;
using NAudio.CoreAudioApi;
using NAudio.Wave;
using static DotCL.DotclHost;

namespace T80.Lisp;

// Lisp chooses both signals and interprets the recording. Keep the two
// output streams on a single render clock, leaving the mic clock independent.
internal static class SurveyAudio
{
    private const int Rate = 48000, Margin = Rate * 2 / 5, Packet = Rate / 30;

    internal static void Install(Func<CancellationToken> cancellation, Func<Action<SweepFrame>?> monitor)
    {
        Register("%survey-devices", args => args.Length == 0 ? Devices() :
            throw new ArgumentException("Expected no arguments."));
        Register("%survey-cue", args =>
        {
            if (args is not [string output, var channel, LispVector cue])
                throw new ArgumentException("Expected a playback device, channel and mono cue.");
            Cue(output, ViSearch.Index(channel), Numerics.Samples(cue), cancellation());
            return null;
        });
        Register("%survey-take", args =>
        {
            if (args is not [string output, string input, var test, var reference, var mic,
                             LispVector probe, LispVector markers, .. var tail] ||
                tail is not ([] or [string]))
                throw new ArgumentException("Expected two device IDs, three channels, two sample vectors and an optional label.");
            return Take(output, input, ViSearch.Index(test), ViSearch.Index(reference), ViSearch.Index(mic),
                        Numerics.Samples(probe), Numerics.Samples(markers), cancellation(),
                        tail.Length == 0 ? null : monitor(), tail.Length == 0 ? "" : (string)tail[0]!);
        });
        Register("%survey-preview", args =>
        {
            if (args is not [LispVector mic, string label])
                throw new ArgumentException("Expected a sample vector and a label.");
            if (monitor() is not { } send) return null;
            var token = cancellation();
            token.ThrowIfCancellationRequested();
            if (mic.Length > 10 * Rate + 2 * Margin)
                throw new ArgumentException("Preview exceeds maximum survey duration.");
            var samples = Numerics.Samples(mic);
            if (samples.Any(x => !float.IsFinite((float)x)))
                throw new ArgumentException("Expected finite 32-bit samples.");
            Stream(samples, label, send, token);
            return null;
        });
    }

    // The Lisp evaluator cannot issue a search query or finish its reply until
    // this producer has joined. No writes or allocations on the audio thread.
    private sealed class CaptureMonitor : IDisposable
    {
        private readonly Task pump;
        private readonly int total;
        private volatile int available;

        internal CaptureMonitor(double[] samples, string label, Action<SweepFrame> send, CancellationToken token)
        {
            total = samples.Length;
            pump = Task.Run(() => Stream(samples, label, send, token, this));
        }

        internal void Publish(int count) => available = count;
        internal int Available => available;

        public void Dispose()
        {
            if (available < total) available = -1; // abort without waiting for missing samples
            pump.GetAwaiter().GetResult();
        }
    }

    private static void Stream(double[] samples, string label, Action<SweepFrame> send,
                               CancellationToken token, CaptureMonitor? capture = null)
    {
        var clock = Stopwatch.StartNew();
        for (int offset = 0; offset < samples.Length; offset += Packet)
        {
            int count = Math.Min(Packet, samples.Length - offset), end = offset + count;
            if (capture != null)
            {
                // Only the published prefix is immutable. A slow reader can catch
                // up from that same recording without any audio queue or drops.
                while (capture.Available < end)
                {
                    if (capture.Available < 0 || token.IsCancellationRequested) return;
                    Thread.Sleep(5);
                }
            }
            else
            {
                int wait = (int)Math.Ceiling(1000d * end / Rate - clock.Elapsed.TotalMilliseconds);
                if (wait > 0) token.WaitHandle.WaitOne(wait);
            }
            token.ThrowIfCancellationRequested();
            var bytes = new byte[count * sizeof(float)];
            for (int i = 0; i < count; i++)
                BinaryPrimitives.WriteSingleLittleEndian(bytes.AsSpan(i * sizeof(float)), (float)samples[offset + i]);
            send(new SweepFrame(label, capture == null, offset, samples.Length, bytes));
        }
    }

    // Speaker identification has no capture side. Only the chosen endpoint
    // and channel may sound, even when the default Windows device changes.
    private static void Cue(string output, int channel, double[] samples, CancellationToken token)
    {
        if (string.IsNullOrWhiteSpace(output) || channel is < 1 or > 8)
            throw new ArgumentException("Choose a playback device and channel 1 to 8.");
        if (samples.Length is 0 or > Rate || samples.Any(x => !double.IsFinite(x) || Math.Abs(x) > .008))
            throw new ArgumentException("Expected a cue of at most one second and 0.008 peak.");
        token.ThrowIfCancellationRequested();
        using var devices = new MMDeviceEnumerator();
        using var speaker = devices.GetDevice(output);
        using var render = speaker.AudioClient;
        Open(speaker, render, DataFlow.Render, channel);
        int channels = render.MixFormat.Channels, capacity = render.BufferSize;
        var block = new float[capacity * channels];
        var sink = render.AudioRenderClient;
        var clock = Stopwatch.StartNew();
        int sent = 0;
        try
        {
            while (sent < samples.Length || render.CurrentPadding != 0)
            {
                token.ThrowIfCancellationRequested();
                if (clock.Elapsed > TimeSpan.FromSeconds(3)) throw new TimeoutException("Playback timed out.");
                int queued = render.CurrentPadding;
                int count = Math.Min(capacity - queued, samples.Length - sent);
                if (count == 0) { Thread.Sleep(2); continue; }
                if (sent > 0 && queued == 0) throw new IOException("Gap in speaker check.");
                for (int i = 0; i < count; i++) block[i * channels + channel - 1] = (float)samples[sent + i];
                Marshal.Copy(block, 0, sink.GetBuffer(count), count * channels);
                sink.ReleaseBuffer(count, AudioClientBufferFlags.None);
                if (sent == 0)
                {
                    token.ThrowIfCancellationRequested();
                    render.Start();
                }
                sent += count;
            }
        }
        finally { if (sent > 0) render.Stop(); }
    }

    private static LispVector Devices()
    {
        var result = new List<LispObject>();
        if (OperatingSystem.IsWindows())
        {
            using var devices = new MMDeviceEnumerator();
            foreach (var flow in new[] { DataFlow.Render, DataFlow.Capture })
                foreach (var device in devices.EnumerateAudioEndPoints(flow, DeviceState.Active))
                using (device)
                using (var client = device.AudioClient)
                {
                    var mix = client.MixFormat;
                    result.Add(new LispVector([new LispString(flow == DataFlow.Render ? "render" : "capture"),
                        new LispString(device.ID), new LispString(device.FriendlyName),
                        Fixnum.Make(mix.SampleRate), Fixnum.Make(mix.Channels)]));
                }
        }
        return new LispVector(result.ToArray());
    }

    private static void Open(MMDevice endpoint, AudioClient client, DataFlow flow, int highest)
    {
        if (endpoint.DataFlow != flow || endpoint.State != DeviceState.Active)
            throw new IOException($"Expected an active {flow} device.");
        var mix = client.MixFormat;
        var format = mix is WaveFormatExtensible ext ? ext.ToStandardWaveFormat() : mix;
        if (mix.SampleRate != Rate || format.Encoding != WaveFormatEncoding.IeeeFloat || mix.BitsPerSample != 32)
            throw new IOException($"Expected a 48 kHz float mix on {endpoint.FriendlyName}.");
        if (highest > mix.Channels || mix.Channels > 32)
            throw new IOException($"Check channel mapping on {endpoint.FriendlyName} ({mix.Channels} channels).");
        // Preserve the actual endpoint's speaker mask. No automatic remapping or resampling.
        client.Initialize(AudioClientShareMode.Shared, AudioClientStreamFlags.None,
                          TimeSpan.TicksPerSecond / 10, 0, mix, Guid.Empty);
    }

    private static LispVector Take(string output, string input, int test, int reference, int mic,
                                   double[] probe, double[] markers, CancellationToken token,
                                   Action<SweepFrame>? send, string label)
    {
        if (string.IsNullOrWhiteSpace(output) || string.IsNullOrWhiteSpace(input) || input == output)
            throw new ArgumentException("Select distinct render and capture devices.");
        if (test < 1 || reference < 1 || mic < 1 || test == reference)
            throw new ArgumentException("Use one-based channels and a separate timing output.");
        if (probe.Length != markers.Length || probe.Length is 0 or > 10 * Rate)
            throw new ArgumentException("Supply equal length signals of at most 10 seconds.");
        if (probe.Any(x => !double.IsFinite(x) || Math.Abs(x) > .033) ||
            markers.Any(x => !double.IsFinite(x) || Math.Abs(x) > .033))
            throw new ArgumentException("Survey peak exceeds 0.033 full scale.");
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException("WASAPI requires Windows.");
        token.ThrowIfCancellationRequested();
        using var devices = new MMDeviceEnumerator();
        using var speaker = devices.GetDevice(output);
        using var microphone = devices.GetDevice(input);
        using var render = speaker.AudioClient;
        using var capture = microphone.AudioClient;
        Open(speaker, render, DataFlow.Render, Math.Max(test, reference));
        Open(microphone, capture, DataFlow.Capture, mic);
        return Numerics.Vector(Transfer(render, capture, test - 1, reference - 1, mic - 1,
                                        probe, markers, token, send, label));
    }

    private static double[] Transfer(AudioClient render, AudioClient capture, int test, int reference, int mic,
                                     double[] probe, double[] markers, CancellationToken token,
                                     Action<SweepFrame>? send, string label)
    {
        int inputs = capture.MixFormat.Channels, outputs = render.MixFormat.Channels;
        int capacity = render.BufferSize;
        var source = capture.AudioCaptureClient;
        var sink = render.AudioRenderClient;
        var packet = new float[capture.BufferSize * inputs];
        var block = new float[capacity * outputs]; // untouched channels remain silent
        var recorded = new double[probe.Length + 2 * Margin];
        using var monitor = send == null ? null : new CaptureMonitor(recorded, label, send, token);
        int received = 0, sent = 0;
        var elapsed = Stopwatch.StartNew();
        var timeout = TimeSpan.FromSeconds(probe.Length / (double)Rate + 4);
        token.ThrowIfCancellationRequested();
        capture.Start();
        try
        {
            while (received < recorded.Length)
            {
                token.ThrowIfCancellationRequested();
                if (elapsed.Elapsed > timeout) throw new TimeoutException("Survey audio timed out.");
                if (source.GetNextPacketSize() > 0)
                {
                    var data = source.GetBuffer(out int frames, out var flags);
                    try
                    {
                        // WASAPI can flag the first packet as discontinuous on startup.
                        if (received > 0 && (flags & AudioClientBufferFlags.DataDiscontinuity) != 0)
                            throw new IOException("Gap in microphone recording.");
                        int count = Math.Min(frames, recorded.Length - received);
                        if ((flags & AudioClientBufferFlags.Silent) == 0)
                        {
                            Marshal.Copy(data, packet, 0, count * inputs);
                            ReadChannel(packet, inputs, mic, recorded.AsSpan(received, count));
                        }
                        received += count;
                    }
                    finally { source.ReleaseBuffer(frames); }
                    monitor?.Publish(received);
                }
                else Thread.Sleep(2);

                if (received < Margin || sent == probe.Length) continue;
                if (sent == 0 && !recorded.AsSpan(0, received).ContainsAnyExcept(0d))
                    throw new IOException("Selected microphone channel is digitally silent. Playback cancelled.");
                int queued = render.CurrentPadding;
                if (sent > 0 && queued == 0)
                    throw new IOException("Gap in survey playback.");
                int n = Math.Min(capacity - queued, probe.Length - sent);
                if (n == 0) continue;
                Route(block, outputs, test, reference, probe.AsSpan(sent, n), markers.AsSpan(sent, n));
                token.ThrowIfCancellationRequested();
                var target = sink.GetBuffer(n);
                Marshal.Copy(block, 0, target, n * outputs);
                sink.ReleaseBuffer(n, AudioClientBufferFlags.None);
                if (sent == 0)
                {
                    token.ThrowIfCancellationRequested();
                    render.Start();
                }
                sent += n;
            }
            if (sent != probe.Length || render.CurrentPadding != 0)
                throw new IOException("Incomplete survey playback.");
        }
        finally
        {
            try { if (sent > 0) render.Stop(); }
            finally { capture.Stop(); }
        }
        return recorded;
    }

    internal static void Route(float[] block, int channels, int test, int reference,
                               ReadOnlySpan<double> probe, ReadOnlySpan<double> markers)
    {
        for (int i = 0; i < probe.Length; i++)
        {
            block[i * channels + test] = (float)probe[i];
            block[i * channels + reference] = (float)markers[i];
        }
    }

    internal static void ReadChannel(float[] packet, int channels, int mic, Span<double> result)
    {
        for (int i = 0; i < result.Length; i++)
        {
            float value = packet[i * channels + mic];
            if (!float.IsFinite(value) || Math.Abs(value) >= .99f)
                throw new IOException("Invalid or near full-scale microphone sample.");
            result[i] = value;
        }
    }
}
