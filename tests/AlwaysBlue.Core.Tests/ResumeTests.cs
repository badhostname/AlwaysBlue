// A version that was downloaded before is resumed, not reported as
// "Already at", while a stage its policy wants has not finished.
using AlwaysBlue.Catalog;
using AlwaysBlue.Config;
using AlwaysBlue.Pipeline;
using AlwaysBlue.State;
using Xunit;

namespace AlwaysBlue.Tests;

public class ResumeTests
{
    private static CatalogEntry Entry(bool package = true, bool publish = false, bool paused = false) => new()
    {
        Name = "App",
        Source = new SourceSpec { App = "App" },
        Schedule = new ScheduleSpec { Paused = paused },
        Packaging = new PackagingSpec { Enabled = package },
        Publish = new PublishSpec { Enabled = publish },
    };

    private static VersionState Done(params string[] stages)
    {
        var vs = new VersionState { Version = "1.0" };
        foreach (var s in stages) vs.Stages[s] = new StageRecord { Status = StageStatus.Succeeded };
        return vs;
    }

    private static readonly AlwaysBlueConfig Cfg = new();

    [Fact]
    public void A_failed_prepare_is_resumed()
        => Assert.Equal(StageNames.Prepare, DiscoverStage.UnfinishedStage(Entry(), Done(StageNames.Acquire), Cfg));

    [Fact]
    public void Run_to_package_leaves_publish_for_the_next_check()
        => Assert.Equal(StageNames.Publish, DiscoverStage.UnfinishedStage(Entry(publish: true), Done(StageNames.Acquire, StageNames.Prepare, StageNames.Package), Cfg));

    [Fact]
    public void A_finished_version_is_finished()
    {
        Assert.Null(DiscoverStage.UnfinishedStage(Entry(), Done(StageNames.Acquire, StageNames.Prepare, StageNames.Package), Cfg));
        Assert.Null(DiscoverStage.UnfinishedStage(Entry(publish: true), Done(StageNames.Acquire, StageNames.Prepare, StageNames.Package, StageNames.Publish), Cfg));
    }

    [Fact]
    public void Paused_or_package_off_wants_nothing_past_the_download()
    {
        Assert.Null(DiscoverStage.UnfinishedStage(Entry(paused: true, publish: true), Done(StageNames.Acquire), Cfg));
        Assert.Null(DiscoverStage.UnfinishedStage(Entry(package: false), Done(StageNames.Acquire), Cfg));
    }

    [Fact]
    public void The_publish_kill_switch_means_publish_is_not_owed()
    {
        var cfg = new AlwaysBlueConfig();
        cfg.Features.Publish = false;
        Assert.Null(DiscoverStage.UnfinishedStage(Entry(publish: true), Done(StageNames.Acquire, StageNames.Prepare, StageNames.Package), cfg));
    }
}
