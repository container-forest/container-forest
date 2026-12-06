using Google.Protobuf;

namespace ContainerForest.Contracts.Agent;

/// <summary>
/// Splits messages into <see cref="Fragment"/>s for capped connections (ADR-0023). Compiled into the agent and the
/// aggregator alike, so both sides cut and join the same way.
/// </summary>
public sealed class FragmentSplitter
{
    private long nextMessageId;

    /// <summary>The message's pieces of at most <paramref name="maxFragmentBytes"/> data each, or null when it fits into one.</summary>
    public IReadOnlyList<Fragment>? Split(IMessage message, int maxFragmentBytes)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxFragmentBytes);
        if (message.CalculateSize() <= maxFragmentBytes)
        {
            return null;
        }

        var bytes = message.ToByteArray();
        var id = (ulong)Interlocked.Increment(ref nextMessageId);
        var pieces = new List<Fragment>((bytes.Length + maxFragmentBytes - 1) / maxFragmentBytes);
        for (var offset = 0; offset < bytes.Length; offset += maxFragmentBytes)
        {
            var length = Math.Min(maxFragmentBytes, bytes.Length - offset);
            pieces.Add(new Fragment
            {
                MessageId = id,
                Index = (uint)pieces.Count,
                Last = offset + length == bytes.Length,
                Data = ByteString.CopyFrom(bytes, offset, length),
            });
        }

        return pieces;
    }
}

/// <summary>
/// Joins the <see cref="Fragment"/>s of one sender back into messages. Thread-safe: the pieces of a message may arrive
/// over two sessions of the same link at once. Pieces of a message that never completes (its session broke) are
/// dropped once <see cref="MaxOpenMessages"/> newer ones are open, or once all unfinished messages together hold more
/// than twice the largest message allowed.
/// </summary>
public sealed class FragmentAssembler<T>(MessageParser<T> parser, int maxMessageBytes)
    where T : IMessage<T>
{
    public const int MaxOpenMessages = 64;

    private readonly Lock gate = new();
    private readonly Dictionary<ulong, Partial> open = [];
    private readonly Queue<ulong> order = new();
    private long openBytes;

    /// <summary>The whole message once its last piece has come, otherwise null.</summary>
    /// <exception cref="InvalidDataException">A piece out of order, a message too large, or bytes that don't parse.</exception>
    public T? Add(Fragment fragment)
    {
        byte[] whole;
        lock (gate)
        {
            if (!open.TryGetValue(fragment.MessageId, out var partial))
            {
                if (fragment.Index != 0)
                {
                    // Its beginning was dropped or went down with a broken session: the rest is useless.
                    return default;
                }

                partial = new Partial();
                open[fragment.MessageId] = partial;
                order.Enqueue(fragment.MessageId);
                while (order.Count > MaxOpenMessages)
                {
                    Forget(order.Dequeue());
                }
            }

            if (fragment.Index < partial.NextIndex)
            {
                // Sent again after a write that seemed to fail.
                return default;
            }

            if (fragment.Index != partial.NextIndex)
            {
                Forget(fragment.MessageId);
                throw new InvalidDataException($"Fragment {fragment.Index} of message {fragment.MessageId} came out of order.");
            }

            if (partial.Buffer.Length + fragment.Data.Length > maxMessageBytes)
            {
                Forget(fragment.MessageId);
                throw new InvalidDataException($"Fragmented message {fragment.MessageId} is larger than {maxMessageBytes} bytes.");
            }

            fragment.Data.WriteTo(partial.Buffer);
            openBytes += fragment.Data.Length;
            partial.NextIndex++;
            if (fragment.Last)
            {
                whole = partial.Buffer.ToArray();
                Forget(fragment.MessageId);
            }
            else
            {
                // The oldest unfinished messages make room, possibly this one.
                while (openBytes > 2L * maxMessageBytes && order.TryDequeue(out var oldest))
                {
                    Forget(oldest);
                }

                return default;
            }
        }

        try
        {
            return parser.ParseFrom(whole);
        }
        catch (InvalidProtocolBufferException ex)
        {
            throw new InvalidDataException($"Fragmented message does not parse: {ex.Message}", ex);
        }
    }

    private void Forget(ulong messageId)
    {
        if (open.Remove(messageId, out var partial))
        {
            openBytes -= partial.Buffer.Length;
        }
    }

    private sealed class Partial
    {
        public MemoryStream Buffer { get; } = new();

        public uint NextIndex { get; set; }
    }
}
