using Jaz.Repl.Security;
using Xunit;

namespace Jaz.Tests;

public sealed class SandboxAndGuardsTests
{
    [Fact]
    public void GlobAllowlist_empty_policy_denies_every_path()
    {
        using TestDirectory directory = TestDirectory.Create();
        string path = Path.Combine(directory.Path, "secret.txt");
        File.WriteAllText(path, "secret");
        GlobAllowlist allowlist = new([], directory.Path);

        Assert.False(allowlist.IsAllowed(path));
        Assert.Throws<FileAccessDeniedException>(
            () => allowlist.ResolveAndRequire(path, FileAccess.Read));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Positive_and_later_negated_globs_control_last_match(bool negated)
    {
        using TestDirectory directory = TestDirectory.Create();
        string allowed = Path.Combine(directory.Path, "docs", "public.txt");
        string privatePath = Path.Combine(directory.Path, "docs", "private.txt");
        Directory.CreateDirectory(Path.GetDirectoryName(allowed)!);
        File.WriteAllText(allowed, "public");
        File.WriteAllText(privatePath, "private");
        List<string> patterns = ["docs/**"];
        if (negated)
        {
            patterns.Add("!docs/private.txt");
        }

        GlobAllowlist allowlist = new(patterns, directory.Path);

        Assert.True(allowlist.IsAllowed(allowed));
        Assert.Equal(!negated, allowlist.IsAllowed(privatePath));
    }

    [Theory]
    [InlineData("double-slash")]
    [InlineData("home")]
    [InlineData("root")]
    [InlineData("dot")]
    [InlineData("bare")]
    public void GlobAllowlist_supports_every_documented_anchor(string anchor)
    {
        using TestDirectory directory = TestDirectory.Create();
        string target = Path.Combine(directory.Path, "nested", "value.txt");
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        File.WriteAllText(target, "value");
        string pattern = anchor switch
        {
            "double-slash" => "//" + target
                .TrimStart(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
                .Replace('\\', '/'),
            "home" => "~/" + Path.GetRelativePath(
                    Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
                    target)
                .Replace('\\', '/'),
            "root" => "/nested/value.txt",
            "dot" => "./nested/value.txt",
            "bare" => "value.txt",
            _ => throw new ArgumentOutOfRangeException(nameof(anchor))
        };
        GlobAllowlist allowlist = new([pattern], directory.Path);

        Assert.True(
            allowlist.IsAllowed(target),
            $"{pattern} did not allow {target}");
    }

    [Fact]
    public void GlobAllowlist_resolves_traversal_before_matching()
    {
        using TestDirectory directory = TestDirectory.Create();
        string allowed = Path.Combine(directory.Path, "allowed", "safe.txt");
        string outside = Path.Combine(directory.Path, "outside.txt");
        Directory.CreateDirectory(Path.GetDirectoryName(allowed)!);
        File.WriteAllText(outside, "outside");
        GlobAllowlist allowlist = new(["allowed/**"], directory.Path);

        Assert.False(allowlist.IsAllowed(
            Path.Combine(directory.Path, "allowed", "..", "outside.txt")));
        Assert.Throws<FileAccessDeniedException>(
            () => allowlist.ResolveAndRequire(
                Path.Combine(directory.Path, "allowed", "..", "outside.txt"),
                FileAccess.Read));
    }

    [Fact]
    public void GlobAllowlist_blocks_symlink_escape()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        using TestDirectory directory = TestDirectory.Create();
        string outside = Path.Combine(directory.Path, "outside");
        string basePath = Path.Combine(directory.Path, "base");
        string link = Path.Combine(basePath, "link");
        Directory.CreateDirectory(outside);
        Directory.CreateDirectory(basePath);
        File.WriteAllText(Path.Combine(outside, "secret.txt"), "secret");
        Directory.CreateSymbolicLink(link, outside);
        GlobAllowlist allowlist = new(["link/**"], basePath);

        Assert.False(allowlist.IsAllowed(Path.Combine(link, "secret.txt")));
        Assert.Throws<FileAccessDeniedException>(
            () => allowlist.ResolveAndRequire(
                Path.Combine(link, "secret.txt"),
                FileAccess.Read));
    }

    [Fact]
    public void SandboxedFileSystem_allows_write_only_after_parent_exists()
    {
        using TestDirectory directory = TestDirectory.Create();
        string parent = Path.Combine(directory.Path, "output");
        Directory.CreateDirectory(parent);
        SandboxedFileSystem fileSystem = new(
            [],
            ["output/**"],
            directory.Path);

        Assert.Throws<DirectoryNotFoundException>(
            () => fileSystem.WriteAllText(
                Path.Combine(parent, "missing", "file.txt"),
                "data"));

        string target = Path.Combine(parent, "file.txt");
        fileSystem.WriteAllText(target, "data");
        Assert.Equal("data", File.ReadAllText(target));
    }

    [Fact]
    public void REPL_default_timeout_is_thirty_seconds()
    {
        CSharpReplOptions options = new();

        Assert.Equal(TimeSpan.FromSeconds(30), options.ExecutionTimeout);
    }

    [Theory]
    [InlineData("// timeout: 0.001", 0.001)]
    [InlineData("//   timeout: 2.5", 2.5)]
    [InlineData("/* lead */\n// timeout: 10", 10)]
    public void Valid_timeout_pragmas_are_parsed_from_leading_comments(
        string source,
        double seconds)
    {
        bool found = CSharpRepl.TryParseTimeoutPragma(
            source,
            out TimeSpan timeout);

        Assert.True(found);
        Assert.Equal(TimeSpan.FromSeconds(seconds), timeout);
    }

    [Theory]
    [InlineData("// timeout")]
    [InlineData("// timeout:")]
    [InlineData("// timeout: 0")]
    [InlineData("// timeout: -1")]
    [InlineData("// timeout: NaN")]
    [InlineData("/* not closed")]
    public async Task Invalid_timeout_pragmas_are_recoverable(
        string source)
    {
        CSharpRepl repl = new();
        CSharpReplState state = repl.Initialize(TestValues.Initialization());

        Continue result = Assert.IsType<Continue>(
            await repl.ExecuteAsync(state, source, "pragma"));

        Assert.IsType<ReplTimeoutPragmaException>(result.Exception);
    }

    [Fact]
    public async Task Valid_timeout_pragma_cancels_an_async_wait()
    {
        JazTool wait = new(
            "wait",
            "Wait.",
            static async (_, token) =>
            {
                await Task.Delay(Timeout.InfiniteTimeSpan, token);
                return null;
            });
        CSharpRepl repl = new();
        CSharpReplState state = repl.Initialize(TestValues.Initialization(
            new Dictionary<string, object?> { ["wait"] = wait }));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => repl.ExecuteAsync(
                state,
                "// timeout: 0.01\nawait wait();",
                "timeout").AsTask());
    }

