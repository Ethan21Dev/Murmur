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
    // What the model tends to write: capitals, no commas, a lead before the first comma.
    [InlineData("I need to buy Eggs, Milk and Bread.", "I need to buy:\n- Eggs\n- Milk\n- Bread")]
    [InlineData("I need to buy eggs milk and bread.", "I need to buy:\n- eggs\n- milk\n- bread")]
    [InlineData("I need to buy eggs milk and bread", "I need to buy:\n- eggs\n- milk\n- bread")]
    [InlineData("My shopping list is eggs, milk, and bread.", "My shopping list is:\n- eggs\n- milk\n- bread")]
    [InlineData("Make a list of eggs, milk and bread.", "Make a list of:\n- eggs\n- milk\n- bread")]
    [InlineData("For the trip, pack a tent, a stove, and a sleeping bag.", "For the trip, pack:\n- a tent\n- a stove\n- a sleeping bag")]
    [InlineData("Today I need to email Sam, call the bank, and book the flights.", "Today I need to:\n- email Sam\n- call the bank\n- book the flights")]
    [InlineData("To do: email Sam, call the bank, book flights.", "To do:\n- email Sam\n- call the bank\n- book flights")]
    [InlineData("We need apples, bananas, oranges, or grapes.", "We need:\n- apples\n- bananas\n- oranges\n- grapes")]
    public void Spoken_lists_become_bullets(string heard, string expected) => Assert.Equal(expected, List(heard));

    [Theory]
    [InlineData("I need to pick up my son and go.")]
    [InlineData("I need to buy food today and tomorrow.")]
    [InlineData("I need to buy eggs, milk, bread.")]
    [InlineData("Can you grab eggs, milk, and bread from the store?")]
    [InlineData("I want to go home and sleep.")]
    public void Not_lists_stay_as_they_are(string heard) => Assert.Equal(heard, List(heard));

    [Theory]
    [InlineData("I need to buy:\n- eggs\n- milk\n- bread", ListStyle.Numbered, "I need to buy:\n1. eggs\n2. milk\n3. bread")]
    [InlineData("I need to buy:\n1. eggs\n2. milk\n3. bread", ListStyle.Bulleted, "I need to buy:\n- eggs\n- milk\n- bread")]
    [InlineData("To do:\n3) email Sam\n7) call the bank", ListStyle.Numbered, "To do:\n1. email Sam\n2. call the bank")]
    [InlineData("Line one.\n1999. A good year.", ListStyle.Bulleted, "Line one.\n1999. A good year.")]
    [InlineData("- one item only\nThen text.", ListStyle.Numbered, "- one item only\nThen text.")]
    public void List_style_is_applied(string text, ListStyle style, string expected) =>
        Assert.Equal(expected, SpokenCleanup.SetListStyle(text, style));

    [Theory]
    // Blank line before and after the list, none between items.
    [InlineData("I need to buy:\n1. eggs\n2. milk\n3. bread\nThen home.", "I need to buy:\n\n1. eggs\n2. milk\n3. bread\n\nThen home.")]
    [InlineData("I need to buy:\n\n1. eggs\n\n2. milk\n\n\n3. bread", "I need to buy:\n\n1. eggs\n2. milk\n3. bread")]
    [InlineData("- eggs\n\n- milk\n\n- bread", "- eggs\n- milk\n- bread")]
    [InlineData("Intro.\n\n- a\n- b\n\nAfter.", "Intro.\n\n- a\n- b\n\nAfter.")]
    // Not a list: left alone.
    [InlineData("First paragraph.\n\nSecond paragraph.", "First paragraph.\n\nSecond paragraph.")]
    [InlineData("- one item only\nThen text.", "- one item only\nThen text.")]
    [InlineData("One line.", "One line.")]
    public void Lists_are_spaced_from_the_text_around_them(string text, string expected) =>
        Assert.Equal(expected, SpokenCleanup.SpaceLists(text));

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
        Assert.Equal("Send it Wednesday.\nI need to buy:\n\n1. eggs\n2. milk\n3. bread", text);
        Assert.Contains("fixed 1 self-correction(s) and made 1 list(s)", Assert.Single(log));
        Assert.DoesNotContain("Wednesday", log[0]);
    }

    [Fact]
    public async Task Lists_follow_the_list_style()
    {
        var (bullets, _) = await Run("I need to buy eggs, milk and bread.", new MurmurSettings { ListStyle = ListStyle.Bulleted });
        Assert.Equal("I need to buy:\n\n- eggs\n- milk\n- bread", bullets);
        var (fromModel, _) = await Run("I need to buy:\n- eggs\n- milk\n- bread", new MurmurSettings());
        Assert.Equal("I need to buy:\n\n1. eggs\n2. milk\n3. bread", fromModel);
        var (off, _) = await Run("I need to buy:\n- eggs\n- milk\n- bread", new MurmurSettings { FormattingEnabled = false });
        Assert.Equal("I need to buy:\n- eggs\n- milk\n- bread", off);
    }

    [Fact]
    public async Task Model_lists_with_blank_lines_between_items_are_closed_up()
    {
        var (text, _) = await Run("I need to buy:\n\n- eggs\n\n- milk\n\n- bread\n\nThen I'll head home.", new MurmurSettings());
        Assert.Equal("I need to buy:\n\n1. eggs\n2. milk\n3. bread\n\nThen I'll head home.", text);
    }

    [Fact]
    public async Task Ethans_pasted_shape_comes_out_as_he_wants()
    {
        // What Ethan got on Dec 18 (blank lines after the lead-in and between items), and what he asked for.
        var model = "I need to buy:\r\n\r\n   \r\n\r\n1. eggs\r\n\r\n2. milk\r\n\r\n3. honey\r\n\r\n4. butter";
        var (text, _) = await Run(model, new MurmurSettings());
        Assert.Equal("I need to buy:\n\n1. eggs\n2. milk\n3. honey\n4. butter", text);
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
