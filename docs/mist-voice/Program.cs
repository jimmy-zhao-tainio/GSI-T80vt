using System.Globalization;
using MistVoice;
using T80.Acoustics;

CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
if (args.Length is < 3 or > 4 || args[0] is not ("original" or "asymmetric"))
{
    Console.Error.WriteLine("Voice <original|asymmetric> <impulse|source.wav> <output.wav> [kernel-ms]");
    return 2;
}

int ms = 3000;
if (args.Length == 4 && (!int.TryParse(args[3], out ms) || ms is < 10 or > 3000))
    throw new ArgumentException("Expected 10 to 3000 ms.");
if (File.Exists(args[2])) throw new IOException("Choose a new output file.");

bool original = args[0] == "original";
var position = original ? new Metres(1.5, 1.1, 1.25) : new Metres(1.363, 1.237, 1.523);
var pair = original
    ? new Capsules(new(3.05, 2.7, 1.30), new(1, 0, 0), .18)
    : new Capsules(new(3.343, 2.781, 1.173), new(.96, -.28, 0), .18);
bool impulse = args[1] == "impulse";
var (samples, rate) = impulse ? (new double[] { 1 }, 192000) : StudioAudio.Read(args[1]);
if (rate is < 8000 or > 192000) throw new ArgumentException("Use an 8 to 192 kHz WAV.");
int length = rate * ms / 1000;
if (samples.Length + length - 1 > 1 << 24) throw new ArgumentException("Recording exceeds the WAV frame limit.");

// Only geometry enters the path search. Apply the source waveform once per capsule.
var source = new Radiator(position, 0, new StudioSignal([1d]));
var room = new ChamberReference(new(6, 4.4, 2.6), rate, length, [source]);
double sigma = Math.Log(1000) / 1.2;
double[] Record(Metres capsule)
{
    var h = new double[length];
    int paths = 0;
    foreach (var image in room.Images(source, room.Duration))
    {
        double r = (capsule - image).Length;
        double delay = r / StudioField.C;
        if (delay * rate >= length) continue;
        StudioField.Deposit(h, delay * rate, Math.Exp(-sigma * delay) / r);
        paths++;
    }
    Console.WriteLine($"{paths:N0} paths, direct arrival {(capsule-position).Length*1000/StudioField.C:F6} ms");
    return impulse ? h : StudioAudio.Convolve(samples, h, samples.Length + length - 1);
}

var left = Record(pair.Left);
var right = Record(pair.Right);
StudioAudio.Save(args[2], rate, left, right);
return 0;
