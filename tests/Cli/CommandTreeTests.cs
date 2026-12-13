using System.CommandLine;
using ContainerForest.Cli.Api;
using ContainerForest.Cli.Commands;
using ContainerForest.Cli.Configuration;
using ContainerForest.Cli.Login;

namespace ContainerForest.Cli.Tests;

public class CommandTreeTests
{
    private static readonly RootCommand Root = ForestCli.Build(new CliHost(
        TextWriter.Null, TextWriter.Null, TextReader.Null, _ => null, new ConfigStore(Path.GetTempPath()), new ForestApiFactory(), new NoBrowser(), TimeProvider.System));

    [Theory]
    [InlineData("stack deploy web --pull")]
    [InlineData("stack down web -e r2 --yes -t 30")]
    [InlineData("container logs web-app-1 -f --tail 50")]
    [InlineData("container remove old-1 -e r2 --yes")]
    [InlineData("unmanaged list -e r2")]
    [InlineData("unmanaged up caddy -e r2")]
    [InlineData("unmanaged pull caddy")]
    [InlineData("unmanaged restart caddy -t 5")]
    [InlineData("unmanaged down caddy --yes -t 0")]
    [InlineData("env registry set ghcr.io -u me")]
    [InlineData("login forest.example.com --device")]
    [InlineData("deployment logs 01a11fb3-4e54-7703-afb3-13230a32e6e9 -f")]
    [InlineData("-o json env list")]
    [InlineData("user role grant alice -e r2 --role Operator")]
    [InlineData("connection add team --prefix https://gitea.example.com/team/ --env r2 --env l2 --with-token")]
    [InlineData("notification rule add ops --event DeploymentFailed --event AgentOffline -e r2 --stack web")]
    [InlineData("repo update app --public")]
    [InlineData("login forest.example.com --secrets")]
    [InlineData("secrets init --rule stacks/prod/=prod --rule stacks/staging/=staging --recovery age1x")]
    [InlineData("secrets init -e prod -e staging --pattern '*.secret.yaml'")]
    [InlineData("secrets add app/.env secrets/db")]
    [InlineData("secrets check --staged")]
    [InlineData("secrets updatekeys")]
    [InlineData("secrets remove app/.env --plain --yes")]
    [InlineData("secrets rule list")]
    [InlineData("secrets rule add stacks/staging/=staging --recovery age1x")]
    [InlineData("secrets rule remove stacks/staging/")]
    [InlineData("secrets init")]
    [InlineData("secrets init --for R2/app --encrypted-regex '^(password|token)$' --mac-only-encrypted")]
    [InlineData("secrets protect r2/app.env 'l1/**/*.env' --for L1")]
    [InlineData("secrets unprotect app/.env")]
    [InlineData("secrets access")]
    [InlineData("secrets access list")]
    [InlineData("secrets access set r2/ --for R2/app,R2 --unencrypted-suffix _plain")]
    [InlineData("secrets access set . --for R2 --encrypt-all")]
    [InlineData("secrets access remove r2/")]
    [InlineData("secrets sync")]
    [InlineData("secrets sync --check")]
    [InlineData("secrets sync --all r2/app.env")]
    [InlineData("secrets fix-eol")]
    [InlineData("secrets adopt")]
    [InlineData("git teardown")]
    [InlineData("git setup --local-sops")]
    [InlineData("git textconv /tmp/x_.env")]
    [InlineData("cli version")]
    [InlineData("cli update")]
    [InlineData("cli update --check -o json")]
    [InlineData("cli update --to 0.24.0 --force")]
    [InlineData("cli update --match-server")]
    [InlineData("cli update --rollback")]
    public void Commands_parse(string commandLine) => Assert.Empty(Root.Parse(commandLine).Errors);

    [Theory]
    [InlineData("stack deploy")]
    [InlineData("stack deploy-on-push web maybe")]
    [InlineData("env registry set ghcr.io")]
    [InlineData("user role grant alice -e r2 --role Root")]
    [InlineData("user set-admin alice maybe")]
    [InlineData("secrets remove")]
    [InlineData("unmanaged up")]
    [InlineData("unmanaged pull caddy -t 5")]
    [InlineData("container remove old-1 -t 5")]
    [InlineData("secrets rule add")]
    [InlineData("secrets access set r2/")]
    [InlineData("secrets protect")]
    [InlineData("cli update --to 0.24.0 --rollback")]
    [InlineData("cli update --match-server --to 0.24.0")]
    [InlineData("cli update --rollback --check")]
    public void Wrong_command_lines_are_refused(string commandLine) => Assert.NotEmpty(Root.Parse(commandLine).Errors);

    [Fact]
    public void Every_command_says_what_it_does()
    {
        var undocumented = All(Root).Where(c => string.IsNullOrWhiteSpace(c.Description)).Select(c => c.Name).ToList();

        Assert.Empty(undocumented);
    }

    [Fact]
    public void Old_secrets_commands_are_hidden_and_the_new_ones_shown()
    {
        var secrets = Root.Subcommands.Single(c => c.Name == "secrets");

        Assert.Equal(
            ["access", "check", "init", "protect", "status", "sync", "unprotect"],
            secrets.Subcommands.Where(c => !c.Hidden).Select(c => c.Name).Order(StringComparer.Ordinal));
        Assert.Equal(
            ["add", "adopt", "fix-eol", "remove", "rule", "updatekeys"],
            secrets.Subcommands.Where(c => c.Hidden).Select(c => c.Name).Order(StringComparer.Ordinal));
    }

    private static IEnumerable<Command> All(Command command) => command.Subcommands.SelectMany(All).Prepend(command);

    private sealed class NoBrowser : IBrowser
    {
        public bool TryOpen(Uri page) => false;
    }
}
