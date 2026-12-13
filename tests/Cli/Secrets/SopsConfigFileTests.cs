using ContainerForest.Cli.Secrets;

namespace ContainerForest.Cli.Tests.Secrets;

public class SopsConfigFileTests
{
    // As 'forest secrets init --rule stacks/prod/=prod -e dev --recovery age1rec' writes it.
    private const string Init = """
        # Written by 'forest secrets init' (ADR-0010): the first rule whose path_regex matches a file applies.
        creation_rules:
          # environment prod
          - path_regex: '^stacks/prod/'
            age: age1prod,age1rec
          # environment dev
          - age: age1dev,age1rec

        """;

    [Fact]
    public void Unchanged_file_is_written_back_as_it_was()
    {
        var config = SopsConfigFile.Parse(Init);

        Assert.Equal(Init, config.ToString());
        Assert.Equal(["^stacks/prod/", null], config.Rules.Select(r => r.PathRegex));
        Assert.Equal(["age1dev", "age1rec"], config.Rules[1].AgeRecipients);
    }

    [Fact]
    public void Prefix_rule_goes_before_the_catch_all()
    {
        var config = SopsConfigFile.Parse(Init);

        var position = config.AddPrefixRule("stacks/staging/", ["staging"], ["age1staging", "age1rec"]);

        Assert.Equal(1, position);
        Assert.Equal("""
            # Written by 'forest secrets init' (ADR-0010): the first rule whose path_regex matches a file applies.
            creation_rules:
              # environment prod
              - path_regex: '^stacks/prod/'
                age: age1prod,age1rec
              # environment staging
              - path_regex: '^stacks/staging/'
                age: age1staging,age1rec
              # environment dev
              - age: age1dev,age1rec

            """, config.ToString());
    }

    [Fact]
    public void Narrower_prefix_goes_before_a_broader_one_and_a_broader_before_a_narrower()
    {
        var config = SopsConfigFile.Parse(Init);

        Assert.Equal(0, config.AddPrefixRule("stacks/prod/db/", ["db"], ["age1db"]));
        Assert.Equal(0, config.AddPrefixRule("stacks/", ["all"], ["age1all"]));
    }

    [Fact]
    public void Rule_for_the_same_prefix_is_refused()
    {
        var config = SopsConfigFile.Parse(Init);

        Assert.Throws<CliException>(() => config.AddPrefixRule("/stacks/prod/", ["prod"], ["age1prod"]));
    }

    [Fact]
    public void Removing_a_rule_takes_its_comment_with_it()
    {
        var config = SopsConfigFile.Parse(Init);

        config.RemovePrefixRule("stacks/prod/");

        Assert.Equal("""
            # Written by 'forest secrets init' (ADR-0010): the first rule whose path_regex matches a file applies.
            creation_rules:
              # environment dev
              - age: age1dev,age1rec

            """, config.ToString());
        Assert.Throws<CliException>(() => config.RemovePrefixRule("stacks/prod/"));
    }

