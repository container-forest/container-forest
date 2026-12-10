using System.Text;
using ContainerForest.Aggregator.Application.Images;
using ContainerForest.Aggregator.Domain.Access;
using ContainerForest.Aggregator.Domain.Stacks;
using ContainerForest.Aggregator.Infrastructure.Deployments;
using ContainerForest.Aggregator.Infrastructure.Images;
using LibGit2Sharp;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace ContainerForest.Aggregator.Infrastructure.Tests.Images;

/// <summary>Update commits in the aggregator's bare clone, signed with the real ssh-keygen and pushed to a local bare repository.</summary>
public sealed class GitWriterTests : IDisposable
{
    private static readonly BranchName Main = BranchName.Parse("main");

    private const string Compose = "# the bot\nservices:\n  bot:\n    image: app:a1 # pinned\n";

    private readonly string root = Path.Combine(Path.GetTempPath(), $"cf-gitw-{Guid.NewGuid():N}");
    private readonly string origin;
    private readonly string work;
    private readonly LibGit2SharpGitSource source;

    public GitWriterTests()
    {
        origin = Path.Combine(root, "origin.git");
        work = Path.Combine(root, "work");
        Repository.Init(origin, isBare: true);
        Repository.Init(work);
        using (var repository = new Repository(work))
        {
            repository.Network.Remotes.Add("origin", origin);
        }

        source = new LibGit2SharpGitSource(
            Options.Create(new GitOptions { CacheDirectory = Path.Combine(root, "cache") }),
            new GitHostGuard(),
            NullLogger<LibGit2SharpGitSource>.Instance);
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public void Dispose()
    {
        foreach (var file in new DirectoryInfo(root).EnumerateFiles("*", SearchOption.AllDirectories))
        {
            file.Attributes = FileAttributes.Normal;
        }

        Directory.Delete(root, recursive: true);
    }

    [Fact]
    public async Task Signed_update_commit_changes_one_file_and_is_pushed()
    {
        Deployments.SshKeygen.Require();
        Push(new() { ["deploy/compose.yaml"] = Compose, ["deploy/app.env"] = "A=1\n" });
        var head = await source.FetchAsync("repo", origin, null, Main, Ct);
        var key = await new SshKeygenKeyGenerator(Options.Create(new SignatureOptions())).GenerateAsync("container-forest", Ct);
        var signer = new SshKeygenCommitSigner(Options.Create(new SignatureOptions()));
        var updated = Compose.Replace("app:a1", "app:b2", StringComparison.Ordinal);

        var commit = await source.CreateCommitAsync(
            "repo",
            new GitFileCommit(head, "deploy/compose.yaml", Encoding.UTF8.GetBytes(updated), "deploy: app:b2 (policy)\n", "container-forest", "forest@example.com", DateTimeOffset.UtcNow),
            data => signer.SignAsync(key.PrivateKey, data, Ct),
            Ct);
        await source.PushAsync("repo", null, commit, Main, Ct);

        using (var bare = new Repository(origin))
        {
            Assert.Equal(commit.Value, bare.Branches["main"].Tip.Sha);
            Assert.Equal(head.Value, Assert.Single(bare.Branches["main"].Tip.Parents).Sha);
            Assert.Equal(updated, ((Blob)bare.Branches["main"].Tip["deploy/compose.yaml"].Target).GetContentText());
            Assert.Equal("A=1\n", ((Blob)bare.Branches["main"].Tip["deploy/app.env"].Target).GetContentText());
        }

        var diff = await source.DiffAsync("repo", commit, "deploy/compose.yaml", Ct);
        Assert.NotNull(diff);
        Assert.Equal(head, diff.Parent);
        Assert.Equal(["deploy/compose.yaml"], diff.ChangedPaths);
        Assert.Equal(Compose, Encoding.UTF8.GetString(diff.Before!));
        Assert.Equal(updated, Encoding.UTF8.GetString(diff.After!));
        Assert.False(diff.ModeChanged);

        var data = await source.ReadSignatureAsync("repo", commit, Ct);
        Assert.NotNull(data);
        Assert.True(SshSignature.TryParse(data.Signature, out var signature));
        var publicKey = SshPublicKey.Parse(key.PublicKey);
        Assert.Equal(publicKey.Fingerprint, signature.PublicKey.Fingerprint);
        var verifier = new SshKeygenSignatureVerifier(Options.Create(new SignatureOptions()), NullLogger<SshKeygenSignatureVerifier>.Instance);
        Assert.True(await verifier.VerifyAsync(publicKey, signature, data.SignedData, Ct));
    }

    [Fact]
    public async Task Push_after_the_branch_moved_is_refused_as_such()
    {
        Push(new() { ["compose.yaml"] = Compose });
        var head = await source.FetchAsync("repo", origin, null, Main, Ct);
        Push(new() { ["compose.yaml"] = Compose + "# someone else\n" });

        var commit = await source.CreateCommitAsync(
            "repo",
            new GitFileCommit(head, "compose.yaml", Encoding.UTF8.GetBytes("services: {}\n"), "deploy\n", "forest", "forest@example.com", DateTimeOffset.UtcNow),
            _ => Task.FromResult(""),
            Ct);

        await Assert.ThrowsAsync<GitPushRejectedException>(() => source.PushAsync("repo", null, commit, Main, Ct));
        using var bare = new Repository(origin);
        Assert.Contains("someone else", ((Blob)bare.Branches["main"].Tip["compose.yaml"].Target).GetContentText(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Diff_lists_every_changed_path()
    {
        Push(new() { ["compose.yaml"] = Compose });
        Push(new() { ["compose.yaml"] = Compose.Replace("a1", "b2", StringComparison.Ordinal), ["extra.sh"] = "rm -rf /\n" });
        var head = await source.FetchAsync("repo", origin, null, Main, Ct);

        var diff = await source.DiffAsync("repo", head, "compose.yaml", Ct);

        Assert.Equal(["compose.yaml", "extra.sh"], diff!.ChangedPaths.Order());
    }

    /// <summary>Commits the files in the work tree and pushes main to the origin.</summary>
    [Fact]
    public async Task Secret_edit_has_the_person_as_author_and_its_file_history_and_blob_are_git_s()
    {
        Push(new() { ["l1/app.env"] = "A=1\n", ["l1/compose.yaml"] = Compose });
        Push(new() { ["l1/compose.yaml"] = Compose + "# unrelated\n" });
        var head = await source.FetchAsync("repo", origin, null, Main, Ct);
        var content = "TOKEN=ENC[x]\nsops_version=3.13.3\n"u8.ToArray();

        var commit = await source.CreateCommitAsync(
            "repo",
            new GitFileCommit(head, "l1/app.env", content, "secrets: edit l1/app.env\n", "alice", "alice@forest", DateTimeOffset.UtcNow,
                "container-forest", "forest@example.com"),
            _ => Task.FromResult(""),
            Ct);
        await source.PushAsync("repo", null, commit, Main, Ct);

        using (var bare = new Repository(origin))
        {
            var tip = bare.Branches["main"].Tip;
            Assert.Equal(("alice", "container-forest"), (tip.Author.Name, tip.Committer.Name));
            Assert.Equal(tip["l1/app.env"].Target.Sha, Application.Deployments.GitObjects.BlobSha(content));
        }

        Assert.Equal(content, await source.ReadFileAsync("repo", commit, "l1/app.env", 1024, Ct));
        Assert.Null(await source.ReadFileAsync("repo", commit, "l1/missing.env", 1024, Ct));
        await Assert.ThrowsAsync<Application.Deployments.DeploymentFailedException>(() => source.ReadFileAsync("repo", commit, "l1/app.env", 4, Ct));
        var history = await source.HistoryAsync("repo", commit, "l1/app.env", 10, Ct);
        Assert.Equal(["secrets: edit l1/app.env", "change"], history.Select(h => h.Subject));
        Assert.Equal(commit, history[0].Commit);
    }

    [Fact]
    public async Task Reencryption_commit_replaces_several_files_and_the_range_reads_back()
    {
        Push(new() { [".sops.yaml"] = "creation_rules: []\n", ["r2/app.env"] = "A=1\n", ["l1/app.env"] = "B=1\n", ["l1/big.bin"] = new string('x', 2048) });
        var head = await source.FetchAsync("repo", origin, null, Main, Ct);

        var commit = await source.CreateCommitAsync(
            "repo",
            new GitFileCommit(
                head, "r2/app.env", Encoding.UTF8.GetBytes("A=2\n"), "secrets: re-encrypt\n\nForest-Reencrypt: true\n", "forest", "forest@example.com",
                DateTimeOffset.UtcNow, OtherFiles: [new GitFileChange(".sops.yaml", Encoding.UTF8.GetBytes("creation_rules: [] # new\n"))]),
            _ => Task.FromResult(""),
            Ct);
        await source.PushAsync("repo", null, commit, Main, Ct);

        var files = await source.ReadFilesAsync("repo", head, 1024, Ct);
        var changed = await source.ChangedPathsAsync("repo", head, commit, Ct);
        var messages = await source.MessagesSinceAsync("repo", commit, head, 10, Ct);

        Assert.Equal([".sops.yaml", "l1/app.env", "r2/app.env"], files.Select(f => f.Path).Order(StringComparer.Ordinal));
        Assert.Equal([new Application.Deployments.ChangedPath(".sops.yaml", false), new Application.Deployments.ChangedPath("r2/app.env", false)], changed.OrderBy(c => c.Path, StringComparer.Ordinal));
        Assert.Contains("Forest-Reencrypt: true", Assert.Single(messages!), StringComparison.Ordinal);
        Assert.Empty((await source.MessagesSinceAsync("repo", head, head, 10, Ct))!);
    }

    [Fact]
    public async Task File_edit_commit_changes_creates_and_deletes_files_and_the_diff_says_so()
    {
        Push(new() { ["l1/compose.yaml"] = Compose, ["l1/config/old.conf"] = "old\n", ["l1/site.conf"] = "a\n" });
        var head = await source.FetchAsync("repo", origin, null, Main, Ct);

        var commit = await source.CreateCommitAsync(
            "repo",
            GitFileCommit.Of(
                head,
                [
                    new GitFileChange("l1/site.conf", Encoding.UTF8.GetBytes("b\n")),
                    new GitFileChange("l1/new/extra.conf", Encoding.UTF8.GetBytes("x\n"), MayCreate: true),
                    new GitFileChange("l1/config/old.conf", null),
                ],
                "files: edit 3 files\n", "alice", "alice@example.com", DateTimeOffset.UtcNow, "container-forest", "forest@example.com"),
            _ => Task.FromResult(""),
            Ct);
        await source.PushAsync("repo", null, commit, Main, Ct);

        using (var bare = new Repository(origin))
        {
            var tip = bare.Branches["main"].Tip;
            Assert.Equal("b\n", ((Blob)tip["l1/site.conf"].Target).GetContentText());
            Assert.Equal(Mode.NonExecutableFile, tip["l1/new/extra.conf"].Mode);
            Assert.Null(tip["l1/config/old.conf"]);
            Assert.Null(tip["l1/config"]);
            Assert.Equal(("alice", "container-forest"), (tip.Author.Name, tip.Committer.Name));
        }

        var created = await source.DiffAsync("repo", commit, "l1/new/extra.conf", Ct);
        var deleted = await source.DiffAsync("repo", commit, "l1/config/old.conf", Ct);
        Assert.Equal(["l1/config/old.conf", "l1/new/extra.conf", "l1/site.conf"], created!.ChangedPaths.Order(StringComparer.Ordinal));
        Assert.Equal((null, true, true), (created.Before, created.AfterExists, created.AfterIsRegular));
        Assert.Equal((false, null), (deleted!.AfterExists, deleted.After));
    }

    [Theory]
    [InlineData("l1/site.conf/inner", true)]
    [InlineData("l1/missing.conf", false)]
    public async Task File_edit_cannot_create_under_a_file_or_change_a_missing_one(string path, bool mayCreate)
    {
        Push(new() { ["l1/site.conf"] = "a\n" });
        var head = await source.FetchAsync("repo", origin, null, Main, Ct);

        await Assert.ThrowsAnyAsync<Exception>(() => source.CreateCommitAsync(
            "repo",
            GitFileCommit.Of(head, [new GitFileChange(path, "x\n"u8.ToArray(), mayCreate)], "edit\n", "alice", "a@example.com", DateTimeOffset.UtcNow, null, null),
            _ => Task.FromResult(""),
            Ct));
    }

    private void Push(Dictionary<string, string> files)
    {
        using var repository = new Repository(work);
        foreach (var (path, content) in files)
        {
            var full = Path.Combine(work, path);
            Directory.CreateDirectory(Path.GetDirectoryName(full)!);
            File.WriteAllText(full, content);
        }

        Commands.Stage(repository, "*");
        var who = new Signature("alice", "alice@example.com", DateTimeOffset.UtcNow);
        var commit = repository.Commit("change", who, who);
        var main = repository.Branches["main"] ?? repository.Branches.Add("main", commit);
        repository.Refs.UpdateTarget(main.Reference, commit.Id, logMessage: null);
        repository.Network.Push(repository.Network.Remotes["origin"], "refs/heads/main:refs/heads/main");
    }
}
