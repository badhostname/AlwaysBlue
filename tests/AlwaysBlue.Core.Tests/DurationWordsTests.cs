using AlwaysBlue.Catalog;
using AlwaysBlue.Scheduling;
using Xunit;

namespace AlwaysBlue.Tests;

/// <summary>Durations in words for technicians, ISO 8601 in the files.</summary>
public class DurationWordsTests
{
    [Theory]
    [InlineData("PT30M", "30 minutes")]
    [InlineData("PT1H", "1 hour")]
    [InlineData("PT1H30M", "1 hour 30 minutes")]
    [InlineData("P1D", "1 day")]
    [InlineData("P1DT6H", "1 day 6 hours")]
    [InlineData("P7D", "1 week")]
    [InlineData("P14D", "2 weeks")]
    [InlineData("P10D", "10 days")]
    [InlineData("PT45S", "45 seconds")]
    [InlineData("", "")]
    [InlineData("PT0M", "none")]
    [InlineData("soon", "soon")]
    public void An_ISO_duration_reads_as_words(string iso, string words) => Assert.Equal(words, DurationWords.ToWords(iso));

    [Theory]
    [InlineData("30 minutes", "PT30M")]
    [InlineData("30 min", "PT30M")]
    [InlineData("30m", "PT30M")]
    [InlineData("1 h 30 min", "PT1H30M")]
    [InlineData("1 hour and 30 minutes", "PT1H30M")]
    [InlineData("1.5 hours", "PT1H30M")]
    [InlineData("2 Days", "P2D")]
    [InlineData("1 week", "P7D")]
    [InlineData("90 minutes", "PT1H30M")]
    [InlineData("pt30m", "PT30M")]
    [InlineData("P1DT6H", "P1DT6H")]
    [InlineData("none", "")]
    [InlineData("", "")]
    [InlineData("0", "")]
    public void Words_and_ISO_read_back_as_ISO(string text, string iso)
    {
        Assert.True(DurationWords.TryParse(text, out var parsed), text);
        Assert.Equal(iso, parsed);
        // What is written reads back as the same words.
        if (iso.Length > 0) Assert.True(ScheduleEvaluator.TryDuration(parsed, out _));
    }

    [Theory]
    [InlineData("soon")]
    [InlineData("30")]
    [InlineData("half an hour")]
    [InlineData("PTX")]
    [InlineData("minutes 30")]
    public void Text_that_is_no_duration_is_refused(string text)
    {
        Assert.False(DurationWords.TryParse(text, out var iso));
        Assert.Equal("", iso);
    }

    [Fact]
    public void The_schedule_summary_uses_the_same_words()
    {
        Assert.Equal("Every 1 week", ScheduleEvaluator.Describe(new ScheduleSpec { Frequency = ScheduleFrequency.Interval, Every = "P7D" }));
        Assert.Equal("Every 1 hour 30 minutes", ScheduleEvaluator.Describe(new ScheduleSpec { Frequency = ScheduleFrequency.Interval, Every = "PT1H30M" }));
        Assert.Equal("Every 6 hours", ScheduleEvaluator.Describe(new ScheduleSpec { Frequency = ScheduleFrequency.Interval, Every = "PT6H" }));
    }
}
