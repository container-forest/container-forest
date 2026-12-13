using ContainerForest.Aggregator.Api.Contracts;
using ContainerForest.Aggregator.Application.Deployments;
using ContainerForest.Aggregator.Application.Secrets;
using ContainerForest.Aggregator.Domain.Common;
using ContainerForest.Aggregator.Domain.Stacks;

namespace ContainerForest.Aggregator.Api.Endpoints;

/// <summary>A stack's SOPS files in the panel (ADR-0020), see SecretContracts.</summary>
internal static class SecretEndpoints
{
    public static IEndpointRouteBuilder MapSecretEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/stacks/{id:guid}/secrets")
            .WithTags("Secrets")
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict);

        group.MapGet("/", async (Guid id, string? commit, StackSecretsService service, CancellationToken ct) =>
                ToResponse(await service.ListAsync(StackId.From(id), commit is null ? null : CommitSha.Parse(commit), ct)))
            .WithName("ListStackSecrets");

        group.MapGet("/history", async (Guid id, string path, int? limit, StackSecretsService service, CancellationToken ct) =>
                (await service.HistoryAsync(StackId.From(id), StackFilePath.Parse(path), limit ?? 50, ct)).Select(ToResponse).ToList())
            .WithName("ListStackSecretHistory");

        group.MapPost("/reveal", async (Guid id, RevealSecretRequest request, StackSecretsService service, HttpContext http, CancellationToken ct) =>
                {
                    NoStore(http);
                    var revealed = await service.RevealAsync(
                        StackId.From(id),
                        StackFilePath.Parse(request.Path),
                        request.Commit is null ? null : CommitSha.Parse(request.Commit),
                        request.IgnoreMac,
                        request.Confirmation,
                        ct);
                    return new RevealedSecretResponse(
                        revealed.Path.Value,
                        revealed.Commit.Value,
                        revealed.Content,
                        revealed.EncryptedValues.Select(v => new SecretValueRangeResponse(v.Path, v.Start, v.Length)).ToList(),
                        revealed.Unverified);
                })
            .WithName("RevealStackSecret")
            .RequireRateLimiting(SopsEndpoints.Policy)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity)
            .ProducesProblem(StatusCodes.Status429TooManyRequests);

        group.MapPut("/", async (Guid id, EditSecretRequest request, StackSecretsService service, HttpContext http, CancellationToken ct) =>
                {
                    NoStore(http);
                    var result = await service.EditAsync(
                        StackId.From(id),
                        new SecretEditRequest(
                            StackFilePath.Parse(request.Path),
                            CommitSha.Parse(request.BaseCommit),
                            request.Content,
                            request.Message,
                            request.AllowPlainValues,
                            request.IgnoreMac,
                            request.DryRun,
                            request.Confirmation),
                        ct);
                    return new SecretEditResponse(
                        result.Committed,
                        result.Commit?.Value,
                        result.DeploymentId?.Value,
                        result.RecipientsBefore,
                        result.RecipientsAfter,
                        result.BecomingPlain,
                        result.NewPlain,
                        result.EncryptedValues.Select(v => new SecretValueRangeResponse(v.Path, v.Start, v.Length)).ToList(),
                        result.DeploymentNumber);
                })
            .WithName("EditStackSecret")
            .RequireRateLimiting(SopsEndpoints.Policy)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity)
            .ProducesProblem(StatusCodes.Status429TooManyRequests)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable);

        return app;
    }

    private static void NoStore(HttpContext http) => http.Response.Headers.CacheControl = "no-store";

    private static StackSecretListResponse ToResponse(StackSecretList list) => new(
        list.Commit.Value,
        list.Head.Value,
        list.DeployedCommit?.Value,
        list.Files.Select(f => new StackSecretFileResponse(
            f.Path.Value,
            f.Format,
            f.Recipients.Select(r => new SecretRecipientResponse(r.Recipient, r.Kind, r.Name)).ToList(),
            f.Decryptable,
            f.PartiallyEncrypted,
            f.Selectors,
            f.MacOnlyEncrypted,
            f.LastCommit is null ? null : ToResponse(f.LastCommit))).ToList(),
        list.CanReveal,
        list.CanEdit,
        list.EditUnavailable);

    private static FileCommitResponse ToResponse(FileCommit commit) =>
        new(commit.Commit.Value, commit.AuthorName, commit.When, commit.Subject);
}
