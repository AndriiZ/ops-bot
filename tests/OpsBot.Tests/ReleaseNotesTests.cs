using OpsBot.Services;

namespace OpsBot.Tests;

public class ReleaseNotesTests
{
    [Fact]
    public void Parses_changes_in_two_languages_and_ignores_other_lines()
    {
        var notes = ReleaseNotes.Parse(
            "Commit abc.\r\n\r\n" +
            "Changes since v1.0.0.5:\r\n- 🇺🇦 Перша зміна 🇬🇧 First change\r\n- 🇺🇦 Друга зміна 🇬🇧 Second change\r\n\r\nnot a change\r\n");

        Assert.NotNull(notes);
        Assert.Equal("v1.0.0.5", notes.Since);
        Assert.Equal(["Перша зміна", "Друга зміна"], notes.Changes.Select(c => c.Uk));
        Assert.Equal(["First change", "Second change"], notes.Changes.Select(c => c.En));
        Assert.Equal(0, notes.Omitted);
    }

    [Fact]
    public void A_change_without_the_flags_or_with_one_flag_has_the_same_text_in_both_languages()
    {
        var notes = ReleaseNotes.Parse("Changes:\n- Plain change\n- 🇺🇦 Тільки українською\n- 🇬🇧 English only\n");

        Assert.NotNull(notes);
        Assert.Null(notes.Since);
        Assert.Equal([("Plain change", "Plain change"), ("Тільки українською", "Тільки українською"), ("English only", "English only")],
            notes.Changes.Select(c => (c.Uk, c.En)));
    }

    [Fact]
    public void Long_lists_and_long_changes_are_cut()
    {
        var lines = string.Join('\n', Enumerable.Range(1, ReleaseNotes.MaxChanges + 5).Select(i => $"- change {i}"));
        var notes = ReleaseNotes.Parse($"Changes:\n{lines}");

        Assert.NotNull(notes);
        Assert.Equal(ReleaseNotes.MaxChanges, notes.Changes.Count);
        Assert.Equal(5, notes.Omitted);

        var long1 = ReleaseNotes.Parse($"Changes:\n- {new string('x', ReleaseNotes.MaxChangeLength + 100)}");
        Assert.Equal(ReleaseNotes.MaxChangeLength, Assert.Single(long1!.Changes).Uk.Length);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("Commit abc. Nothing else.")]
    public void A_description_without_a_list_gives_null(string? body) => Assert.Null(ReleaseNotes.Parse(body));

    [Theory]
    [InlineData("v1.0.0.13", true)]
    [InlineData("v2.1", true)]
    [InlineData("1.0.0.13", false)]
    [InlineData("build-9", false)]
    [InlineData("v", false)]
    [InlineData("v1.0.0.1;rm", false)]
    public void A_release_tag_is_v_and_a_version(string tag, bool expected) => Assert.Equal(expected, ReleaseNotes.IsReleaseTag(tag));

    [Fact]
    public void The_duration_is_in_the_language_of_the_texts()
    {
        Assert.Equal("3 год 15 хв", OpsBot.Chat.Texts.Uk.Duration(new TimeSpan(3, 15, 0)));
        Assert.Equal("3 h 15 min", OpsBot.Chat.Texts.En.Duration(new TimeSpan(3, 15, 0)));
        Assert.Equal("2 доби 5 год", OpsBot.Chat.Texts.Uk.Duration(new TimeSpan(2, 5, 30, 0)));
        Assert.Equal("5 діб", OpsBot.Chat.Texts.Uk.Duration(TimeSpan.FromDays(5)));
        Assert.Equal("11 діб", OpsBot.Chat.Texts.Uk.Duration(TimeSpan.FromDays(11)));
        Assert.Equal("1 доба", OpsBot.Chat.Texts.Uk.Duration(TimeSpan.FromDays(1)));
        Assert.Equal("45 min", OpsBot.Chat.Texts.En.Duration(TimeSpan.FromMinutes(45)));
        Assert.Equal("17 год", OpsBot.Chat.Texts.Uk.Duration(new TimeSpan(17, 10, 0), withMinutes: false));
    }
}
