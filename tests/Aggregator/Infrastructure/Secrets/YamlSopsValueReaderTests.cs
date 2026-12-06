using System.Text;
using ContainerForest.Aggregator.Domain.Stacks;
using ContainerForest.Aggregator.Infrastructure.Secrets;

namespace ContainerForest.Aggregator.Infrastructure.Tests.Secrets;

public sealed class YamlSopsValueReaderTests
{
    private static readonly YamlSopsValueReader Reader = new();

    [Fact]
    public void Yaml_values_are_paths_without_the_metadata()
    {
        var values = Reader.Read(StackFilePath.Parse("app.yaml"), Encoding.UTF8.GetBytes("""
            db:
                password: ENC[AES256_GCM,data:abc=,type:str]
                host: db.local
            hosts:
                - ENC[AES256_GCM,data:def=,type:str]
                - b
            sops:
                age: []
                unencrypted_regex: ^host$
                mac_only_encrypted: true
            """));

        Assert.Equal(["db.password", "db.host", "hosts[0]", "hosts[1]"], values.Paths);
        Assert.Equal(["db.password", "hosts[0]"], values.Encrypted.Order(StringComparer.Ordinal));
        Assert.Equal(["unencrypted_regex: ^host$"], values.Selectors);
        Assert.True(values.MacOnlyEncrypted);
        Assert.True(values.IsPartial);
    }

    [Fact]
    public void Json_is_read_as_yaml()
    {
        var values = Reader.Read(StackFilePath.Parse("app.json"),
            """{"token": "ENC[AES256_GCM,data:abc=]", "port": 8080, "sops": {"version": "3.13.3"}}"""u8.ToArray());

        Assert.Equal(["token", "port"], values.Paths);
        Assert.Equal(["token"], values.Encrypted);
    }

    [Fact]
    public void Dotenv_metadata_lines_are_not_values()
    {
        var values = Reader.Read(StackFilePath.Parse(".env"), Encoding.UTF8.GetBytes(
            "TOKEN=ENC[AES256_GCM,data:XU+/]\nPLAIN_X=1\n# comment\nsops_encrypted_regex=^TOKEN$\nsops_version=3.13.3\n"));

        Assert.Equal(["TOKEN", "PLAIN_X"], values.Paths);
        Assert.Equal(["TOKEN"], values.Encrypted);
        Assert.Equal(["encrypted_regex: ^TOKEN$"], values.Selectors);
    }

    [Theory]
    [InlineData(".env", "TOKEN=ENC[AES256_GCM,data:XU+/]\nsops_unencrypted_suffix=_unencrypted\nsops_version=3.13.3\n")]
    [InlineData("values.yaml", "token: ENC[AES256_GCM,data:XU+/]\nsops:\n    unencrypted_suffix: _unencrypted\n    version: 3.13.3\n")]
    public void The_suffix_sops_writes_by_default_is_no_selector(string path, string content)
    {
        var values = Reader.Read(StackFilePath.Parse(path), Encoding.UTF8.GetBytes(content));

        Assert.Empty(values.Selectors);
        Assert.False(values.IsPartial);
    }

    [Fact]
    public void Ini_values_are_section_and_key()
    {
        var values = Reader.Read(StackFilePath.Parse("app.ini"), Encoding.UTF8.GetBytes(
            "[db]\npassword = ENC[AES256_GCM,data:abc=]\nhost = db.local\n[sops]\nversion = 3.13.3\n"));

        Assert.Equal(["db.password", "db.host"], values.Paths);
        Assert.Equal(["db.password"], values.Encrypted);
    }

    [Fact]
    public void Binary_file_is_one_encrypted_value()
    {
        var values = Reader.Read(StackFilePath.Parse("accounts.conf"), """{"data": "ENC[x]", "sops": {}}"""u8.ToArray());

        Assert.Equal(["data"], values.Paths);
        Assert.Equal(["data"], values.Encrypted);
        Assert.False(values.IsPartial);
    }

    [Fact]
    public void Locate_covers_a_binary_file_whole()
    {
        var range = Assert.Single(Reader.Locate(StackFilePath.Parse("accounts.conf"), "u admin:pw\n"u8.ToArray(), ["data"]));

        Assert.Equal((0, 11), (range.Start, range.Length));
    }

    [Theory]
    [InlineData(".env", "A=1\nTOKEN=s3cret\n", "TOKEN", "s3cret")]
    [InlineData("app.ini", "[db]\npassword =  hunter2\n", "db.password", "hunter2")]
    [InlineData("app.yaml", "db:\n  password: \"hunter2\"\n", "db.password", "\"hunter2\"")]
    public void Locate_finds_values_in_the_plain_text(string path, string plain, string valuePath, string expected)
    {
        var range = Assert.Single(Reader.Locate(StackFilePath.Parse(path), Encoding.UTF8.GetBytes(plain), [valuePath]));

        Assert.Equal(expected, plain.Substring(range.Start, range.Length));
    }

    [Fact]
    public void Unreadable_yaml_is_reported_without_quoting_it()
    {
        var error = Assert.Throws<Application.Secrets.SopsDecryptionException>(() =>
            Reader.Read(StackFilePath.Parse("app.yaml"), "password: [hunter2\n"u8.ToArray()));

        Assert.DoesNotContain("hunter2", error.Message, StringComparison.Ordinal);
    }
}
