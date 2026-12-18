using System.Globalization;
using System.Text;

// Synthetic scheduler qualification data. No production observations or DML runtime.
const int Queues = 10_000, Half = 60;
CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
if (args.Length != 1 || string.IsNullOrWhiteSpace(args[0]))
{
    Console.Error.WriteLine("Usage: Qualification <new-output-directory>");
    return 2;
}
string output = Path.GetFullPath(args[0]);
if (Path.Exists(output))
{
    Console.Error.WriteLine($"Choose a fresh output directory. {output} already exists.");
    return 2;
}
Directory.CreateDirectory(output);
StreamWriter Create(string name) => new(
    new FileStream(Path.Combine(output, name), FileMode.CreateNew, FileAccess.Write), new UTF8Encoding(false));

using var expected = Create("expected.txt");
expected.WriteLine("Synthetic scheduler qualification, 10,000 queues. First confirmations through each wave.");
expected.WriteLine("Tight changes only slow.factor from 1.2 to 1.1. Earlier counts queues confirmed by both.");
for (int wave = 1; wave <= 2; wave++)
{
    using var tsv = Create($"wave{wave}.tsv");
    tsv.WriteLine("subject\tstep\tduration\treference\tpending");
    int rows = 0;
    for (int step = (wave - 1) * Half; step < wave * Half; step++)
    {
        for (int queue = 0; queue < Queues; queue++)
        {
            if (Observation(queue, step) is not { } row) continue;
            tsv.WriteLine(row);
            rows++;
        }
    }
    Report(expected, wave * Half - 1, rows);
}

// q00506 crosses the durable boundary mid-streak. The stricter fork confirms first.
expected.WriteLine("q00506 tight pre=57 onset=58 confirm=60, original pre=65 onset=66 confirm=68");
expected.WriteLine("subject\tstep\tduration\treference\tpending");
foreach (int step in new[] { 57, 58, 59, 60, 65, 66, 67, 68 })
    expected.WriteLine(Observation(506, step));
expected.WriteLine("q00005 tight only, pre=7 onset=8 confirm=10. q00003 missing and q00004 gap break the streak at 10.");
Console.WriteLine(output);
return 0;

// Ten repeatable cohorts. Stagger the start, except for a cohort straddling wave 2.
static int Start(int queue) => queue % 10 == 9 ? 58 : 8 + queue / 10 % 81;

static string? Observation(int queue, int step)
{
    int cohort = queue % 10, age = step - Start(queue);
    if (cohort == 4 && age == 2) return null;
    int reference = 80 + 10 * ((queue / 10 + step / 8) % 5);
    int normal = reference + (queue + step * 3) % 7 - 3;
    int moderate = reference + reference / 10 + 14;
    int slow = reference + reference / 5 + 18;
    int duration = cohort switch
    {
        1 or 9 when age is >= 0 and < 6 => slow,
        2 when age is 0 or 1 => slow,                         // transient
        3 or 4 when age is >= 0 and < 5 => slow,              // interrupted
        5 or 6 when age is >= 0 and < 8 => moderate,          // tight only
        6 when age is >= 8 and < 14 => slow,                  // later regression
        7 when age is (>= 0 and < 4) or (>= 12 and < 16) => slow,
        8 when age == 0 => 250,                               // safety threshold
        _ => normal
    };
    int pending = age >= 8 && age < (queue % 7 == 0 ? 13 : 10)
        ? 128 + (age - 8) : (queue * 7 + step * 3) % 48;
    string value = cohort == 3 && age == 2 ? "?" : duration.ToString();
    return $"q{queue:D5}\t{step}\t{value}\t{reference}\t{pending}";
}

// Closed-form oracle from the cohort schedule. No row parsing or streak detection.
static void Report(TextWriter writer, int through, int rows)
{
    int slow = 0, timeout = 0, backlog = 0, tight = 0, onlyTight = 0, earlier = 0;
    for (int queue = 0; queue < Queues; queue++)
    {
        int start = Start(queue);
        int original = (queue % 10) switch
        {
            1 or 7 or 9 => start + 2,
            6 => start + 10,
            _ => int.MaxValue
        };
        int fork = queue % 10 is 5 or 6 ? start + 2 : original;
        if (original <= through) slow++;
        if (queue % 10 == 8 && start <= through) timeout++;
        if (queue % 7 == 0 && start + 11 <= through) backlog++;
        if (fork > through) continue;
        tight++;
        if (original > through) onlyTight++;
        else if (fork < original) earlier++;
    }
    writer.WriteLine($"wave{(through + 1) / Half} rows={rows} through={through}");
    writer.WriteLine($"original slow={slow} timeout={timeout} backlog={backlog} total={slow + timeout + backlog}");
    writer.WriteLine($"tight slow={tight} timeout={timeout} backlog={backlog} total={tight + timeout + backlog}");
    writer.WriteLine($"slow only-in-tight={onlyTight} earlier={earlier} same={slow - earlier} only-in-original=0");
}
