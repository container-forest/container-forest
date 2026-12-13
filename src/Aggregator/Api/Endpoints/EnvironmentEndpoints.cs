using System.Globalization;
using System.Net.ServerSentEvents;
using System.Runtime.CompilerServices;
using ContainerForest.Aggregator.Api.Contracts;
using ContainerForest.Aggregator.Application.Access;
using ContainerForest.Aggregator.Application.Agents;
using ContainerForest.Aggregator.Application.Stacks;
using ContainerForest.Aggregator.Application.Containers;
using ContainerForest.Aggregator.Application.Environments;
using ContainerForest.Aggregator.Application.Registries;
using Microsoft.AspNetCore.Http.HttpResults;
using ContainerForest.Aggregator.Domain.Common;

namespace ContainerForest.Aggregator.Api.Endpoints;

/// <summary>Environments and containers for the panel (see EnvironmentContracts).</summary>
internal static class EnvironmentEndpoints
{
    public static IEndpointRouteBuilder MapEnvironmentEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/environments")
            .WithTags("Environments")
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden);

        group.MapGet("/", async (EnvironmentService environments, CancellationToken ct) =>
                (await environments.ListVisibleAsync(ct))
                    .OrderBy(e => e.Name, StringComparer.OrdinalIgnoreCase)
                    .Select(ToResponse)
                    .ToList())
            .WithName("ListEnvironments");

        group.MapEnvironmentAdministration();
        group.MapRegistryCredentials();
        group.MapEnvironmentRoles();

        group.MapGet("/{id:guid}/containers", async (Guid id, ContainerQueryService containers, CancellationToken ct) =>
                (await containers.ListAsync(EnvironmentId.From(id), ct))
                    .Select(v => new ContainerResponse(
                        v.Container.Id,
                        v.Container.Name,
                        v.Container.State,
                        v.Container.Image,
                        v.Container.StackName,
                        v.Container.ServiceName,
                        v.Container.StatusText,
                        v.Container.CreatedAt,
                        v.CanControl,
                        v.IsSystem,
                        v.CanRemove && !v.IsSystem,
                        v.CanExec,
                        v.CanAttach,
                        v.Container.Completed))
                    .ToList())
            .WithName("ListContainers")
            .ProducesProblem(StatusCodes.Status404NotFound)
            .WithAgentProblems();

        group.MapGet(
                "/{id:guid}/containers/{containerId}/details",
                async (Guid id, string containerId, ContainerInspectionService service, CancellationToken ct) =>
                {
                    var d = await service.InspectAsync(EnvironmentId.From(id), containerId, ct);
                    return new ContainerDetailsResponse(
                        d.Id, d.Image, d.ImageId, d.Entrypoint, d.Command, d.WorkingDir, d.User, d.Hostname, d.RestartPolicy,
                        d.RestartMaxRetries, d.RestartCount, d.StartedAt, d.FinishedAt, d.ExitCode,
                        d.Ports.Select(p => new ContainerPortResponse(p.Port, p.Protocol, p.HostIp, p.HostPort)).ToList(),
                        d.Mounts.Select(m => new ContainerMountResponse(m.Type, m.Source, m.Name, m.Destination, m.ReadOnly)).ToList(),
                        d.Labels,
                        d.EnvNames,
                        d.Networks.Select(n => new ContainerNetworkResponse(n.Name, n.IpAddress, n.Aliases)).ToList(),
                        d.Health is { } h
                            ? new ContainerHealthResponse(h.Status, h.FailingStreak, h.Test, h.LastCheckAt, h.LastExitCode, h.LastOutput)
                            : null);
                })
            .WithName("GetContainerDetails")
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .WithAgentProblems();

        group.MapGet(
                "/{id:guid}/containers/{containerId}/logs",
                async (Guid id, string containerId, int? tail, DateTimeOffset? since, ContainerLogService logs, CancellationToken ct) =>
                {
                    var lines = await logs.ReadAsync(EnvironmentId.From(id), containerId, tail, since, ct);
                    return new ContainerLogsResponse(lines.Select(l => new ContainerLogLineResponse(l.At, l.Stream, l.Text)).ToList());
                })
            .WithName("GetContainerLogs")
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .WithAgentProblems();

        group.MapGet(
                "/{id:guid}/containers/{containerId}/logs/follow",
                async (Guid id, string containerId, int? tail, DateTimeOffset? since, HttpContext http, ContainerLogService logs, CancellationToken ct) =>
                {
                    // EventSource reconnects with the id of the last event it got: resume from that line's time. Lines
                    // of that same millisecond come again, and the client drops them as it does for since.
                    if (long.TryParse(http.Request.Headers["Last-Event-ID"], NumberStyles.None, CultureInfo.InvariantCulture, out var lastMs))
                    {
                        since = DateTimeOffset.FromUnixTimeMilliseconds(lastMs);
                        tail = ContainerLogService.MaxTailLines;
                    }

                    var follow = await logs.FollowAsync(EnvironmentId.From(id), containerId, tail, since, ct);
                    http.Response.RegisterForDisposeAsync(follow);
                    // Results, not TypedResults: the typed result would describe each event as an SseItem in the
                    // OpenAPI document, while clients need the shape of its data.
                    return Results.ServerSentEvents(LogEventsAsync(follow, ct));
                })
            .WithName("FollowContainerLogs")
            .Produces<ContainerLogEventResponse>(StatusCodes.Status200OK, "text/event-stream")
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .WithAgentProblems();

        group.MapContainerAction("start", "StartContainer", ContainerAction.Start, hasStopTimeout: false);
        group.MapContainerAction("stop", "StopContainer", ContainerAction.Stop, hasStopTimeout: true);
        group.MapContainerAction("restart", "RestartContainer", ContainerAction.Restart, hasStopTimeout: true);
        group.MapContainerAction("remove", "RemoveContainer", ContainerAction.Remove, hasStopTimeout: false);

        group.MapGet("/{id:guid}/unmanaged-stacks", async (Guid id, UnmanagedStackService service, CancellationToken ct) =>
                (await service.ListAsync(EnvironmentId.From(id), ct))
                    .OrderBy(v => v.Stack.Name, StringComparer.Ordinal)
                    .Select(v => new UnmanagedStackResponse(
                        v.Stack.Name, v.Stack.Directory, v.Stack.ConfigFiles, v.Stack.IsSystem, v.Stack.HasContainers, v.CanRestart, v.CanDeploy))
                    .ToList())
            .WithName("ListUnmanagedStacks")
            .ProducesProblem(StatusCodes.Status404NotFound)
            .WithAgentProblems();

        group.MapUnmanagedStackAction("up", "UpUnmanagedStack", UnmanagedStackAction.Up, hasStopTimeout: false);
        group.MapUnmanagedStackAction("pull", "PullUnmanagedStack", UnmanagedStackAction.Pull, hasStopTimeout: false);
        group.MapUnmanagedStackAction("restart", "RestartUnmanagedStack", UnmanagedStackAction.Restart, hasStopTimeout: true);
        group.MapUnmanagedStackAction("down", "DownUnmanagedStack", UnmanagedStackAction.Down, hasStopTimeout: true);

        return app;
    }

    /// <summary>
    /// The events of a follow. It ends with "end" when the container's log ends; after
    /// <see cref="ContainerLogService.FollowLifetime"/>, or when the agent goes away, it just stops, and the client's
    /// reconnect checks its credentials and the agent again.
    /// </summary>
    private static async IAsyncEnumerable<SseItem<ContainerLogEventResponse>> LogEventsAsync(
        IContainerLogFollow follow, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        lifetime.CancelAfter(ContainerLogService.FollowLifetime);

        // At once, even before the first line: the client sees the follow open, and learns how soon to reconnect.
        yield return new SseItem<ContainerLogEventResponse>(new ContainerLogEventResponse([], 0), "lines")
        {
            ReconnectionInterval = TimeSpan.FromSeconds(1),
        };

        string? lastId = null;
        await using var chunks = follow.ReadAllAsync(lifetime.Token).GetAsyncEnumerator(lifetime.Token);
        while (true)
        {
            bool more;
            try
            {
                more = await chunks.MoveNextAsync();
            }
            catch (OperationCanceledException)
            {
                yield break;
            }
            catch (AgentException)
            {
                yield break;
            }

            if (!more)
            {
                break;
            }

            var chunk = chunks.Current;
            if (chunk.Lines.LastOrDefault(l => l.At is not null)?.At is { } at)
            {
                lastId = at.ToUnixTimeMilliseconds().ToString(CultureInfo.InvariantCulture);
            }

            yield return new SseItem<ContainerLogEventResponse>(
                new ContainerLogEventResponse(
                    chunk.Lines.Select(l => new ContainerLogLineResponse(l.At, l.Stream, l.Text)).ToList(), chunk.DroppedLines),
                "lines")
            {
                EventId = lastId,
            };
        }

        yield return new SseItem<ContainerLogEventResponse>(new ContainerLogEventResponse([], 0), "end") { EventId = lastId };
    }

    /// <summary>
    /// One endpoint per action, so the OpenAPI document (and the panel's typed client) shows which actions take a
    /// stop timeout instead of a free-form action name.
    /// </summary>
    private static void MapContainerAction(
        this RouteGroupBuilder group, string verb, string name, ContainerAction action, bool hasStopTimeout)
    {
        var route = $"/{{id:guid}}/containers/{{containerId}}/{verb}";
        var endpoint = hasStopTimeout
            ? group.MapPost(route, (Guid id, string containerId, int? timeoutSeconds, ContainerCommandService commands, CancellationToken ct) =>
                RunAsync(commands, id, containerId, action, timeoutSeconds, ct))
            : group.MapPost(route, (Guid id, string containerId, ContainerCommandService commands, CancellationToken ct) =>
                RunAsync(commands, id, containerId, action, timeoutSeconds: null, ct));

        endpoint
            .WithName(name)
            .Produces(StatusCodes.Status204NoContent)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .WithAgentProblems();
    }

    private static void MapUnmanagedStackAction(
        this RouteGroupBuilder group, string verb, string name, UnmanagedStackAction action, bool hasStopTimeout)
    {
        var route = $"/{{id:guid}}/unmanaged-stacks/{{stackName}}/{verb}";
        var endpoint = hasStopTimeout
            ? group.MapPost(route, (Guid id, string stackName, int? timeoutSeconds, UnmanagedStackService service, CancellationToken ct) =>
                RunUnmanagedAsync(service, id, stackName, action, timeoutSeconds, ct))
            : group.MapPost(route, (Guid id, string stackName, UnmanagedStackService service, CancellationToken ct) =>
                RunUnmanagedAsync(service, id, stackName, action, timeoutSeconds: null, ct));

        endpoint
            .WithName(name)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .WithAgentProblems();
    }

    private static async Task<StackCommandResponse> RunUnmanagedAsync(
        UnmanagedStackService service, Guid id, string stackName, UnmanagedStackAction action, int? timeoutSeconds, CancellationToken ct)
    {
        var stopTimeout = timeoutSeconds is { } seconds ? TimeSpan.FromSeconds(seconds) : (TimeSpan?)null;
        var result = await service.ExecuteAsync(EnvironmentId.From(id), stackName, action, stopTimeout, ct);
        return new StackCommandResponse(result.Succeeded, result.Error, result.Output);
    }

    private static async Task<IResult> RunAsync(
        ContainerCommandService commands, Guid id, string containerId, ContainerAction action, int? timeoutSeconds, CancellationToken ct)
    {
        var stopTimeout = timeoutSeconds is { } seconds ? TimeSpan.FromSeconds(seconds) : (TimeSpan?)null;
        await commands.ExecuteAsync(EnvironmentId.From(id), containerId, action, stopTimeout, ct);
        return TypedResults.NoContent();
    }

    /// <summary>Creating and changing environments, their agents' enrollment and revocation. Administrators only.</summary>
    private static void MapEnvironmentAdministration(this RouteGroupBuilder group)
    {
        group.MapPost("/", async (CreateEnvironmentRequest request, EnvironmentService environments, CancellationToken ct) =>
            {
                var created = await environments.CreateAsync(request.Name, request.Slug, request.IsPrivate, ct);
                return TypedResults.Created(
                    $"/api/environments/{created.Id}",
                    new EnvironmentCreatedResponse(created.Id.Value, created.Name, created.EnrollmentToken.Token, created.EnrollmentToken.ExpiresAt, created.Slug));
            })
            .WithName("CreateEnvironment")
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status409Conflict);

        group.MapPut("/{id:guid}", async (Guid id, UpdateEnvironmentRequest request, EnvironmentService environments, CancellationToken ct) =>
                ToResponse(await environments.UpdateAsync(EnvironmentId.From(id), request.Name, request.Slug, request.IsPrivate, ct)))
            .WithName("UpdateEnvironment")
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict);

        group.MapPost("/{id:guid}/enrollment-token", async (Guid id, EnvironmentService environments, CancellationToken ct) =>
            {
                var token = await environments.IssueEnrollmentTokenAsync(EnvironmentId.From(id), ct);
                return new EnrollmentTokenResponse(token.Token, token.ExpiresAt);
            })
            .WithName("IssueEnrollmentToken")
            .ProducesProblem(StatusCodes.Status404NotFound);

        group.MapPost("/{id:guid}/revoke-agent", async (Guid id, EnvironmentService environments, CancellationToken ct) =>
            {
                await environments.RevokeAgentAsync(EnvironmentId.From(id), ct);
                return TypedResults.NoContent();
            })
            .WithName("RevokeAgent")
            .ProducesProblem(StatusCodes.Status404NotFound);

        group.MapDelete("/{id:guid}", async (Guid id, EnvironmentService environments, CancellationToken ct) =>
            {
                await environments.RemoveAsync(EnvironmentId.From(id), ct);
                return TypedResults.NoContent();
            })
            .WithName("RemoveEnvironment")
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict);
    }

    /// <summary>Logins for private registries the environment's stacks pull from. Administrators only; passwords are never returned.</summary>
    private static void MapRegistryCredentials(this RouteGroupBuilder group)
    {
        group.MapGet("/{id:guid}/registry-credentials", async (Guid id, RegistryCredentialService service, CancellationToken ct) =>
                (await service.ListAsync(EnvironmentId.From(id), ct)).Select(ToResponse).ToList())
            .WithName("ListRegistryCredentials")
            .ProducesProblem(StatusCodes.Status404NotFound);

        // PUT by server: setting the credentials of a registry again replaces them, e.g. after a token rotation.
        group.MapPut(
                "/{id:guid}/registry-credentials",
                async Task<Results<Created<RegistryCredentialResponse>, Ok<RegistryCredentialResponse>>> (
                    Guid id, SetRegistryCredentialRequest request, RegistryCredentialService service, CancellationToken ct) =>
                {
                    var (credential, created) = await service.SetAsync(
                        EnvironmentId.From(id), request.Server, request.Username, request.Password, ct);
                    var response = ToResponse(credential);
                    return created
                        ? TypedResults.Created($"/api/environments/{id}/registry-credentials/{credential.Id}", response)
                        : TypedResults.Ok(response);
                })
            .WithName("SetRegistryCredential")
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status404NotFound);

        group.MapDelete(
                "/{id:guid}/registry-credentials/{credentialId:guid}",
                async (Guid id, Guid credentialId, RegistryCredentialService service, CancellationToken ct) =>
                {
                    await service.DeleteAsync(EnvironmentId.From(id), RegistryCredentialId.From(credentialId), ct);
                    return TypedResults.NoContent();
                })
            .WithName("DeleteRegistryCredential")
            .ProducesProblem(StatusCodes.Status404NotFound);
    }

    /// <summary>Roles on the environment and its stacks, for administrators and the environment's administrators.</summary>
    private static void MapEnvironmentRoles(this RouteGroupBuilder group)
    {
        group.MapGet("/{id:guid}/role-assignments", async (Guid id, EnvironmentRoleService service, CancellationToken ct) =>
                (await service.ListAsync(EnvironmentId.From(id), ct)).Select(ToResponse).ToList())
            .WithName("ListEnvironmentRoles")
            .ProducesProblem(StatusCodes.Status404NotFound);

        group.MapPost(
                "/{id:guid}/role-assignments",
                async (Guid id, GrantEnvironmentRoleRequest request, EnvironmentRoleService service, CancellationToken ct) =>
                {
                    var view = await service.GrantAsync(
                        EnvironmentId.From(id), request.UserName, request.StackId is { } s ? StackId.From(s) : null, request.Role, ct);
                    return TypedResults.Created($"/api/environments/{id}/role-assignments/{view.Id}", ToResponse(view));
                })
            .WithName("GrantEnvironmentRole")
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict);

        group.MapPut(
                "/{id:guid}/role-assignments/{assignmentId:guid}",
                async (Guid id, Guid assignmentId, ChangeEnvironmentRoleRequest request, EnvironmentRoleService service, CancellationToken ct) =>
                    ToResponse(await service.ChangeAsync(EnvironmentId.From(id), RoleAssignmentId.From(assignmentId), request.Role, ct)))
            .WithName("ChangeEnvironmentRole")
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status404NotFound);

        group.MapDelete(
                "/{id:guid}/role-assignments/{assignmentId:guid}",
                async (Guid id, Guid assignmentId, EnvironmentRoleService service, CancellationToken ct) =>
                {
                    await service.RevokeAsync(EnvironmentId.From(id), RoleAssignmentId.From(assignmentId), ct);
                    return TypedResults.NoContent();
                })
            .WithName("RevokeEnvironmentRole")
            .ProducesProblem(StatusCodes.Status404NotFound);
    }

    private static EnvironmentRoleResponse ToResponse(EnvironmentRoleView v) =>
        new(v.Id.Value, v.UserId.Value, v.UserName, v.StackId?.Value, v.StackName, v.Role, v.GrantedAt);

    private static EnvironmentResponse ToResponse(EnvironmentSummary e) => new(
        e.Id.Value, e.Name, e.Slug, e.FormerSlugs, e.IsPrivate, e.IsEnrolled, e.IsOnline, e.AgentHostname, e.AgentVersion, e.LastSeenAt, e.Role, e.EnrollmentTokenExpiresAt, e.CanAdminister);

    private static RegistryCredentialResponse ToResponse(RegistryCredentialSummary c) =>
        new(c.Id.Value, c.Server, c.Username, c.CreatedAt, c.UpdatedAt);

    /// <summary>The agent is offline (503), did not answer (504) or reported an error (502).</summary>
    private static RouteHandlerBuilder WithAgentProblems(this RouteHandlerBuilder builder) =>
        builder
            .ProducesProblem(StatusCodes.Status502BadGateway)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable)
            .ProducesProblem(StatusCodes.Status504GatewayTimeout);
}
