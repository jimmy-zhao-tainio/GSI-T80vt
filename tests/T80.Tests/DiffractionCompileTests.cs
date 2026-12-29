using T80.Lisp;
using Xunit;

namespace T80.Tests;

public sealed class DiffractionCompileTests
{
    private static string Cube(string selection) => $$"""
        (let ((v '((4000 4000 4000) (6000 4000 4000) (6000 6000 4000) (4000 6000 4000)
                   (4000 4000 6000) (6000 4000 6000) (6000 6000 6000) (4000 6000 6000))))
          (mist:scene '(10000 10000 10000) (mist:microphone '(8000 5000 5000) :spacing 0)
            (list (mist:source '(2000 5000 5000))) :horizon-ms 40 {{selection}}
            :faces (mapcar (lambda (rim) (mist:face :side (mapcar (lambda (i) (nth i v)) rim)))
                           '((0 3 2 1) (4 5 6 7) (0 1 5 4) (1 2 6 5) (2 3 7 6) (3 0 4 7)))))
        """;

    [Fact]
    public async Task CompiledDoubleDiffractionHasItsOwnReusableShadowResponse()
    {
        var dir = Directory.CreateTempSubdirectory("mist-edges-");
        try
        {
            using var image = new LispSession();
            Task<Reply> Ask(string code) => image.Ask(new("eval", code)).WaitAsync(TimeSpan.FromSeconds(60));
            string second = Cube(":diffraction-order 2");
            // The four opposite rim pairs give the same integrated pressure.
            // The shortest path is 2 + 2 sqrt(5) metres. With the cubic delay
            // basis at 8 kHz the first possible nonzero sample is 151.
            var result = await Ask($$"""
                (let* ((cache "{{dir.FullName.Replace('\\','/')}}")
                       (one (mist:compile-scene {{Cube(":diffraction t")}} :rate 8000 :cache cache))
                       (same (mist:compile-scene {{Cube(":diffraction-order 1")}} :rate 8000 :cache cache))
                       (scene {{second}})
                       (two (mist:compile-scene scene :rate 8000 :cache cache))
                       (probe (mist:estimate scene :rate 8000 :cache cache))
                       (again (mist:compile-scene scene :rate 8000 :cache cache))
                       (h (mist:response two)))
                  (unless (and (getf (mist:info same) :reused) (every #'zerop (mist:response one)))
                    (error "First-order transfer changed"))
                  (unless (and (not (getf (mist:info two) :reused)) (eq (getf probe :engine) :diffraction)
                               (eq (getf probe :status) :cached) (getf (mist:info again) :reused)
                               (equalp h (mist:response again :capsule :right)))
                    (error "Second-order cache mismatch"))
                  (unless (and (every #'zerop (subseq h 0 151))
                               (< (abs (- (reduce #'+ h) 0.16099047638025d0)) 1d-8))
                    (error "Unexpected shadow response with sum ~S" (reduce #'+ h)))
                  (length h))
                """);
            Assert.Null(result.Error);
            Assert.Equal("320", result.Value.Trim());
            Assert.Contains("compile-scene", (await Ask($"(mist:preview {second})")).Error);
            Assert.NotNull((await Ask(Cube(":diffraction-order 3"))).Error);
            Assert.NotNull((await Ask(Cube(":diffraction t :diffraction-order 2"))).Error);
        }
        finally { dir.Delete(true); }
    }
}
