namespace ContainerForest.Aggregator.Api.Contracts;

/// <summary>A terminal open on the aggregator (ADR-0022), as administrators see it.</summary>
/// <param name="Kind">"exec" or "attach".</param>
/// <param name="Input">Whether the user types into it: exec, or attach with input.</param>
/// <param name="Details">What the audit log has about it: the program and how many arguments follow, or "read-only".</param>
public sealed record OpenTerminalResponse(
    Guid Id,
    Guid UserId,
    string UserName,
    Guid EnvironmentId,
    string EnvironmentName,
    string ContainerName,
    string Kind,
    bool Input,
    string Details,
    DateTimeOffset StartedAt);
