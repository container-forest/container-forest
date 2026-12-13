using ContainerForest.Aggregator.Api.Contracts;
using ContainerForest.Aggregator.Application.Deployments;
using ContainerForest.Aggregator.Application.Stacks;
using ContainerForest.Aggregator.Domain.Common;
using ContainerForest.Aggregator.Domain.Stacks;

namespace ContainerForest.Aggregator.Api.Endpoints;

/// <summary>The stack's Compose tab, see StackFileContracts.</summary>
internal static class StackFileEndpoints
{
    public static IEndpointRouteBuilder MapStackFileEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/stacks/{id:guid}/files")
            .WithTags("Stacks")
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict);

        group.MapGet("/", async (Guid id, string? commit, StackFilesService service, CancellationToken ct) =>
                ToResponse(await service.ListAsync(StackId.From(id), Commit(commit), ct)))
            .WithName("ListStackFiles");

        group.MapGet("/content", async (Guid id, string path, string? commit, StackFilesService service, CancellationToken ct) =>
                {
                    var content = await service.ReadAsync(StackId.From(id), path, Commit(commit), ct);
                    return new StackFileContentResponse(ToResponse(content.File), content.Commit.Value, content.Text, ToResponse(content.LastCommit));
                })
            .WithName("GetStackFileContent");

        group.MapGet("/changes", async (Guid id, StackFilesService service, CancellationToken ct) =>
                {
                    var changes = await service.ChangesAsync(StackId.From(id), ct);
                    return new StackChangesResponse(
                        changes.From?.Value,
                        changes.To.Value,
                        changes.Commits.Select(c => ToResponse(c)!).ToList(),
                        changes.MoreCommits,
                        changes.Files.Select(ToResponse).ToList(),
                        changes.Effects.Select(e => new StackChangeEffectResponse(e.Service, e.Kind, e.Reason, e.File)).ToList(),
                        changes.NewVolumes,
                        changes.EffectsPartial);
                })
            .WithName("GetStackFileChanges");

        group.MapGet("/drift", async (Guid id, StackFilesService service, CancellationToken ct) =>
                {
                    var drift = await service.DriftAsync(StackId.From(id), ct);
                    return new StackDriftResponse(
                        drift.Commit?.Value, drift.Checked, drift.Unavailable, drift.Detail, drift.FilesChecked,
                        drift.Files.Select(f => new StackDriftFileResponse(f.Path, f.State)).ToList());
                })
            .WithName("GetStackFileDrift");

        group.MapPut("/", async (Guid id, EditStackFilesRequest request, StackFileEditService service, HttpContext http, CancellationToken ct) =>
                {
                    http.Response.Headers.CacheControl = "no-store";
                    var result = await service.EditAsync(
                        StackId.From(id),
                        new FileEditRequest(
                            CommitSha.Parse(request.BaseCommit),
                            request.Files.Select(f => new FileEdit(f.Path, f.Content)).ToList(),
                            request.Message,
                            request.DryRun,
                            request.Confirmation),
                        ct);
                    return new StackFilesEditResponse(
                        result.Committed,
                        result.Head.Value,
                        result.Commit?.Value,
                        result.DeploymentId?.Value,
                        result.DeploymentNumber,
                        result.Files.Select(ToResponse).ToList(),
                        result.Effects.Select(e => new StackChangeEffectResponse(e.Service, e.Kind, e.Reason, e.File)).ToList(),
                        result.NewVolumes,
                        result.EffectsPartial);
                })
            .WithName("EditStackFiles")
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable);

        return app;
    }

    private static CommitSha? Commit(string? commit) => commit is null ? null : CommitSha.Parse(commit);

    private static StackFileTreeResponse ToResponse(StackFileTree tree) => new(
        tree.Commit.Value,
        tree.Subject,
        tree.Head.Value,
        tree.DeployedCommit?.Value,
        tree.CommitsAhead,
        tree.MoreAhead,
        tree.Directory,
        tree.ComposeFile,
        tree.Files.Select(ToResponse).ToList(),
        tree.Skipped,
        tree.Compose is { } compose
            ? new StackComposeResponse(
                compose.Services.Select(s => new StackServiceResponse(
                    s.Name, s.Line, s.Image, s.ImageLine, s.Restart, s.HasHealthcheck, s.Ports, s.Networks,
                    s.Hosts.Select(h => new StackHostResponse(h.Host, h.Line)).ToList())).ToList(),
                compose.Mounts.Select(m => new StackMountResponse(
                    m.Service, m.Type, m.Source, m.Target, m.ReadOnly, m.Kind, m.RepositoryPath, m.IsDirectory, m.Files, m.Line)).ToList(),
                compose.Volumes,
                compose.Networks.Select(n => new StackNetworkResponse(n.Name, n.External)).ToList(),
                compose.Merged)
            : null,
        tree.Editing is { } editing
            ? new StackFileEditingResponse(editing.CanEdit, editing.Unavailable, editing.NeedsConfirmation)
            : new StackFileEditingResponse(false, null, false));

    private static StackFileChangeResponse ToResponse(StackFileChange f) => new(f.Path, f.RepositoryPath, f.Change, f.Kind, f.Before, f.After);

    private static StackFileResponse ToResponse(StackFileEntry file) =>
        new(file.Path, file.RepositoryPath, file.Size, file.Kind, file.IsExecutable);

    private static FileCommitResponse? ToResponse(FileCommit? commit) =>
        commit is null ? null : new FileCommitResponse(commit.Commit.Value, commit.AuthorName, commit.When, commit.Subject);
}
