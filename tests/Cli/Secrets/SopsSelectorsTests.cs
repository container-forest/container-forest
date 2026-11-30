using System.Text;
using ContainerForest.Cli.Commands;
using ContainerForest.Cli.Secrets;

namespace ContainerForest.Cli.Tests.Secrets;

public class SopsSelectorsTests
{
    private const string Recipient = "age1z7uynrq708jrpy2msm4e47l0l0ylls5sdkcqlgsy9y0c96u3wd5su6q7xm";

    // The metadata sops 3.13 writes for a rule with encrypted_regex '^(pass|tok)'"\\x' and mac_only_encrypted.
    [Theory]
    [InlineData("a.yaml", $"db:\n    password: ENC[x]\nsops:\n    age:\n        - recipient: {Recipient}\n          enc: |\n            -----BEGIN AGE ENCRYPTED FILE-----\n    encrypted_regex: ^(pass|tok)'\"\\\\x\n    mac_only_encrypted: true\n    version: 3.13.3\n")]
    [InlineData("a.json", $"{{\"password\": \"ENC[x]\", \"sops\": {{\"age\": [{{\"recipient\": \"{Recipient}\"}}], \"encrypted_regex\": \"^(pass|tok)'\\\"\\\\\\\\x\", \"mac_only_encrypted\": true}}}}")]
    [InlineData("a.env", $"PASSWORD=ENC[x]\nsops_age__list_0__map_recipient={Recipient}\nsops_encrypted_regex=^(pass|tok)'\"\\\\x\nsops_mac_only_encrypted=true\nsops_version=3.13.3\n")]
    [InlineData("a.ini", $"[db]\npassword = ENC[x]\n\n[sops]\nage__list_0__map_recipient = {Recipient}\nencrypted_regex            = ^(pass|tok)'\"\\\\x\nmac_only_encrypted         = true\nversion                    = 3.13.3\n")]
    public void Selectors_and_recipients_are_read_from_each_format(string path, string content)
    {
        var bytes = Encoding.UTF8.GetBytes(content);

        var selectors = SopsMetadata.Selectors(path, bytes);

        Assert.Equal("^(pass|tok)'\"\\\\x", Assert.Single(selectors.Values).Value);
        Assert.True(selectors.MacOnlyEncrypted);
        Assert.Equal([Recipient], SopsFiles.MetadataRecipients(bytes));
    }

    [Fact]
    public void A_file_without_selectors_is_encrypted_whole()
    {
        // What sops 3.13 writes without a selector.
        var selectors = SopsMetadata.Selectors("a.env", "A=ENC[x]\nsops_unencrypted_suffix=_unencrypted\nsops_version=3.13.3\n"u8.ToArray());

        Assert.True(selectors.SameAs(SopsSelectors.All));
        Assert.False(selectors.IsPartial);
    }

    [Fact]
    public void A_selector_change_replaces_the_selector_and_keeps_mac_only()
    {
        var current = new SopsSelectors(new Dictionary<string, string> { ["encrypted_regex"] = "^a$" }, true);

        Assert.Equal("unencrypted_suffix _plain, mac only", new SelectorChange("unencrypted_suffix", "_plain", false, false).ApplyTo(current).Describe());
        Assert.Equal("all", new SelectorChange(null, null, false, true).ApplyTo(current).Describe());
        Assert.True(new SelectorChange(null, null, true, false).ApplyTo(current).SameAs(current));
    }

    [Theory]
    [InlineData("git@gitea.example:org/app.git")]
    [InlineData("ssh://git@Gitea.Example:2226/org/app")]
    [InlineData("https://gitea.example/org/app.git")]
    [InlineData("https://gitea.example/org/app/")]
    public void Urls_of_one_repository_are_the_same(string url) => Assert.Equal("gitea.example/org/app", RepositoryUrls.Normalize(url));

    [Fact]
    public void Urls_of_other_repositories_differ()
    {
        Assert.NotEqual(RepositoryUrls.Normalize("https://gitea.example/org/app"), RepositoryUrls.Normalize("https://gitea.example/org/app2"));
        Assert.NotEqual(RepositoryUrls.Normalize("https://gitea.example/org/app"), RepositoryUrls.Normalize("https://github.com/org/app"));
    }
}
