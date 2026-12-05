using ContainerForest.Contracts.Agent;
using Google.Protobuf;

namespace ContainerForest.Agent.Tests.Connection;

public class MessageFragmentsTests
{
    private readonly FragmentSplitter splitter = new();
    private readonly FragmentAssembler<ControllerMessage> assembler = new(ControllerMessage.Parser, 1 << 20);

    [Fact]
    public void A_message_that_fits_goes_whole()
    {
        Assert.Null(splitter.Split(Deploy(100), 2048));
    }

    [Fact]
    public void Pieces_join_back_into_the_message_and_each_message_gets_its_own_id()
    {
        var message = Deploy(5000);
        var pieces = splitter.Split(message, 1000)!;
        var other = splitter.Split(Deploy(3000), 1000)!;

        Assert.All(pieces, p => Assert.True(p.Data.Length <= 1000));
        Assert.Equal([false, false, false, false, false, true], pieces.Select(p => p.Last));
        Assert.NotEqual(pieces[0].MessageId, other[0].MessageId);
        Assert.All(pieces.SkipLast(1), p => Assert.Null(assembler.Add(p)));
        Assert.Equal(message, assembler.Add(pieces[^1]));
    }

    [Fact]
    public void Interleaved_messages_and_repeated_pieces_still_join()
    {
        var first = Deploy(2500);
        var second = Deploy(2600);
        var a = splitter.Split(first, 1000)!;
        var b = splitter.Split(second, 1000)!;

        Assert.Null(assembler.Add(a[0]));
        Assert.Null(assembler.Add(b[0]));
        Assert.Null(assembler.Add(a[1]));
        Assert.Null(assembler.Add(a[1]));
        Assert.Null(assembler.Add(b[1]));
        Assert.Equal(first, assembler.Add(a[2]));
        Assert.Equal(second, assembler.Add(b[2]));
    }

    [Fact]
    public void A_message_whose_beginning_is_missing_is_dropped_quietly()
    {
        var pieces = splitter.Split(Deploy(2500), 1000)!;

        Assert.Null(assembler.Add(pieces[1]));
        Assert.Null(assembler.Add(pieces[2]));
    }

    [Fact]
    public void A_gap_or_an_oversized_message_is_refused()
    {
        var pieces = splitter.Split(Deploy(2500), 1000)!;
        var small = new FragmentAssembler<ControllerMessage>(ControllerMessage.Parser, 1500);

        assembler.Add(pieces[0]);
        Assert.Throws<InvalidDataException>(() => assembler.Add(pieces[2]));
        small.Add(pieces[0]);
        Assert.Throws<InvalidDataException>(() => small.Add(pieces[1]));
    }

    [Fact]
    public void Unfinished_messages_together_hold_at_most_twice_the_largest_one()
    {
        var bounded = new FragmentAssembler<ControllerMessage>(ControllerMessage.Parser, 3000);
        var first = splitter.Split(Deploy(2500), 1000)!;
        var second = splitter.Split(Deploy(2500), 1000)!;
        var third = splitter.Split(Deploy(2500), 1000)!;
        var fourth = splitter.Split(Deploy(2500), 1000)!;

        foreach (var piece in new[] { first[0], first[1], second[0], second[1], third[0], third[1], fourth[0] })
        {
            Assert.Null(bounded.Add(piece));
        }

        // The oldest went to make room: its last piece no longer completes anything, the others still do.
        Assert.Null(bounded.Add(first[2]));
        Assert.NotNull(bounded.Add(second[2]));
        Assert.NotNull(bounded.Add(third[2]));
    }

    private static ControllerMessage Deploy(int bytes) => new()
    {
        RequestId = "r1",
        DeployStack = new DeployStack { Files = { new StackFile { Path = "compose.yaml", Content = ByteString.CopyFrom(new byte[bytes]) } } },
    };
}
