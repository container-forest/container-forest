using ContainerForest.Aggregator.Domain.Common;
using ContainerForest.Aggregator.Domain.SystemUpdates;

namespace ContainerForest.Aggregator.Domain.Tests.SystemUpdates;

public sealed class SystemImageTagTests
{
    [Theory]
    [InlineData("ghcr.io/container-forest/agent:main", ImageTrack.Main, "main")]
    [InlineData("ghcr.io/container-forest/agent", ImageTrack.Latest, "latest")]
    [InlineData("registry:5000/container-forest/agent", ImageTrack.Latest, "latest")]
    [InlineData("ghcr.io/container-forest/agent:0.9", ImageTrack.Minor, "0.9")]
    [InlineData("ghcr.io/container-forest/agent:0.9.1", ImageTrack.Pinned, "0.9.1")]
    [InlineData("ghcr.io/container-forest/agent:main@sha256:abc", ImageTrack.Pinned, null)]
    public void Parse_reads_the_track_from_the_tag(string image, ImageTrack track, string? tag)
    {
        var parsed = SystemImageTag.Parse(image);

        Assert.Equal(track, parsed.Track);
        Assert.Equal(tag, parsed.Tag);
    }

    [Theory]
    [InlineData("x/agent:main", UpdateChannel.Main, Commit, true)]
    [InlineData("x/agent:main", UpdateChannel.Release, "0.9.0", false)]
    [InlineData("x/agent:latest", UpdateChannel.Release, "0.9.0", true)]
    [InlineData("x/agent:latest", UpdateChannel.Main, Commit, false)]
    [InlineData("x/agent:0.9", UpdateChannel.Release, "0.9.3", true)]
    [InlineData("x/agent:0.9", UpdateChannel.Release, "0.10.0", false)]
    [InlineData("x/agent:0.9.1", UpdateChannel.Release, "0.9.3", false)]
    public void Refuses_only_targets_outside_what_the_compose_file_follows(string image, UpdateChannel channel, string target, bool accepted) =>
        Assert.Equal(accepted, SystemImageTag.Parse(image).Refuses(channel, target) is null);

    [Theory]
    [InlineData(UpdateChannel.Main, Commit, true)]
    [InlineData(UpdateChannel.Main, "main", false)]
    [InlineData(UpdateChannel.Main, "1a2b3c4", false)]
    [InlineData(UpdateChannel.Release, "0.9.0", true)]
    [InlineData(UpdateChannel.Release, "latest", false)]
    [InlineData(UpdateChannel.Release, "0.9.0\n", false)]
    public void IsTarget_takes_only_immutable_tags(UpdateChannel channel, string tag, bool valid) =>
        Assert.Equal(valid, SystemImageTag.IsTarget(channel, tag));

    internal const string Commit = "0123456789abcdef0123456789abcdef01234567";
}

public sealed class UpdateRunTests
{
    private static readonly DateTimeOffset Now = TestData.Now;
    private static readonly EnvironmentId Central = EnvironmentId.New();
    private static readonly EnvironmentId Edge = EnvironmentId.New();

    [Fact]
    public void Start_skips_containers_that_cannot_take_the_target()
    {
        var run = Start(Draft(SystemComponent.Agent, Central, "x/agent:main"), Draft(SystemComponent.Agent, Edge, "x/agent:0.9.1"));

        var pinned = Assert.Single(run.Items, i => i.State == UpdateItemState.Skipped);
        Assert.Contains("pins :0.9.1", pinned.Message);
    }

    [Fact]
    public void Start_refuses_a_run_where_nothing_can_be_updated() =>
        Assert.Throws<DomainValidationException>(() => UpdateRun.Start(
            null, "admin", UpdateChannel.Main, SystemImageTagTests.Commit, "main", Central, "/data/backups/a.tar.gz", null,
            [Draft(SystemComponent.Agent, Edge, "x/agent:latest")], Now));

    [Fact]
    public void Start_refuses_a_moving_tag_as_the_target() =>
        Assert.Throws<DomainValidationException>(() => UpdateRun.Start(
            null, "admin", UpdateChannel.Main, "main", "main", Central, "/data/backups/a.tar.gz", null,
            [Draft(SystemComponent.Agent, Edge, "x/agent:main")], Now));

    [Fact]
    public void A_step_is_done_when_every_item_reached_its_goal_or_was_skipped()
    {
        var run = Start();
        run.StartStep(false, Now);
        foreach (var item in run.Items)
        {
            item.PullStarted(Now);
        }

        run.SettleStep();
        Assert.Equal(UpdateStepState.Running, run.StepState);

        run.Items[0].PullSucceeded(Now);
        run.Items[1].Fail("no space left", Now);
        run.Items[2].PullSucceeded(Now);
        run.SettleStep();
        Assert.Equal(UpdateStepState.Failed, run.StepState);

        run.SkipItem(2, Now);
        Assert.Equal(UpdateStepState.Done, run.StepState);
    }

    [Fact]
    public void StartStep_again_retries_only_what_failed()
    {
        var run = Start();
        run.StartStep(false, Now);
        run.Items[0].PullSucceeded(Now);
        run.Items[1].Fail("timeout", Now);
        run.Items[2].PullSucceeded(Now);
        run.SettleStep();

        run.StartStep(false, Now);

        Assert.Equal([UpdateItemState.Pulled, UpdateItemState.Pending, UpdateItemState.Pulled], run.Items.Select(i => i.State));
    }

