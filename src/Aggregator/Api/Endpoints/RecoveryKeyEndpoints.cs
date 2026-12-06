using ContainerForest.Aggregator.Api.Contracts;
using ContainerForest.Aggregator.Application.Secrets;
using ContainerForest.Aggregator.Domain.Common;

namespace ContainerForest.Aggregator.Api.Endpoints;

/// <summary>Recovery keys and re-encrypting repositories (ADR-0024), see RecoveryKeyContracts.</summary>
internal static class RecoveryKeyEndpoints
{
    public static IEndpointRouteBuilder MapRecoveryKeyEndpoints(this IEndpointRouteBuilder app)
    {
        var keys = app.MapGroup("/api/recovery-keys")
            .WithTags("Recovery keys")
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict);

        keys.MapGet("/", async (RecoveryKeyService service, CancellationToken ct) =>
                (await service.ListAsync(ct)).Select(ToResponse).ToList())
            .WithName("ListRecoveryKeys");

        keys.MapPost("/", async (RegisterRecoveryKeyRequest request, RecoveryKeyService service, CancellationToken ct) =>
                {
                    var key = await service.RegisterAsync(
                        new RecoveryKeyRegistration(
                            request.Name,
                            request.Recipient,
                            request.EnvironmentId is { } id ? EnvironmentId.From(id) : null,
                            request.Description,
                            request.Confirmation),
                        ct);
                    return TypedResults.Created($"/api/recovery-keys/{key.Id}", ToResponse(key));
                })
            .WithName("RegisterRecoveryKey");

        keys.MapPost("/{id:guid}/remove", async (Guid id, RemoveRecoveryKeyRequest request, RecoveryKeyService service, CancellationToken ct) =>
                {
                    await service.RemoveAsync(RecoveryKeyId.From(id), request.Confirmation, ct);
                    return TypedResults.NoContent();
                })
            .WithName("RemoveRecoveryKey");

        app.MapPost("/api/reencryptions", async (ReencryptionRequestBody request, ReencryptionService service, CancellationToken ct) =>
                ToResponse(await service.RunAsync(
                    new ReencryptionRequest(
                        request.RepositoryId is { } repository ? RepositoryId.From(repository) : null,
                        request.EnvironmentId is { } environment ? EnvironmentId.From(environment) : null,
                        request.DropUnregistered,
                        request.DryRun,
                        request.ExpectedHeads),
                    ct)))
            .WithName("ReencryptRepositories")
            .WithTags("Recovery keys")
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound);

        return app;
    }

    private static RecoveryKeyResponse ToResponse(RecoveryKeySummary key) => new(
        key.Id.Value, key.Name, key.Recipient, key.EnvironmentId?.Value, key.EnvironmentName, key.Description, key.CreatedBy, key.CreatedAt,
        key.RemovedBy, key.RemovedAt, key.CanRemove);

    private static ReencryptionResponse ToResponse(ReencryptionResult result) => new(
        result.DryRun,
        result.Branches.Select(b => new ReencryptionBranchResponse(
            b.Key,
            b.RepositoryId.Value,
            b.Repository,
            b.Branch,
            b.Head?.Value,
            b.Status,
            b.Reason,
            b.Rules.Select(r => new ReencryptionRuleChangeResponse(r.Rule, r.PathRegex, r.Added, r.Removed)).ToList(),
            b.Files.Select(f => new ReencryptionFileChangeResponse(f.Path, f.NewDataKey, f.Added, f.Removed)).ToList(),
            b.LeftOut.Select(l => new ReencryptionLeftOutResponse(l.Path, l.Reason)).ToList(),
            b.Unregistered,
            b.Commit?.Value,
            b.HeadMoved)).ToList(),
        result.RemovedKeys);
}
