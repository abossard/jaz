using Xunit;

namespace Jaz.Tests;

public sealed class CredentialsAndSettingsTests
{
    [Theory]
    [InlineData("credentials")]
    [InlineData("settings")]
    public void Missing_store_file_loads_safe_defaults(string kind)
    {
        using TestDirectory directory = TestDirectory.Create();
        string path = directory.File(kind + ".json");

        if (kind == "credentials")
        {
            JazCredentials credentials = JazCredentials.Load(path);
            Assert.Empty(credentials.Providers);
        }
        else
        {
            JazSettings settings = JazSettings.Load(path);
            Assert.Equal("copilot", settings.Backend);
            Assert.Null(settings.Model);
        }
    }

    [Fact]
    public void Credentials_save_load_and_case_insensitive_lookup_round_trip()
    {
        using TestDirectory directory = TestDirectory.Create();
        string path = directory.File("credentials.json");
        JazCredentials credentials = new JazCredentials()
            .With("foundry", "api_key", "secret")
            .With("copilot", "token", "github");

        credentials.Save(path);
        JazCredentials loaded = JazCredentials.Load(path);

        Assert.Equal("secret", loaded["FOUNDRY", "API_KEY"]);
        Assert.Equal("github", loaded.Get("Copilot", "TOKEN"));
        Assert.Equal(
            ["copilot", "foundry"],
            loaded.Providers.Keys.Order(StringComparer.Ordinal));
    }

    [Fact]
    public void Credentials_Without_deletes_one_key_then_provider()
    {
        JazCredentials credentials = new JazCredentials()
            .With("foundry", "api_key", "secret")
            .With("foundry", "alternate", "other")
            .With("copilot", "token", "github");

        JazCredentials oneRemoved = credentials.Without("FOUNDRY", "api_key");
        Assert.Null(oneRemoved.Get("foundry", "api_key"));
        Assert.Equal("other", oneRemoved.Get("foundry", "alternate"));

        JazCredentials providerRemoved = oneRemoved.Without("foundry");
        Assert.Null(providerRemoved.Get("foundry", "alternate"));
        Assert.Equal("github", providerRemoved.Get("copilot", "token"));
    }

    [Fact]
    public void Settings_save_and_load_round_trip()
    {
        using TestDirectory directory = TestDirectory.Create();
        string path = directory.File("nested/settings.json");
        JazSettings settings = new("foundry", "model-v2");

        settings.Save(path);
        JazSettings loaded = JazSettings.Load(path);

        Assert.Equal(settings, loaded);
    }

    [Theory]
    [InlineData("""{"foundry":{"api_key":"visible-secret"}""")]
    [InlineData("""{"foundry":{"api_key":42}}""")]
    [InlineData("null")]
    public void Malformed_credentials_are_redacted(string malformed)
    {
        using TestDirectory directory = TestDirectory.Create();
        string path = directory.File("credentials.json");
        File.WriteAllText(path, malformed);

        JazStorageException error = Assert.Throws<JazStorageException>(
            () => JazCredentials.Load(path));

        Assert.DoesNotContain("visible-secret", error.ToString(), StringComparison.Ordinal);
        Assert.Contains("malformed", error.Message, StringComparison.Ordinal);
        Assert.Equal(path, error.Path);
    }

    [Theory]
    [InlineData("""{"backend":""", "empty-secret")]
    [InlineData("""{"backend":"copilot","api_key":"visible-secret"}""", "visible-secret")]
    [InlineData("""{"backend":"copilot","provider_endpoint":"https://secret"}""", "https://secret")]
    [InlineData("""{"backend":"copilot","unknown":true}""", "unknown")]
    public void Malformed_or_secret_settings_are_rejected_without_echoing_values(
        string malformed,
        string secret)
    {
        using TestDirectory directory = TestDirectory.Create();
        string path = directory.File("settings.json");
        File.WriteAllText(path, malformed);

        JazStorageException error = Assert.Throws<JazStorageException>(
            () => JazSettings.Load(path));

        Assert.DoesNotContain(secret, error.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public void Atomic_save_replaces_previous_document_without_temporary_files()
    {
        using TestDirectory directory = TestDirectory.Create();
        string path = directory.File("credentials.json");
        new JazCredentials().With("foundry", "api_key", "old").Save(path);

        new JazCredentials().With("foundry", "api_key", "new").Save(path);

        Assert.Equal("new", JazCredentials.Load(path).Get("foundry", "api_key"));
        Assert.DoesNotContain(
            Directory.EnumerateFiles(directory.Path),
            file => Path.GetExtension(file).Equals(".tmp", StringComparison.Ordinal));
    }

    [Fact]
    public void Saved_files_and_parent_directories_are_owner_only_on_Unix()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        using TestDirectory directory = TestDirectory.Create();
        string credentialsPath = directory.File("credentials.json");
        string settingsPath = directory.File("settings.json");

        new JazCredentials().With("foundry", "api_key", "secret").Save(credentialsPath);
        new JazSettings("foundry").Save(settingsPath);

        UnixFileMode ownerOnlyFile = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        Assert.Equal(ownerOnlyFile, File.GetUnixFileMode(credentialsPath));
        Assert.Equal(ownerOnlyFile, File.GetUnixFileMode(settingsPath));
        Assert.Equal(
            ownerOnlyFile | UnixFileMode.UserExecute,
            File.GetUnixFileMode(directory.Path));
    }

    [Fact]
    public void Credentials_ToString_never_contains_provider_secrets()
    {
        JazCredentials credentials = new JazCredentials()
            .With("foundry", "api_key", "visible-secret");

        string text = credentials.ToString();

        Assert.DoesNotContain("visible-secret", text, StringComparison.Ordinal);
        Assert.Contains("redacted", text, StringComparison.Ordinal);
    }
}
