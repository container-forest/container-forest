using ContainerForest.Aggregator.Api.Contracts;
using ContainerForest.Aggregator.Application.SystemUpdates;
using ContainerForest.Aggregator.Domain.Common;
using ContainerForest.Aggregator.Domain.SystemUpdates;
using Microsoft.AspNetCore.Http.HttpResults;

namespace ContainerForest.Aggregator.Api.Endpoints;

/// <summary>The self-update wizard (see SystemUpdateContracts).</summary>
internal static class SystemUpdateEndpoints
{
    public static IEndpointRouteBuilder MapSystemUpdateEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/system/update")
            .WithTags("SystemUpdate")
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden);

        group.MapGet("", async (SystemUpdateService service, CancellationToken ct) =>
            {
                var overview = await service.GetOverviewAsync(ct);
                return new SystemUpdateOverviewResponse(
                    InfoEndpoints.Version,
                    InfoEndpoints.Revision,
                    overview.Hosts.Select(ToResponse).ToList(),
                    overview.Run is null ? null : ToResponse(overview.Run),
                    overview.BackupDirectory);
            })
            .WithName("GetSystemUpdate");

        group.MapGet("/releases", async (SystemUpdateService service, CancellationToken ct) =>
            {
                var list = await service.GetReleasesAsync(InfoEndpoints.Revision, ct);
                return new SystemReleasesResponse(
                    list.Main is { } main ? new MainBuildResponse(main.Commit, main.CommittedAt, main.Subject) : null,
                    list.Releases.Select(r => new ReleaseResponse(r.Version, r.Name, r.PublishedAt, r.Prerelease, r.Notes, r.Url)).ToList(),
                    list.MainChanges.Select(c => new CommitSummaryResponse(c.Commit, c.Subject)).ToList(),
                    list.MainChangesTotal,
                    list.Problem);
            })
            .WithName("GetSystemReleases");

        group.MapGet("/run", async Task<Results<Ok<UpdateRunResponse>, NotFound>> (SystemUpdateService service, CancellationToken ct) =>
                await service.GetRunAsync(ct) is { } run ? TypedResults.Ok(ToResponse(run)) : TypedResults.NotFound())
            .WithName("GetUpdateRun");

        group.MapPost("/runs", async (StartUpdateRunRequest request, SystemUpdateService service, CancellationToken ct) =>
                ToResponse(await service.StartAsync(
                    new SystemUpdateStart(request.Channel, request.Tag.Trim(), request.Label, request.Components, request.ContainerIds), ct)))
            .WithName("StartUpdateRun")
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status409Conflict);

        group.MapPost("/runs/{id:guid}/step", async (Guid id, StartUpdateStepRequest? request, SystemUpdateService service, CancellationToken ct) =>
                ToResponse(await service.StartStepAsync(UpdateRunId.From(id), request?.UploadBackup ?? false, ct)))
            .WithName("StartUpdateStep")
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict);

        group.MapPost("/runs/{id:guid}/advance", async (Guid id, SystemUpdateService service, CancellationToken ct) =>
                ToResponse(await service.AdvanceAsync(UpdateRunId.From(id), ct)))
            .WithName("AdvanceUpdateRun")
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict);

        group.MapPost("/runs/{id:guid}/items/{sequence:int}/skip", async (Guid id, int sequence, SystemUpdateService service, CancellationToken ct) =>
                ToResponse(await service.SkipItemAsync(UpdateRunId.From(id), sequence, ct)))
            .WithName("SkipUpdateRunItem")
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict);

        group.MapPost("/runs/{id:guid}/cancel", async (Guid id, SystemUpdateService service, CancellationToken ct) =>
                ToResponse(await service.CancelAsync(UpdateRunId.From(id), ct)))
            .WithName("CancelUpdateRun")
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict);

        group.MapPost("/runs/{id:guid}/complete", async (Guid id, CompleteUpdateRunRequest request, SystemUpdateService service, CancellationToken ct) =>
                ToResponse(await service.CompleteAsync(UpdateRunId.From(id), request.DeleteBackup, ct)))
            .WithName("CompleteUpdateRun")
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict);

        group.MapPost("/runs/{id:guid}/delete-backup", async (Guid id, SystemUpdateService service, CancellationToken ct) =>
                ToResponse(await service.DeleteBackupAsync(UpdateRunId.From(id), ct)))
            .WithName("DeleteUpdateRunBackup")
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict);

        return app;
    }

    private static SystemHostResponse ToResponse(SystemHost host) => new(
        host.Id.Value,
        host.Name,
        host.Online,
        host.AgentVersion,
        host.Problem,
        host.Components.Select(c => new SystemComponentResponse(
            c.Component, c.ContainerId, c.ContainerName, c.Project, c.Service, c.Image, c.Track, c.Revision, c.Version, c.FromLabel,
            c.Running, c.DataHostPath)).ToList());

    private static UpdateRunResponse ToResponse(UpdateRun run) => new(
        run.Id.Value,
        run.StartedByName,
        run.CreatedAt,
        run.FinishedAt,
        run.Channel,
        run.TargetTag,
        run.TargetLabel,
        run.Status,
        run.Step,
        run.StepState,
        run.StepStartedAt,
        run.StepMessage,
        run.BackupPath,
        run.BackupHostPath,
        run.BackupSizeBytes,
        run.UploadBackup,
        run.BackupObjectKey,
        run.BackupDeleted,
        run.Items.Select(i => new UpdateRunItemResponse(
            i.Sequence, i.Component, i.EnvironmentId.Value, i.EnvironmentName, i.ContainerId, i.ContainerName, i.Image, i.FromLabel,
            i.State, i.Message, i.Log, i.ChangedAt)).ToList());
}
