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
    private const int Rate = 48000, Margin = Rate * 2 / 5;

    internal static void Install(Func<CancellationToken> cancellation)
    {
        Register("%survey-devices", args => args.Length == 0 ? Devices() :
            throw new ArgumentException("Expected no arguments."));
        Register("%survey-take", args => args is [string output, string input, var test, var reference,
            var mic, LispVector probe, LispVector markers]
            ? Take(output, input, ViSearch.Index(test), ViSearch.Index(reference), ViSearch.Index(mic),
                   Numerics.Samples(probe), Numerics.Samples(markers), cancellation())
            : throw new ArgumentException("Expected two device IDs, three channels and two sample vectors."));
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
                                   double[] probe, double[] markers, CancellationToken token)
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
        return Numerics.Vector(Transfer(render, capture, test - 1, reference - 1, mic - 1, probe, markers, token));
    }

    private static double[] Transfer(AudioClient render, AudioClient capture, int test, int reference, int mic,
                                     double[] probe, double[] markers, CancellationToken token)
    {
        int inputs = capture.MixFormat.Channels, outputs = render.MixFormat.Channels;
        int capacity = render.BufferSize;
        var source = capture.AudioCaptureClient;
        var sink = render.AudioRenderClient;
        var packet = new float[capture.BufferSize * inputs];
        var block = new float[capacity * outputs]; // untouched channels remain silent
        var recorded = new double[probe.Length + 2 * Margin];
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
