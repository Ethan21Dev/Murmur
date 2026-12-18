using Murmur.Core.Dictation;
using Murmur.Core.Settings;
using Murmur.Core.Text;
using Murmur.Core.Transcription;

namespace Murmur.Core.Tests;

public sealed class SelfCorrectionTests
{
    private static string Fix(string s) => SpokenCleanup.ApplySelfCorrections(s, out _);

    [Theory]
    // Ethan's checklist phrase, with the punctuation a model is likely to give it.
    [InlineData("Send it Tuesday, no, Wednesday.", "Send it Wednesday.")]
    [InlineData("Send it Tuesday, no Wednesday.", "Send it Wednesday.")]
    [InlineData("Send it Tuesday. No, Wednesday.", "Send it Wednesday.")]
    [InlineData("Send it Tuesday \u2014 no, Wednesday.", "Send it Wednesday.")]
    [InlineData("Meet me at the cafe, I mean the library.", "Meet me at the library.")]
    [InlineData("Meet me at the cafe, sorry, at the library.", "Meet me at the library.")]
    [InlineData("Call John, no, Mike.", "Call Mike.")]
    [InlineData("I'll be there at five, actually six.", "I'll be there at six.")]
    [InlineData("I'll be there at 5pm, wait, 6pm.", "I'll be there at 6pm.")]
    [InlineData("Buy two apples, I mean three apples.", "Buy three apples.")]
    [InlineData("The meeting is in March, or rather April.", "The meeting is in April.")]
    [InlineData("Tuesday, no, Wednesday works.", "Wednesday works.")]
    [InlineData("Send it Tuesday, no, Wednesday, and tell Bob.", "Send it Wednesday, and tell Bob.")]
    public void Corrections_keep_what_was_meant(string heard, string expected) => Assert.Equal(expected, Fix(heard));

    [Theory]
    [InlineData("Let's meet Monday. Scratch that, let's meet Tuesday.", "Let's meet Tuesday.")]
    [InlineData("Buy milk, scratch that, buy juice.", "Buy juice.")]
    public void Scratch_that_drops_what_came_before(string heard, string expected) => Assert.Equal(expected, Fix(heard));

    [Theory]
    [InlineData("It's, actually, pretty good.")]
    [InlineData("I said, no, I won't go.")]
    [InlineData("No, I don't think so.")]
    [InlineData("Yes, actually, I do.")]
    [InlineData("Done. No problem.")]
    [InlineData("Sorry, I'm late.")]
    [InlineData("Thanks, sorry for the wait.")]
    [InlineData("I mean it.")]
    [InlineData("Scratch that.")]
    [InlineData("The answer is no, and that's final.")]
    public void Ordinary_sentences_are_left_alone(string text) => Assert.Equal(text, Fix(text));

    [Fact]
    public void Several_corrections_in_one_take()
    {
        Assert.Equal("Send it Wednesday. Call Mike.", SpokenCleanup.ApplySelfCorrections("Send it Tuesday, no, Wednesday. Call John, no, Mike.", out int n));
        Assert.Equal(2, n);
    }
}

public sealed class ListTests
{
    private static string List(string s) => SpokenCleanup.MakeLists(s, out _);

    [Theory]
    // Ethan's checklist phrase.
    [InlineData("I need to buy eggs, milk and bread.", "I need to buy:\n- eggs\n- milk\n- bread")]
    [InlineData("I need to buy eggs, milk, and bread.", "I need to buy:\n- eggs\n- milk\n- bread")]
    [InlineData("Pack the tent, two sleeping bags and the stove.", "Pack:\n- the tent\n- two sleeping bags\n- the stove")]
    [InlineData("The colors are red, green, blue or yellow.", "The colors are:\n- red\n- green\n- blue\n- yellow")]
    [InlineData("Shopping list: eggs, milk and bread.", "Shopping list:\n- eggs\n- milk\n- bread")]
    public void Spoken_lists_become_bullets(string heard, string expected) => Assert.Equal(expected, List(heard));

    [Fact]
    public void Text_around_the_list_stays()
    {
        Assert.Equal("Quick note.\nI need to buy:\n- eggs\n- milk\n- bread\nThanks.",
            List("Quick note. I need to buy eggs, milk and bread. Thanks."));
    }

    [Theory]
    [InlineData("I need eggs and milk.")]
    [InlineData("I went home, made dinner and slept.")]
    [InlineData("Do we need eggs, milk and bread?")]
    [InlineData("I need to finish the report for the client by Friday, call the bank about the card that was blocked and pick up the kids.")]
    [InlineData("Hello there.")]
    [InlineData("I need to buy:\n- eggs\n- milk\n- bread")]
    public void Other_text_is_left_alone(string text) => Assert.Equal(text, List(text));
}

public sealed class FallbackPipelineTests
{
    private static float[] Speech(double seconds) => AudioTests.Sine(220, seconds, amp: 0.2f);

    private static async Task<(string Inserted, List<string> Log)> Run(string modelText, MurmurSettings settings, bool logText = false)
    {
        var log = new List<string>();
        var s = new FakeServer { Answer = _ => modelText };
        var i = new FakeInserter();
        var p = new GenieXDictationPipeline(new FakeRecorder(Speech(1)), () => s, i, () => true, log.Add, settings: () => settings) { LogText = logText };
        await p.FinishAsync(default);
        return (Assert.Single(i.Inserted), log);
    }

    [Fact]
    public async Task Fallbacks_run_when_the_model_misses()
    {
        var (text, log) = await Run("Send it Tuesday, no, Wednesday. I need to buy eggs, milk and bread.", new MurmurSettings());
        Assert.Equal("Send it Wednesday.\nI need to buy:\n- eggs\n- milk\n- bread", text);
        Assert.Contains("fixed 1 self-correction(s) and made 1 list(s)", Assert.Single(log));
        Assert.DoesNotContain("Wednesday", log[0]);
    }

    [Fact]
    public async Task Fallbacks_are_off_with_their_switches()
    {
        var heard = "Send it Tuesday, no, Wednesday. I need to buy eggs, milk and bread.";
        var (text, _) = await Run(heard, new MurmurSettings { CleanupEnabled = false, FormattingEnabled = false });
        Assert.Equal(heard, text);
        var (onlyLists, _) = await Run(heard, new MurmurSettings { CleanupEnabled = false });
        Assert.StartsWith("Send it Tuesday, no, Wednesday.\nI need to buy:", onlyLists);
    }

    [Fact]
    public async Task Text_is_logged_only_when_asked()
    {
        var (_, log) = await Run("Call John, no, Mike.", new MurmurSettings(), logText: true);
        Assert.Equal(3, log.Count);
        Assert.Equal("Model text: Call John, no, Mike.", log[1]);
        Assert.Equal("Final text: Call Mike.", log[2]);
    }
}
