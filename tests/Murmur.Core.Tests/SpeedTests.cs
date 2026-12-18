using Murmur.Core.Audio;
using Murmur.Core.Dictation;
using Murmur.Core.Settings;
using Murmur.Core.Text;
using Murmur.Core.Transcription;
using Xunit;

namespace Murmur.Core.Tests;

public sealed class TrimSilenceTests
{
    private const int Rate = 16000;
    private static float[] Quiet(double seconds) => new float[(int)(Rate * seconds)];
    private static float[] Join(params float[][] parts) => [.. parts.SelectMany(p => p)];
    private static double Seconds(float[] a) => a.Length / (double)Rate;

    [Fact]
    public void Quiet_before_and_after_is_cut_to_the_padding()
    {
        var take = Join(Quiet(4), AudioTests.Sine(220, 2, amp: 0.2f), Quiet(5));
        var trimmed = SpeechAudio.TrimSilence(take);
        // 2 s of speech + 0.3 s before + 0.4 s after, give or take one 15 ms step.
        Assert.InRange(Seconds(trimmed), 2.65, 2.8);
    }

    [Fact]
    public void Long_pauses_are_shortened_and_short_ones_kept()
    {
        var speech = AudioTests.Sine(220, 1, amp: 0.2f);
        var longPause = SpeechAudio.TrimSilence(Join(speech, Quiet(3), speech));
        // Speech touches both ends, so there is nothing to pad: 1 s + 0.8 s pause + 1 s, give or take a window.
        Assert.InRange(Seconds(longPause), 2 + SpeechAudio.MaxPauseSeconds, 2 + SpeechAudio.MaxPauseSeconds + 0.06);
        var shortPause = Join(speech, Quiet(0.5), speech);
        Assert.Same(shortPause, SpeechAudio.TrimSilence(shortPause));
    }

    [Fact]
    public void Speech_at_the_edges_is_never_cut()
    {
        var take = AudioTests.Sine(220, 3, amp: 0.2f);
        Assert.Same(take, SpeechAudio.TrimSilence(take));
    }

    [Fact]
    public void A_silent_take_is_left_alone() => Assert.Equal(Rate, SpeechAudio.TrimSilence(Quiet(1)).Length);
}

public sealed class FillerTests
{
    private static string Clean(string s) => SpokenCleanup.RemoveFillers(s, out _);

    [Theory]
    [InlineData("Um, send it Wednesday.", "Send it Wednesday.")]
    [InlineData("So, um, I think we should go.", "So, I think we should go.")]
    [InlineData("I think uh we should go.", "I think we should go.")]
    [InlineData("I think so, um.", "I think so.")]
    [InlineData("Okay. Uh, let's start. Er, the first thing is the budget.", "Okay. Let's start. The first thing is the budget.")]
    [InlineData("Hmm, umm, let me see.", "Let me see.")]
    [InlineData("I need to buy:\n- eggs um\n- milk", "I need to buy:\n- eggs\n- milk")]
    public void Fillers_are_removed(string heard, string expected) => Assert.Equal(expected, Clean(heard));

    [Theory]
    [InlineData("Take him to the ER now.")]
    [InlineData("She said uh-huh and left.")]
    [InlineData("The umbrella is in the hummer.")]
    [InlineData("Send it to Hermione.")]
    public void Words_that_look_like_fillers_stay(string text) => Assert.Equal(text, Clean(text));

    [Fact]
    public void Count_is_reported()
    {
        SpokenCleanup.RemoveFillers("Um, so, uh, yes.", out var n);
        Assert.Equal(2, n);
    }
}

public sealed class ShortPromptAndTrimPipelineTests
{
    [Fact]
    public void Prompt_with_everything_on_stays_short()
    {
        var p = TranscriptPrompt.For(new MurmurSettings()).System;
        // The gate prompt is 351 characters; each extra token costs model time on every take.
        Assert.InRange(p.Length, 352, 650);
        Assert.DoesNotContain("Example", p);
    }

    [Fact]
    public void Text_warm_up_runs_without_settings_changes()
    {
        var s = new MurmurSettings { CleanupEnabled = false, FormattingEnabled = false };
        GenieXDictationPipeline.WarmUpText(s);
        Assert.False(s.CleanupEnabled);
        Assert.False(s.FormattingEnabled);
    }

    [Fact]
    public async Task Only_the_speech_is_sent_and_logged()
    {
        var take = new float[16000 * 5].Concat(AudioTests.Sine(220, 1, amp: 0.2f)).Concat(new float[16000 * 4]).ToArray();
        var log = new List<string>();
        var s = new FakeServer { Answer = _ => "Um, call Mike." };
        var i = new FakeInserter();
        var p = new GenieXDictationPipeline(new FakeRecorder(take), () => s, i, () => true, log.Add);
        await p.FinishAsync(default);
        Assert.InRange(Assert.Single(s.Calls).Seconds, 1.6, 1.8);
        Assert.Equal("Call Mike.", Assert.Single(i.Inserted));
        Assert.Contains("Take 10.0 s, sent 1.7 s of speech", log[0]);
        Assert.Contains("removed 1 filler(s)", log[0]);
    }

    [Fact]
    public async Task Fillers_stay_with_cleanup_off()
    {
        var s = new FakeServer { Answer = _ => "Um, call Mike." };
        var i = new FakeInserter();
        var p = new GenieXDictationPipeline(new FakeRecorder(AudioTests.Sine(220, 1, amp: 0.2f)), () => s, i, () => true,
            settings: () => new MurmurSettings { CleanupEnabled = false });
        await p.FinishAsync(default);
        Assert.Equal("Um, call Mike.", Assert.Single(i.Inserted));
    }
}
