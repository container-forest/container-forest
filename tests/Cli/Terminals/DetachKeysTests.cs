using ContainerForest.Cli.Terminals;

namespace ContainerForest.Cli.Tests.Terminals;

public class DetachKeysTests
{
    [Fact]
    public void Ctrl_p_ctrl_q_detaches_and_nothing_after_it_goes_through()
    {
        var keys = new ExecSession.DetachKeys();

        Assert.Equal("ab"u8.ToArray(), keys.Filter([(byte)'a', (byte)'b', 0x10, 0x11, (byte)'z'], out var detach));
        Assert.True(detach);
    }

    [Fact]
    public void A_ctrl_p_followed_by_anything_else_goes_through_with_it()
    {
        var keys = new ExecSession.DetachKeys();

        Assert.Equal(new byte[] { 0x10, (byte)'x' }, keys.Filter([0x10, (byte)'x'], out var detach));
        Assert.False(detach);
    }

    [Fact]
    public void The_keys_may_come_in_separate_reads()
    {
        var keys = new ExecSession.DetachKeys();

        Assert.Equal("a"u8.ToArray(), keys.Filter([(byte)'a', 0x10], out var first));
        Assert.Empty(keys.Filter([0x11], out var second));
        Assert.Equal((false, true), (first, second));
    }

    [Fact]
    public void A_held_ctrl_p_is_released_by_the_next_read()
    {
        var keys = new ExecSession.DetachKeys();

        Assert.Empty(keys.Filter([0x10], out _));
        Assert.Equal(new byte[] { 0x10, (byte)'q' }, keys.Filter([(byte)'q'], out var detach));
        Assert.False(detach);
    }
}
