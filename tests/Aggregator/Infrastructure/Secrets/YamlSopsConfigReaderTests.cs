using ContainerForest.Aggregator.Application.Secrets;
using ContainerForest.Aggregator.Domain.Stacks;
using ContainerForest.Aggregator.Infrastructure.Secrets;

namespace ContainerForest.Aggregator.Infrastructure.Tests.Secrets;

public sealed class YamlSopsConfigReaderTests
{
    private const string Prod = "age1dhw2uyj0rk688e62zmaz2xfaf2jn46ckkdey5ut7d8avperufqwq83nxng";
    private const string Staging = "age1qyqszqgpqyqszqgpqyqszqgpqyqszqgpqyqszqgpqyqszqgpqyqs3290gq";
    private const string Recovery = "age1lggyhqrw2nlhcxprm67z43rta597azn8gknawjehu9d9dl0jq3yqqvfafg";

    private static readonly string Config = $"""
        creation_rules:
          - path_regex: ^secrets/prod/
            age: {Prod},{Recovery}
            encrypted_regex: ^(data|stringData)$
          - path_regex: ^secrets/staging/
            age:
              - {Staging}
              - {Recovery}
          - age: {Recovery}
        """;

    private readonly YamlSopsConfigReader reader = new();

    [Theory]
    [InlineData("secrets/prod/db.yaml", new[] { Prod, Recovery })]
    [InlineData("secrets/staging/.env", new[] { Staging, Recovery })]
    [InlineData("apps/web/.env", new[] { Recovery })]
    public void First_matching_rule_applies(string path, string[] recipients) =>
        Assert.Equal(recipients, reader.RuleFor(Config, StackFilePath.Parse(path)).AgeRecipients);

    [Fact]
    public void Keeps_what_to_encrypt() =>
        Assert.Equal("^(data|stringData)$", reader.RuleFor(Config, StackFilePath.Parse("secrets/prod/a.yaml")).EncryptedRegex);

    [Theory]
    [InlineData("creation_rules:\n  - path_regex: ^prod/\n    age: " + Prod + "\n", "No creation rule")]
    [InlineData("creation_rules:\n  - kms: arn:aws:kms:eu-west-1:1:key/x\n", "uses 'kms'")]
    [InlineData("creation_rules:\n  - hc_vault_transit_uri: http://169.254.169.254/\n    age: " + Prod + "\n", "uses 'hc_vault_transit_uri'")]
    [InlineData("creation_rules:\n  - age: ssh-ed25519 AAAA\n", "not an age recipient")]
    [InlineData("creation_rules:\n  - path_regex: (a)\\1\n    age: " + Prod + "\n", "not supported")]
    [InlineData("stores: {}\n", "no creation_rules")]
    [InlineData("creation_rules: [\n", "not valid YAML")]
    public void Unusable_config_is_explained(string config, string reason)
    {
        var error = Assert.Throws<SopsConfigException>(() => reader.RuleFor(config, StackFilePath.Parse("apps/.env")));

        Assert.Contains(reason, error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Empty_values_of_other_key_types_are_ignored() =>
        Assert.Equal([Prod], reader.RuleFor($"creation_rules:\n  - pgp: ''\n    age: {Prod}\n", StackFilePath.Parse("a.env")).AgeRecipients);

    [Fact]
    public void Reads_the_rules_in_order()
    {
        var rules = reader.ReadRules(Config);

        Assert.Equal([0, 1, 2], rules.Select(r => r.Index));
        Assert.Equal("^secrets/prod/", rules[0].PathRegex);
        Assert.Equal([Prod, Recovery], rules[0].AgeRecipients);
        Assert.Null(rules[2].PathRegex);
        Assert.False(rules[0].HasOtherKeys);
        Assert.True(reader.ReadRules("creation_rules:\n  - pgp: ABC\n    age: " + Prod + "\n")[0].HasOtherKeys);
    }

    [Theory]
    [InlineData("secrets/prod/db.yaml", 0)]
    [InlineData("secrets/staging/.env", 1)]
    [InlineData("apps/web/.env", 2)]
    public void Finds_the_rule_sops_takes(string path, int index) => Assert.Equal(index, reader.RuleIndexFor(Config, path));

    [Fact]
    public void Replaces_only_the_age_values_keeping_comments_and_quoting()
    {
        var config = $"""
            # the header stays
            creation_rules:
              # environment prod
              - path_regex: ^secrets/prod/
                age: {Prod}  # a comment
                encrypted_regex: ^(data|stringData)$
              - path_regex: ^secrets/staging/
                age: '{Staging}'
            """;

        var updated = reader.WithRecipients(config, new Dictionary<int, IReadOnlyList<string>>
        {
            [0] = [Prod, Recovery],
            [1] = [Staging, Recovery],
        });

        Assert.Equal(config
            .Replace($"age: {Prod}  #", $"age: {Prod},{Recovery}  #", StringComparison.Ordinal)
            .Replace($"age: '{Staging}'", $"age: '{Staging},{Recovery}'", StringComparison.Ordinal), updated);
        Assert.True(reader.SameExceptRecipients(config, updated));
    }

    [Fact]
    public void Refuses_to_rewrite_recipients_that_are_not_on_one_line()
    {
        Assert.Throws<SopsConfigException>(() => reader.WithRecipients(Config, new Dictionary<int, IReadOnlyList<string>> { [1] = [Staging] }));
    }

    [Fact]
    public void Any_change_but_the_recipients_is_not_the_same()
    {
        var before = $"creation_rules:\n  - path_regex: ^a/\n    age: {Prod}\n";

        Assert.True(reader.SameExceptRecipients(before, $"# changed\ncreation_rules:\n  - path_regex: ^a/\n    age: {Prod},{Recovery}\n"));
        Assert.False(reader.SameExceptRecipients(before, $"creation_rules:\n  - path_regex: ^b/\n    age: {Prod}\n"));
        Assert.False(reader.SameExceptRecipients(before, $"creation_rules:\n  - path_regex: ^a/\n    age: {Prod}\n    encrypted_regex: ^x$\n"));
        Assert.False(reader.SameExceptRecipients(before, "not: [valid"));
    }
}