    [Theory]
    [InlineData(5)]
    [InlineData(20)]
    public async Task InstructionLimit_interrupts_runaway_evaluation(int limit)
    {
        CSharpRepl repl = new(new CSharpReplOptions
        {
            InstructionLimit = limit,
            ExecutionTimeout = TimeSpan.FromMinutes(1)
        });
        CSharpReplState state = repl.Initialize(TestValues.Initialization());

        Continue result = Assert.IsType<Continue>(
            await repl.ExecuteAsync(state, "while (true) { }", "budget"));

        IterationLimitExhaustedException error =
            Assert.IsType<IterationLimitExhaustedException>(result.Exception);
        Assert.Contains(limit.ToString(), error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Foreign_cancellation_propagates_instead_of_becoming_recoverable_output()
    {
        JazTool wait = new(
            "wait",
            "Wait.",
            static async (_, token) =>
            {
                await Task.Delay(Timeout.InfiniteTimeSpan, token);
                return null;
            });
        CSharpRepl repl = new();
        CSharpReplState state = repl.Initialize(TestValues.Initialization(
            new Dictionary<string, object?> { ["wait"] = wait }));
        using CancellationTokenSource cancellation = new();

        Task<ExecResult> execution = repl.ExecuteAsync(
            state,
            "await wait();",
            "foreign",
            cancellation.Token).AsTask();
        cancellation.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => execution);
    }
}
