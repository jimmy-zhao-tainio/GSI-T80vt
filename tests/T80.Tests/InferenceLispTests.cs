using T80.Lisp;
using Xunit;

namespace T80.Tests;

public sealed class InferenceLispTests
{
    [Theory]
    [InlineData(10)]
    [InlineData(20)]
    public async Task OfflineInferenceUsesTheFirstCapsuleAndTheRecordedSweepReference(int startHz)
    {
        var dir = Directory.CreateTempSubdirectory("mist-infer-");
        try
        {
            // The left capsule is 686 mm from the source, the right 1372 mm.
            // No walls. The first path has gain 1/.686 and no resonant tail.
            string file = Path.Combine(dir.FullName, "Two capsules.wav").Replace('\\', '/');
            using var image = new LispSession();
            string program = $$"""
                (let* ((scene (mist:scene '(3000 2000 2000)
                                (mist:microphone '(1372 1000 1000) :spacing 686)
                                (list (mist:source '(343 1000 1000)))
                                :horizon-ms 15))
                       (take (mist:sweep (mist:compile-scene scene :rate 48000)
                                         "{{file}}" :start-hz {{startHz}}))
                       (fit (ear:infer-sweep (getf take :file) :bins t))
                       (bin (aref (getf fit :bins) 50)))
                  (unless (and (eq (getf fit :verdict) :conclusive)
                               (stringp (getf fit :reason))
                               (> (aref bin 0) 10)
                               (< (abs (- (aref bin 1) (aref bin 2))) 0.0001d0)
                               (> (aref bin 3) 0)
                               (< (abs (- (getf fit :direct) (/ 1000d0 686))) 0.01d0)
                               ;; 600 ms lead, 2 ms flight and two interpolation samples.
                               (< (abs (- (* 48 (getf fit :delay-ms)) (+ 28800 96 2))) 0.1d0)
                               (let ((db (getf fit :residual-db :missing)))
                                 (or (null db) (realp db)))
                               (null (getf fit :modes :missing)))
                    (error "Unexpected free-space fit ~S" fit))
                  :ok)
                """;
            var reply = await image.Ask(new("eval", program)).WaitAsync(TimeSpan.FromSeconds(45));
            Assert.Null(reply.Error);
            Assert.Equal(":OK", reply.Value.Trim());
        }
        finally { dir.Delete(true); }
    }
}
