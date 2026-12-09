using AlwaysBlue.Pipeline;
using Xunit;

namespace AlwaysBlue.Tests;

/// <summary>A download's progress line: the percentage for the bar, and the speed that is dropped once it goes stale.</summary>
public class DownloadProgressTests
{
    private const string WithRate = "Downloading x.msi: 4.2 of 12.0 MB, 3.1 MB/s, about 3s left (35%)";

    [Fact]
    public void The_percentage_and_the_speed_are_read_from_the_line()
    {
        Assert.Equal(35, AcquireStage.DownloadPercent(WithRate));
        Assert.Equal("Downloading x.msi: 4.2 of 12.0 MB (35%)", AcquireStage.WithoutRate(WithRate));
        Assert.Equal("Downloading x.msi: 1.0 MB", AcquireStage.WithoutRate("Downloading x.msi: 1.0 MB, 850 KB/s"));
        Assert.Equal("Downloading x.msi: 1.0 of 12.0 MB (8%)", AcquireStage.WithoutRate("Downloading x.msi: 1.0 of 12.0 MB (8%)"));
        // A file whose name looks like a speed is left alone: only the part before the percentage is the speed.
        Assert.Equal("Downloading a, 2.0 MB/s.exe: 1.0 MB", AcquireStage.WithoutRate("Downloading a, 2.0 MB/s.exe: 1.0 MB"));
    }

    [Fact]
    public void A_speed_with_no_newer_line_is_dropped_and_nothing_is_reported_after_the_stage()
    {
        var reported = new System.Collections.Concurrent.ConcurrentQueue<string>();
        using (var timer = new AcquireStage.StaleRateTimer(TimeSpan.FromMilliseconds(100), reported.Enqueue))
        {
            timer.Seen(WithRate);
            Assert.True(SpinWait.SpinUntil(() => !reported.IsEmpty, TimeSpan.FromSeconds(5)));
            Assert.Equal("Downloading x.msi: 4.2 of 12.0 MB (35%)", Assert.Single(reported));

            // A line without a speed disarms it; so does a newer line in time.
            timer.Seen("Downloading x.msi: 12.0 of 12.0 MB (100%)");
            Thread.Sleep(300);
            Assert.Single(reported);
            timer.Seen(WithRate);
        }
        Thread.Sleep(300);
        Assert.Single(reported); // disposed before it fired: the step's final message is never overwritten
    }
}
