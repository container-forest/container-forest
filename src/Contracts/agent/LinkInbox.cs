namespace ContainerForest.Contracts.Agent;

/// <summary>
/// The receiving side of numbered messages on a link (ADR-0023): hands them over once each and in their order, whichever
/// session of the link they come on. Compiled into the agent and the aggregator alike, as both directions are numbered.
/// </summary>
/// <param name="sequence">The message's number on the link, from 1 up.</param>
public sealed class LinkInbox<T>(Func<T, ulong> sequence)
{
    /// <summary>The most messages held for a gap before them to fill; past that, newer ones wait to be sent again.</summary>
    public const int MaxEarlyMessages = 4096;

    private readonly Lock order = new();
    private readonly SortedDictionary<ulong, T> early = [];
    private ulong received;

    /// <summary>Everything numbered up to this has been handled, or will never come.</summary>
    public ulong Received
    {
        get
        {
            lock (order)
            {
                return received;
            }
        }
    }

    /// <summary>
    /// Hands a message, and those it was the gap before, to <paramref name="handle"/> in order. A repeat is skipped; one
    /// that comes early waits for the gap. Runs <paramref name="handle"/> under the lock, so messages of two sessions are
    /// never handled at once or out of order.
    /// </summary>
    public void Accept(T message, Action<T> handle)
    {
        lock (order)
        {
            var seq = sequence(message);
            if (seq <= received)
            {
                return;
            }

            if (seq != received + 1)
            {
                if (early.Count < MaxEarlyMessages)
                {
                    early.TryAdd(seq, message);
                }

                return;
            }

            received = seq;
            handle(message);
            HandleEarly(handle);
        }
    }

    /// <summary>The sender sends nothing up to <paramref name="settled"/> (again): no longer waits for it.</summary>
    public void Settle(ulong settled, Action<T> handle)
    {
        lock (order)
        {
            if (settled <= received)
            {
                return;
            }

            received = settled;
            foreach (var seq in early.Keys.TakeWhile(s => s <= settled).ToList())
            {
                early.Remove(seq);
            }

            HandleEarly(handle);
        }
    }

    private void HandleEarly(Action<T> handle)
    {
        while (early.Remove(received + 1, out var next))
        {
            received++;
            handle(next);
        }
    }
}
