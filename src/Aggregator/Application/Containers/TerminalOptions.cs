namespace ContainerForest.Aggregator.Application.Containers;

/// <summary>Configuration section "Terminals" (env: CF_TERMINALS__...): limits of exec and attach sessions (ADR-0022).</summary>
public sealed class TerminalOptions
{
    public const string SectionName = "Terminals";

    public int MaxSessionsPerUser { get; set; } = 5;

    public int MaxSessionsPerEnvironment { get; set; } = 20;

    /// <summary>A session without input or output for this long is closed.</summary>
    public TimeSpan IdleTimeout { get; set; } = TimeSpan.FromMinutes(15);

    /// <summary>
    /// How long before the idle close the client is warned, so the user can keep the session; at most half of
    /// <see cref="IdleTimeout"/> (see <see cref="IdleWarningBefore"/>).
    /// </summary>
    public TimeSpan IdleWarning { get; set; } = TimeSpan.FromMinutes(1);

    /// <summary><see cref="IdleWarning"/>, but no more than half of <see cref="IdleTimeout"/>.</summary>
    public TimeSpan IdleWarningBefore => IdleWarning < IdleTimeout / 2 ? IdleWarning : IdleTimeout / 2;

    /// <summary>A session is closed after this long, whatever it does.</summary>
    public TimeSpan MaxLength { get; set; } = TimeSpan.FromHours(8);

    public bool IsValid() =>
        MaxSessionsPerUser >= 1 && MaxSessionsPerEnvironment >= 1 && IdleTimeout > TimeSpan.Zero && IdleWarning > TimeSpan.Zero && MaxLength > TimeSpan.Zero;
}
