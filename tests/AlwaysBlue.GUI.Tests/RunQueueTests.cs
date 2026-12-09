// The GUI's line of runs (one goes, the rest wait their turn) and the nav rail's Apps bubbles.
using AlwaysBlue.Pipeline;
using AlwaysBlue.Services;
using AlwaysBlue.ViewModels;
using Xunit;

namespace AlwaysBlue.GUI.Tests;

public class RunQueueTests
{
    [Fact]
    public void A_request_is_described_by_its_apps_and_stages()
    {
        Assert.Equal("Run scheduled apps", RunRequest.Describe(new RunOptions()));
        Assert.Equal("Run every app", RunRequest.Describe(new RunOptions { Force = true }));
        Assert.Equal("Run IZArc.IZArc", RunRequest.Describe(new RunOptions { Names = new[] { "IZArc.IZArc" } }));
        Assert.Equal("Run Zoom (download only)", RunRequest.Describe(new RunOptions { Names = new[] { "Zoom" }, Force = true, StopAfter = StageNames.Acquire }));
        Assert.Equal("Run Zoom 6.1 from Prepare (to package, no publish)",
            RunRequest.Describe(new RunOptions { Names = new[] { "Zoom" }, StartAt = StageNames.Prepare, StopAfter = StageNames.Package, Version = "6.1" }));
        Assert.Equal("Run 6 apps (a, b, c, d, e, …)", RunRequest.Describe(new RunOptions { Names = new[] { "a", "b", "c", "d", "e", "f" } }));
    }

    [Fact]
    public void The_same_run_asked_twice_is_queued_once()
    {
        var q = new RunQueue();
        var zoom = RunRequest.For(new RunOptions { Names = new[] { "Zoom" } });
        Assert.True(q.TryAdd(zoom));
        Assert.False(q.TryAdd(RunRequest.For(new RunOptions { Names = new[] { "zoom" } })), "the same app, case apart");
        Assert.True(q.TryAdd(RunRequest.For(new RunOptions { Names = new[] { "Zoom" }, StopAfter = StageNames.Acquire })), "other stages: another run");
        Assert.True(q.TryAdd(RunRequest.For(new RunOptions())));
        Assert.False(q.TryAdd(RunRequest.For(new RunOptions())), "run scheduled apps, twice");
        Assert.Equal(3, q.WaitingCount);
        Assert.Equal("3 waiting", q.WaitingText);

        q.Start(zoom);
        Assert.Same(zoom, q.Current);
        Assert.Equal(2, q.WaitingCount);
        Assert.False(q.TryAdd(RunRequest.For(new RunOptions { Names = new[] { "Zoom" } })), "going already");
        q.Finish();
        Assert.Null(q.Current);
        Assert.True(q.TryAdd(RunRequest.For(new RunOptions { Names = new[] { "Zoom" } })), "over: it can run again");
    }

    [Fact]
    public void An_app_is_active_while_a_run_naming_it_goes_or_waits()
    {
        var q = new RunQueue();
        var first = RunRequest.For(new RunOptions { Names = new[] { "Zoom" } });
        var second = RunRequest.For(new RunOptions { Names = new[] { "1Password", "PuTTY" } });
        var third = RunRequest.For(new RunOptions { Names = new[] { "Zotero" } });
        var all = RunRequest.For(new RunOptions());
        foreach (var r in new[] { first, second, third, all }) Assert.True(q.TryAdd(r));
        q.Start(first);
        Assert.Equal("running", q.WhereIs("zoom"));
        Assert.Equal("waiting (next in line)", q.WhereIs("PuTTY"));
        Assert.Equal("waiting (2nd in line)", q.WhereIs("Zotero"));
        Assert.Null(q.WhereIs("Chrome"));
        Assert.True(q.IsActive("1Password"));
        Assert.False(q.IsActive("Chrome"), "a run of every app names no app until it starts");
        q.Remove(second);
        Assert.Equal("waiting (next in line)", q.WhereIs("Zotero"));
        Assert.Equal("", new RunQueue().WaitingText);
    }

    [Fact]
    public void Collapsed_the_rail_shows_one_Apps_bubble_the_attention_count_first()
    {
        var nav = new NavStatus { AppsNewVersions = 2 };
        Assert.True(nav.ShowAppsNewVersions);
        nav.AppsNeedingAttention = 1;
        Assert.True(nav.ShowAppsNewVersions, "expanded: both bubbles side by side");
        nav.NavCollapsed = true;
        Assert.False(nav.ShowAppsNewVersions, "collapsed: the attention bubble takes the icon's corner");
        nav.AppsNeedingAttention = 0;
        Assert.True(nav.ShowAppsNewVersions);
        nav.AppsNewVersions = 0;
        Assert.False(nav.ShowAppsNewVersions);
    }
}
