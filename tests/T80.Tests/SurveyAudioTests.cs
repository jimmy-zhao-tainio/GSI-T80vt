using T80.Lisp;
using Xunit;

namespace T80.Tests;

public sealed class SurveyAudioTests
{
    [Fact]
    public async Task InvalidTakesFailBeforeDeviceAccess()
    {
        using var image = new LispSession();
        // Nonexistent IDs, including on machines with no audio hardware.
        // Match the cause so an unavailable device cannot make the test pass.
        async Task Reject(string form, string cause)
        {
            var reply = await image.Ask(new("eval", form)).WaitAsync(TimeSpan.FromSeconds(60));
            Assert.Contains(cause, reply.Error);
        }
        await Reject("(%survey-devices 1)", "no arguments");
        await Reject("(%survey-cue \"out\" 0 #(0))", "channel 1 to 8");
        await Reject("(%survey-cue \"out\" 9 #(0))", "channel 1 to 8");
        await Reject("(%survey-cue \"out\" 1 #(-.01d0))", "0.008 peak");
        await Reject("(%survey-cue \"out\" 1 (make-array 48001 :initial-element 0))", "one second");
        await Reject("(%survey-take \"\" \"in\" 1 2 1 #(0) #(0))", "distinct render and capture");
        await Reject("(%survey-take \"out\" \"in\" 1 1 1 #(0) #(0))", "separate timing");
        await Reject("(%survey-take \"out\" \"in\" 1 2 0 #(0) #(0))", "one-based");
        await Reject("(%survey-take \"out\" \"in\" 1 2 1 #(0) #(0 0))", "equal length");
        await Reject("(%survey-take \"out\" \"in\" 1 2 1 #(-.034d0) #(0))", "peak exceeds");
        await Reject("(%survey-take \"out\" \"in\" 1 2 1 #(0) #(.034d0))", "peak exceeds");
    }
}