    [Fact]
    public void Hand_written_rules_keep_their_keys_and_trailing_comments()
    {
        var config = SopsConfigFile.Parse("""
            creation_rules:
            - path_regex: \.dev\.yaml$
              encrypted_regex: ^(data|stringData)$
              age: age1one
            - path_regex: "^prod/"
              pgp: ABCDEF
              age: age1two # ops laptop
            stores:
              yaml:
                indent: 2
            """);

        Assert.Equal(["^prod/"], config.Rules.Skip(1).Select(r => r.PathRegex));
        Assert.Equal(["age1two"], config.Rules[1].AgeRecipients);
        Assert.Equal(["pgp"], config.Rules[1].OtherKeyTypes);
        Assert.EndsWith("stores:\n  yaml:\n    indent: 2\n", config.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public void Recipients_over_several_lines_are_read()
    {
        // The form the sops README shows.
        var config = SopsConfigFile.Parse("""
            creation_rules:
              # a comment
              - path_regex: ^r2/.*\.env$
                age: >-
                  age1one,
                  age1two
              - path_regex: ^l2/
                age: age1three,
                  age1four
              - key_groups:
                  - age:
                      - age1five
                    pgp:
                      - ABCDEF
            """);

        Assert.Equal(["^r2/.*\\.env$", "^l2/", null], config.Rules.Select(r => r.PathRegex));
        Assert.Equal(["age1one", "age1two"], config.Rules[0].AgeRecipients);
        Assert.Equal(["age1three", "age1four"], config.Rules[1].AgeRecipients);
        Assert.Equal(["key_groups"], config.Rules[2].OtherKeyTypes);
        Assert.Equal(1, config.AddPrefixRule("l2/db/", ["db"], ["age1db"]));
        Assert.Equal(0, config.AddPrefixRule("r2/bot/", ["bot"], ["age1bot"]));
    }

    [Theory]
    [InlineData("keys: []\n")]
    [InlineData("creation_rules: [{age: age1x}]\n")]
    [InlineData("creation_rules:\n  - age:\n      - age1x\n")]
    public void Forms_it_cannot_edit_are_refused(string text) =>
        Assert.Throws<CliException>(() => SopsConfigFile.Parse(text));

    [Theory]
    [InlineData("^stacks/prod/", "stacks/prod/")]
    [InlineData(@"^a\.b/", "a.b/")]
    [InlineData(@"\.env$", null)]
    [InlineData("^stacks/.*", null)]
    public void Prefix_of_a_path_regex(string pathRegex, string? prefix) =>
        Assert.Equal(prefix, SopsConfigFile.Rule.AsPrefix(pathRegex));

    [Fact]
    public void Setting_the_keys_keeps_selectors_comments_and_other_keys()
    {
        var config = SopsConfigFile.Parse("""
            creation_rules:
              # environment prod
              - path_regex: '^stacks/prod/' # prod only
                encrypted_regex: '^(password|token)$'
                age: >-
                  age1old,
                  age1rec
                mac_only_encrypted: true

            """);

        config.Rules[0].SetAge(["age1new", "age1rec"], ["prod/web"]);

        Assert.Equal("""
            creation_rules:
              # environment prod/web
              - path_regex: '^stacks/prod/' # prod only
                encrypted_regex: '^(password|token)$'
                age: age1new,age1rec
                mac_only_encrypted: true

            """, config.ToString());
        Assert.Equal("encrypted_regex ^(password|token)$, mac only", config.Rules[0].Selectors.Describe());
    }

    [Fact]
    public void Setting_selectors_replaces_the_old_one_and_moves_the_dash_when_its_key_goes()
    {
        var config = SopsConfigFile.Parse("""
            creation_rules:
              - unencrypted_suffix: _plain
                age: age1prod

            """);

        config.Rules[0].SetSelectors(new SopsSelectors(new Dictionary<string, string> { ["encrypted_regex"] = "it's" }, false));

        Assert.Equal("""
            creation_rules:
              - age: age1prod
                encrypted_regex: 'it''s'

            """, config.ToString());
        Assert.Equal("it's", config.Rules[0].Selectors.Values["encrypted_regex"]);

        config.Rules[0].SetSelectors(SopsSelectors.All);

        Assert.Equal("creation_rules:\n  - age: age1prod\n", config.ToString());
    }

    [Fact]
    public void New_rule_gets_its_selectors_and_the_catch_all_goes_last()
    {
        var config = SopsConfigFile.Parse("creation_rules:\n");

        config.AddPrefixRule("", ["dev"], ["age1dev"]);
        config.AddPrefixRule("r2/", ["R2/app"], ["age1app"], new SopsSelectors(new Dictionary<string, string> { ["encrypted_suffix"] = "_secret" }, true));

        Assert.Equal("""
            creation_rules:
              # environment R2/app
              - path_regex: '^r2/'
                age: age1app
                encrypted_suffix: '_secret'
                mac_only_encrypted: true
              # environment dev
              - age: age1dev

            """, config.ToString());
        Assert.Same(config.Rules[0], config.RuleFor("r2/app.env"));
        Assert.Same(config.Rules[1], config.RuleFor("l1/app.env"));
        Assert.Same(config.Rules[1], config.FindPrefixRule("."[1..]));
    }

    [Theory]
    [InlineData(@".\app\", "app/")]
    [InlineData("./app/", "app/")]
    [InlineData("app", "app/")]
    [InlineData("/app/./sub", "app/sub/")]
    [InlineData(".", "")]
    [InlineData(@".\", "")]
    public void A_typed_directory_becomes_a_prefix_as_git_names_paths(string typed, string expected) =>
        Assert.Equal(expected, ContainerForest.Cli.Commands.SopsConfigEditing.Prefix(typed));

    [Theory]
    [InlineData(@".\stacks\prod\", "stacks/prod/")]
    [InlineData("./stacks/prod", "stacks/prod")]
    public void A_typed_prefix_keeps_whether_it_ends_in_a_slash(string typed, string expected) =>
        Assert.Equal(expected, ContainerForest.Cli.Commands.SopsConfigEditing.PathPrefix(typed));

    [Theory]
    [InlineData("../app/")]
    [InlineData("app/../r2/")]
    public void A_prefix_out_of_the_repository_is_refused(string typed) =>
        Assert.Throws<CliException>(() => ContainerForest.Cli.Commands.SopsConfigEditing.Prefix(typed));

    [Theory]
    [InlineData("./app/")]
    [InlineData(@"app\sub/")]
    public void A_rule_no_file_can_match_is_not_added(string prefix)
    {
        var config = SopsConfigFile.Parse(Init);

        Assert.Throws<CliException>(() => config.AddPrefixRule(prefix, ["dev"], ["age1dev"]));
        Assert.Equal(Init, config.ToString());
    }
}