    [Fact]
    public void Advance_after_the_pull_skips_what_is_not_pulled_and_steps_with_nothing_to_do()
    {
        var run = Start(
            Draft(SystemComponent.Aggregator, Central, "x/aggregator:main"),
            Draft(SystemComponent.Agent, Edge, "x/agent:main"));
        run.StartStep(false, Now);
        run.Items[0].Fail("denied", Now);
        run.Items[1].PullSucceeded(Now);
        run.SettleStep();

        run.Advance(Now);
        Assert.Equal(UpdateStep.Backup, run.Step);
        Assert.Equal(UpdateItemState.Skipped, run.Items[0].State);

        // The aggregator's step has only a skipped item, and no bot was chosen.
        run.Advance(Now);
        Assert.Equal(UpdateStep.Agents, run.Step);
        Assert.Equal(UpdateItemState.Pulled, run.Items[1].State);

        run.StartStep(false, Now);
        Assert.Equal(UpdateItemState.Queued, run.Items[1].State);
    }

    [Fact]
    public void A_running_step_can_be_neither_left_nor_cancelled()
    {
        var run = Start();
        run.StartStep(false, Now);

        Assert.Throws<DomainConflictException>(() => run.Advance(Now));
        Assert.Throws<DomainConflictException>(() => run.Cancel(Now));
    }

    [Fact]
    public void An_update_that_rolled_back_is_queued_again_on_retry()
    {
        var run = AtAgents();
        var item = run.Items.First(i => i.Component == SystemComponent.Agent);
        var other = run.Items.Last(i => i.Component == SystemComponent.Agent);
        item.UpdateSent("11111111-1111-1111-1111-111111111111", "new-id", Now);
        item.UpdateFinished(UpdateItemState.RolledBack, ["rolled back"], null, Now);
        other.UpdateSent("33333333-3333-3333-3333-333333333333", other.ContainerId, Now);
        other.UpdateFinished(UpdateItemState.Updated, [], null, Now);
        run.SettleStep();
        Assert.Equal(UpdateStepState.Failed, run.StepState);

        run.StartStep(false, Now);

        Assert.Equal(UpdateItemState.Queued, item.State);
        Assert.Null(item.AgentUpdateId);
        Assert.Equal("new-id", item.ContainerId);
        Assert.Equal(UpdateItemState.Updated, other.State);
    }

    [Fact]
    public void Complete_is_only_for_the_last_step_and_records_a_deleted_backup()
    {
        var run = Start(Draft(SystemComponent.Agent, Edge, "x/agent:main"));
        Assert.Throws<DomainConflictException>(() => run.Complete(true, Now));

        run.StartStep(false, Now);
        run.Items[0].PullSucceeded(Now);
        run.SettleStep();
        run.Advance(Now);
        run.StartStep(false, Now);
        run.BackupSucceeded(1234, null, null);
        run.Advance(Now);
        run.StartStep(false, Now);
        run.Items[0].UpdateSent("11111111-1111-1111-1111-111111111111", "c", Now);
        run.Items[0].UpdateFinished(UpdateItemState.Updated, [], null, Now);
        run.SettleStep();
        run.Advance(Now);
        Assert.Equal(UpdateStep.Finish, run.Step);

        run.Complete(true, Now);

        Assert.Equal(UpdateRunStatus.Completed, run.Status);
        Assert.True(run.BackupDeleted);
    }

    [Fact]
    public void Cancel_leaves_what_did_not_start()
    {
        var run = Start();

        run.Cancel(Now);

        Assert.Equal(UpdateRunStatus.Cancelled, run.Status);
        Assert.All(run.Items, i => Assert.Equal(UpdateItemState.Skipped, i.State));
    }

    private static UpdateRun AtAgents()
    {
        var run = Start();
        run.StartStep(false, Now);
        foreach (var item in run.Items)
        {
            item.PullSucceeded(Now);
        }

        run.SettleStep();
        run.Advance(Now);
        run.Advance(Now);
        while (run.Step != UpdateStep.Agents)
        {
            run.StartStep(false, Now);
            foreach (var item in run.ItemsOfStep())
            {
                item.UpdateSent("22222222-2222-2222-2222-222222222222", item.ContainerId, Now);
                item.UpdateFinished(UpdateItemState.Updated, [], null, Now);
            }

            run.SettleStep();
            run.Advance(Now);
        }

        run.StartStep(false, Now);
        return run;
    }

    private static UpdateRun Start(params UpdateRunItemDraft[] drafts) => UpdateRun.Start(
        null,
        "admin",
        UpdateChannel.Main,
        SystemImageTagTests.Commit,
        "main @ 0123456",
        Central,
        "/data/backups/forest-update.tar.gz",
        null,
        drafts.Length > 0
            ? drafts
            :
            [
                Draft(SystemComponent.Aggregator, Central, "x/aggregator:main"),
                Draft(SystemComponent.Agent, Central, "x/agent:main"),
                Draft(SystemComponent.Agent, Edge, "x/agent:main"),
            ],
        Now);

    private static UpdateRunItemDraft Draft(SystemComponent component, EnvironmentId environment, string image) => new(
        component, environment, environment == Central ? "central" : "edge", Guid.NewGuid().ToString("N"), component.ToString().ToLowerInvariant(),
        "forest", component.ToString().ToLowerInvariant(), image, "main @ fedcba9");
}
