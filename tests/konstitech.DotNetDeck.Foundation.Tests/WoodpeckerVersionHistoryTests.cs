using System.Diagnostics;
using System.Globalization;
using System.Text;

namespace konstitech.DotNetDeck.Foundation.Tests;

public class WoodpeckerVersionHistoryTests
{
    private const string SystemPath = "/usr/bin:/bin";
    private const string SuccessDiagnostic = "netdeck_version result=ok reason=none\n";

    [Test]
    public async Task ResolvesMainBumpsAsync()
    {
        foreach ((string message, string expected) in new[]
        {
            ("+semver: major", "3.0.0"), ("+semver: minor", "2.5.0"),
            ("+semver: patch", "2.4.8"), ("ordinary change", "2.4.8")
        })
        {
            await using var fixture = await VersionFixture.CreateAsync();
            await fixture.CommitAsync("anchor");
            await fixture.GitAsync("tag", "v2.4.7");
            await fixture.CommitAsync(message);
            await AssertVersionAsync(await fixture.MainAsync(), expected);
        }

        await using var untagged = await VersionFixture.CreateAsync();
        await untagged.CommitAsync("root");
        await AssertVersionAsync(await untagged.MainAsync(), "0.0.1");
    }

    [Test]
    public async Task CountsPullRequestHistoryAsync()
    {
        await using var fixture = await VersionFixture.CreateAsync();
        await fixture.CommitAsync("first");
        await AssertVersionAsync(await fixture.PrAsync(), "0.0.0-1");
        await fixture.CommitAsync("second");
        await AssertVersionAsync(await fixture.PrAsync(), "0.0.0-2");
        await fixture.GitAsync("tag", "v2.4.7");
        await AssertVersionAsync(await fixture.PrAsync(), "2.4.7-0");
        await AssertVersionAsync(await fixture.MainAsync(), "2.4.8");
        await fixture.GitAsync("tag", "0.0.0");
        await fixture.GitAsync("tag", "-d", "v2.4.7");
        await AssertVersionAsync(await fixture.PrAsync(), "0.0.0-0");
        await fixture.GitAsync("tag", "-d", "0.0.0");
        await fixture.GitAsync("tag", "v2.4.7");
        await fixture.GitAsync("checkout", "-q", "-b", "side");
        await fixture.CommitAsync("+semver: major");
        await fixture.GitAsync("checkout", "-q", "-");
        await fixture.CommitAsync("other");
        await fixture.GitAsync("merge", "-q", "--no-ff", "side", "-m", "merge");
        await AssertVersionAsync(await fixture.PrAsync(), "2.4.7-3");
    }

    [Test]
    public async Task ValidatesEventIdentityAsync()
    {
        await using var fixture = await VersionFixture.CreateAsync();
        string old = await fixture.CommitAsync("first");
        string sha = await fixture.CommitAsync("second");
        var main = new EventIdentity("push", "main", "refs/heads/main") { Sha = sha };
        foreach (EventIdentity identity in new[]
        {
            new EventIdentity("push", "feature", "refs/heads/feature") { Sha = sha },
            new EventIdentity("push", "main", "refs/heads/feature") { Sha = sha },
            new EventIdentity("tag", "main", "refs/tags/v1.0.0") { Sha = sha },
            new EventIdentity("pull_request_closed", "main", "refs/pull/1/head") { Sha = sha },
            new EventIdentity("pull_request", "main", "refs/pull/1/merge") { Sha = sha },
            new EventIdentity("pull_request", "", "refs/pull/1/head") { Sha = sha },
            new EventIdentity("pull_request", "main", "refs/pull/0/head") { Sha = sha },
            new EventIdentity("pull_request", "main", "refs/pull/01/head") { Sha = sha },
            main with { Sha = null }, main with { Sha = "" }, main with { Sha = new string('0', 40) },
            main with { Sha = "bad" }, main with { Sha = new string('A', 40) }
        })
        {
            await AssertFailureAsync(await fixture.ResolveAsync(identity, new ResolverInvocation { AuditGit = true }), 2, "identity");
        }

        await AssertFailureAsync(await fixture.ResolveAsync(main with { Sha = old }, new ResolverInvocation { AuditGit = true }), 2, "identity");
        await AssertFailureAsync(await fixture.ResolveAsync(main, new ResolverInvocation { Arguments = ["unexpected"], AuditGit = true }), 2, "usage");
        await AssertFailureAsync(await fixture.ResolveAsync(main with { Sha = null }, new ResolverInvocation { Arguments = ["unexpected"], AuditGit = true }), 2, "usage");
        await AssertVersionAsync(await fixture.ResolveAsync(new EventIdentity("pull_request", "feature", "refs/pull/1/head") { Sha = sha }, new()), "0.0.0-2");
    }

    [Test]
    public async Task ReadsExactCommitDirectivesAsync()
    {
        await using var fixture = await VersionFixture.CreateAsync();
        await fixture.CommitAsync("+semver: major");
        await fixture.GitAsync("tag", "v2.4.7");
        await fixture.CommitAsync(" +semver: major\n+semver: MAJOR\n+semver: minor \n$(touch version-message-ran)");
        await AssertVersionAsync(await fixture.MainAsync(), "2.4.8");
        await Assert.That(File.Exists(Path.Combine(fixture.Repository, "version-message-ran"))).IsFalse();
        await fixture.GitAsync("checkout", "-q", "-b", "side");
        await fixture.CommitAsync("subject\n\n+semver: minor\r\n");
        await fixture.GitAsync("checkout", "-q", "-");
        await fixture.CommitAsync("+semver: patch\n+semver: patch");
        await fixture.GitAsync("merge", "-q", "--no-ff", "side", "-m", "merge");
        await AssertVersionAsync(await fixture.MainAsync(), "2.5.0");
        await fixture.RawCommitAsync(await fixture.GitAsync("rev-parse", "HEAD"), await fixture.GitAsync("rev-parse", "HEAD^{tree}"), Encoding.UTF8.GetBytes("+semver: major"));
        await AssertVersionAsync(await fixture.MainAsync(), "3.0.0");
    }

    [Test]
    public async Task SelectsReachableTagSnapshotAsync()
    {
        await using var fixture = await VersionFixture.CreateAsync();
        await fixture.CommitAsync("root");
        await fixture.GitAsync("checkout", "-q", "-b", "side");
        await fixture.CommitAsync("side");
        await fixture.GitAsync("tag", "-a", "inner", "-m", "inner");
        await fixture.GitAsync("tag", "-a", "v2.10.0", "inner", "-m", "outer");
        await fixture.GitAsync("tag", "2.10.0");
        await fixture.GitAsync("checkout", "-q", "-");
        await fixture.CommitAsync("main");
        await fixture.GitAsync("tag", "2.9.9");
        await fixture.GitAsync("merge", "-q", "--no-ff", "side", "-m", "merge");
        await fixture.GitAsync("checkout", "-q", "--detach", "HEAD^");
        await fixture.CommitAsync("unreachable");
        await fixture.GitAsync("tag", "9.0.0");
        await fixture.GitAsync("checkout", "-q", "-");
        await fixture.GitAsync("tag", "v03.0.0");
        await fixture.GitAsync("tag", "v99.0.0-rc");
        await fixture.GitAsync("tag", "v99.0.0+build");
        ProcessResult blob = await fixture.GitBytesAsync(["hash-object", "-w", "--stdin"], Encoding.UTF8.GetBytes("blob"));
        await Assert.That(blob.ExitCode).IsEqualTo(0);
        await fixture.GitAsync("tag", "v50.0.0", Encoding.ASCII.GetString(blob.StandardOutput).TrimEnd('\n'));
        await AssertVersionAsync(await fixture.MainAsync(), "2.10.1");
        await fixture.GitAsync("tag", "-f", "2.10.0", "HEAD");
        await AssertFailureAsync(await fixture.MainAsync(), 1, "tag_conflict");
        await fixture.GitAsync("tag", "-d", "2.10.0");
        await fixture.GitAsync("tag", "v1.0.0", "HEAD");
        await fixture.GitAsync("tag", "1.0.0", "HEAD^");
        await AssertVersionAsync(await fixture.MainAsync(), "2.10.1");
    }

    [Test]
    public async Task EnforcesVersionComponentLimitAsync()
    {
        await using var fixture = await VersionFixture.CreateAsync();
        await fixture.CommitAsync("root");
        await fixture.GitAsync("tag", "65534.2.3");
        await fixture.CommitAsync("+semver: major");
        await AssertFailureAsync(await fixture.MainAsync(), 1, "version_range");
        await fixture.GitAsync("reset", "-q", "--hard", "HEAD^");
        await fixture.CommitAsync("+semver: patch");
        await AssertVersionAsync(await fixture.MainAsync(), "65534.2.4");
        await fixture.GitAsync("tag", "v65535.0.0");
        await AssertFailureAsync(await fixture.MainAsync(), 1, "version_range");
        await fixture.GitAsync("tag", "-d", "v65535.0.0");
        await fixture.GitAsync("tag", "999999999999999999999999999999.0.0");
        await AssertFailureAsync(await fixture.MainAsync(), 1, "version_range");
        foreach ((string tag, string message) in new[] { ("1.65534.2", "+semver: minor"), ("1.2.65534", "ordinary") })
        {
            await using var separate = await VersionFixture.CreateAsync();
            await separate.CommitAsync("anchor");
            await separate.GitAsync("tag", tag);
            await separate.CommitAsync(message);
            await AssertFailureAsync(await separate.MainAsync(), 1, "version_range");
        }
    }

    [Test]
    public async Task RejectsIncompleteHistoryAsync()
    {
        await using var fixture = await VersionFixture.CreateAsync();
        string sha = await fixture.CommitAsync("root");
        await fixture.GitAsync("config", "extensions.partialClone", "origin");
        await AssertFailureAsync(await fixture.MainAsync(), 1, "history");
        await fixture.GitAsync("config", "--unset", "extensions.partialClone");
        await fixture.GitAsync("config", "remote.origin.promisor", "true");
        await AssertFailureAsync(await fixture.MainAsync(), 1, "history");
        await fixture.GitAsync("config", "--unset", "remote.origin.promisor");
        string graft = Path.Combine(fixture.Repository, ".git", "info", "grafts");
        Directory.CreateDirectory(Path.GetDirectoryName(graft)!);
        await File.WriteAllBytesAsync(graft, []);
        await AssertFailureAsync(await fixture.MainAsync(), 1, "history");
        File.Delete(graft);
        await fixture.CommitAsync("next");
        string clone = await fixture.CloneShallowAsync();
        await AssertFailureAsync(await fixture.ResolveAsync(await fixture.MainIdentityAsync(), new() { WorkingDirectory = clone }), 1, "history");
        await using var unborn = await VersionFixture.CreateAsync();
        await AssertFailureAsync(await unborn.ResolveAsync(new EventIdentity("push", "main", "refs/heads/main") { Sha = sha }, new()), 1, "history");
        string nonrepo = Path.Combine(fixture.Root, "nonrepo");
        await AssertFailureAsync(await fixture.ResolveAsync(new EventIdentity("push", "main", "refs/heads/main") { Sha = sha }, new() { WorkingDirectory = nonrepo }), 1, "history");
        string subdir = Path.Combine(fixture.Repository, "subdir");
        Directory.CreateDirectory(subdir);
        await AssertFailureAsync(await fixture.ResolveAsync(await fixture.MainIdentityAsync(), new() { WorkingDirectory = subdir }), 1, "history");

        await using var replaced = await VersionFixture.CreateAsync();
        string original = await replaced.CommitAsync("ordinary");
        await replaced.GitAsync("checkout", "-q", "--orphan", "replacement");
        string replacement = await replaced.CommitAsync("+semver: major");
        await replaced.GitAsync("checkout", "-q", "--detach", original);
        await replaced.GitAsync("replace", original, replacement);
        await AssertVersionAsync(await replaced.MainAsync(), "0.0.1");

        await using var missing = await VersionFixture.CreateAsync();
        string ancestor = await missing.CommitAsync("ancestor");
        await missing.CommitAsync("child");
        await missing.GitAsync("tag", "v2.4.7");
        File.Delete(Path.Combine(missing.Repository, ".git", "objects", ancestor[..2], ancestor[2..]));
        await AssertFailureAsync(await missing.MainAsync(), 1, "history");
        await using var broken = await VersionFixture.CreateAsync();
        await broken.CommitAsync("root");
        string refPath = Path.Combine(broken.Repository, ".git", "refs", "tags", "v1.0.0");
        Directory.CreateDirectory(Path.GetDirectoryName(refPath)!);
        await File.WriteAllTextAsync(refPath, new string('a', 40) + "\n");
        await AssertFailureAsync(await broken.MainAsync(), 1, "history");
    }

    [Test]
    public async Task ReplaysWithoutMutationAsync()
    {
        await using var fixture = await VersionFixture.CreateAsync();
        await fixture.CommitAsync("root");
        await fixture.GitAsync("tag", "v2.4.7");
        await fixture.CommitAsync("next");
        await fixture.GitAsync("checkout", "-q", "--detach");
        byte[] before = (await fixture.GitBytesAsync(["show-ref", "--head"], null)).StandardOutput;
        Task<ProcessResult> first = fixture.MainAsync();
        Task<ProcessResult> second = fixture.MainAsync();
        foreach (ProcessResult result in await Task.WhenAll(first, second))
        {
            await AssertVersionAsync(result, "2.4.8");
        }

        await AssertVersionAsync(await fixture.MainAsync(), "2.4.8");
        await AssertVersionAsync(await fixture.MainAsync(), "2.4.8");
        byte[] after = (await fixture.GitBytesAsync(["show-ref", "--head"], null)).StandardOutput;
        await Assert.That(after.AsSpan().SequenceEqual(before)).IsTrue();
        await Assert.That(await fixture.GitAsync("status", "--porcelain")).IsEqualTo("");
    }

    [Test]
    public async Task RejectsGitFailureAndWarningsAsync()
    {
        await using var fixture = await VersionFixture.CreateAsync();
        await fixture.CommitAsync("root");
        foreach (string fault in new[] { "fail", "warning" })
        {
            await AssertFailureAsync(await fixture.MainAsync(new() { Fault = fault }), 1, "history");
        }

        await AssertVersionAsync(await fixture.MainAsync(), "0.0.1");
    }

    [Test]
    public async Task TimesOutAndCleansUpGitAsync()
    {
        await using var fixture = await VersionFixture.CreateAsync();
        await fixture.CommitAsync("root");
        await AssertFailureAsync(await fixture.MainAsync(new() { Fault = "deadline" }), 1, "timeout");
    }

    [Test]
    public async Task CancelsAndCleansUpGitAsync()
    {
        await using var fixture = await VersionFixture.CreateAsync();
        await fixture.CommitAsync("root");
        await AssertFailureAsync(await fixture.MainAsync(new() { Fault = "canceled" }), 1, "canceled");
    }

    [Test]
    public async Task RejectsCorruptGitBatchAsync()
    {
        await using var fixture = await VersionFixture.CreateAsync();
        string sha = await fixture.CommitAsync("root");
        foreach (byte[] bytes in new[]
        {
            Encoding.ASCII.GetBytes($"{sha} commit nope\n"),
            Encoding.ASCII.GetBytes($"{sha} commit 10\n123456789"),
            Encoding.ASCII.GetBytes($"{sha} commit 1\nx")
        })
        {
            await AssertFailureAsync(await fixture.MainAsync(new() { Reply = new(["cat-file", "--batch"], bytes) }), 1, "history");
        }
    }

    [Test]
    public async Task RejectsMalformedGitListingsAsync()
    {
        await using var fixture = await VersionFixture.CreateAsync();
        string anchor = await fixture.CommitAsync("anchor");
        await fixture.GitAsync("tag", "v2.4.7");
        string tip = await fixture.CommitAsync("next");
        foreach (GitReply reply in new[]
        {
            new GitReply(["for-each-ref", "--format=%(refname)%09%(objectname)", "refs/tags/"], Encoding.ASCII.GetBytes($"refs/tags/v2.4.7\t{anchor}\n")),
            new GitReply(["rev-list", tip, "--"], Encoding.ASCII.GetBytes($"{tip}\n{anchor}\n")),
            new GitReply(["rev-list", tip, "^" + anchor, "--"], Encoding.ASCII.GetBytes($"{tip}\n"))
        })
        {
            await AssertFailureAsync(await fixture.MainAsync(new() { Reply = reply with { StandardOutput = reply.StandardOutput[..^1] } }), 1, "history");
            await AssertFailureAsync(await fixture.MainAsync(new() { Reply = reply with { StandardOutput = [.. reply.StandardOutput, .. Encoding.ASCII.GetBytes("junk")] } }), 1, "history");
        }
    }

    [Test]
    public async Task RejectsMalformedTagPeelsAsync()
    {
        await using var fixture = await VersionFixture.CreateAsync();
        string anchor = await fixture.CommitAsync("anchor");
        await fixture.GitAsync("tag", "v2.4.7");
        string good = anchor + " commit\n";
        foreach (string reply in new[] { anchor + " commit extra\n", good + "\n", "", good + good, good[..^1], anchor + " com\0mit\n", good + "junk" })
        {
            await AssertFailureAsync(await fixture.MainAsync(new() { Reply = new(["cat-file", "--batch-check=%(objectname) %(objecttype)"], Encoding.ASCII.GetBytes(reply)) }), 1, "history");
        }
    }

    [Test]
    public async Task ValidatesBatchAfterMajorDirectiveAsync()
    {
        await using var fixture = await VersionFixture.CreateAsync();
        await fixture.CommitAsync("anchor");
        await fixture.GitAsync("tag", "v2.4.7");
        string ordinary = await fixture.CommitAsync("ordinary");
        string major = await fixture.CommitAsync("+semver: major");
        byte[] first = (await fixture.GitBytesAsync(["cat-file", "--batch"], Encoding.ASCII.GetBytes(major + "\n"))).StandardOutput;
        byte[] second = (await fixture.GitBytesAsync(["cat-file", "--batch"], Encoding.ASCII.GetBytes(ordinary + "\n"))).StandardOutput;
        EventIdentity identity = await fixture.MainIdentityAsync();
        await AssertVersionAsync(await fixture.MainAsync(), "3.0.0");
        await AssertHandoffAsync(await fixture.HandoffAsync(identity, new(), "3.0.0"));
        foreach (byte[] payload in new[]
        {
            first.Concat(second[..^2]).ToArray(), first.Concat(second).Concat(Encoding.ASCII.GetBytes("junk")).ToArray()
        })
        {
            var injection = new ResolverInvocation { Reply = new(["cat-file", "--batch"], payload) };
            await AssertFailureAsync(await fixture.MainAsync(injection), 1, "history");
            await AssertFailureAsync(await fixture.HandoffAsync(identity, injection, null), 1, "history");
        }
    }

    [Test]
    public async Task ReadsRawMessageBytesAsync()
    {
        await using var fixture = await VersionFixture.CreateAsync();
        string parent = await fixture.CommitAsync("anchor");
        await fixture.GitAsync("tag", "v2.4.7");
        string tree = await fixture.GitAsync("rev-parse", "HEAD^{tree}");
        await fixture.RawCommitAsync(parent, tree, Encoding.UTF8.GetBytes("+semver: ma\0jor\n" + string.Concat(Enumerable.Repeat("+semver: major", 300)) + "\n+semver: minor\r\n"));
        await AssertVersionAsync(await fixture.MainAsync(), "2.5.0");
        await fixture.RawCommitAsync(parent, tree, Encoding.UTF8.GetBytes("+semver: major\r"));
        await AssertVersionAsync(await fixture.MainAsync(), "2.4.8");
    }

    [Test]
    public async Task RejectsScratchWriteFailureAsync()
    {
        await using var fixture = await VersionFixture.CreateAsync();
        await fixture.CommitAsync("root");
        await fixture.GitAsync("tag", "v2.4.7");
        EventIdentity identity = await fixture.MainIdentityAsync();
        await AssertFailureAsync(await fixture.MainAsync(new() { Fault = "scratch-write" }), 1, "history");
        await AssertFailureAsync(await fixture.HandoffAsync(identity, new() { Fault = "scratch-write" }, null), 1, "history");
    }

    [Test]
    public async Task RejectsResolverOutputFailureAsync()
    {
        await using var fixture = await VersionFixture.CreateAsync();
        await fixture.CommitAsync("root");
        await AssertFailureAsync(await fixture.MainAsync(new() { Fault = "output-error" }), 1, "output");
    }

    [Test]
    public async Task GatesConsumerHandoffAsync()
    {
        await using var fixture = await VersionFixture.CreateAsync();
        string root = await fixture.CommitAsync("root");
        await AssertHandoffAsync(await fixture.HandoffAsync(new EventIdentity("pull_request", "main", "refs/pull/1/head") { Sha = root }, new(), "0.0.0-1"));
        await fixture.GitAsync("tag", "v2.4.7");
        await fixture.CommitAsync("+semver: minor");
        EventIdentity identity = await fixture.MainIdentityAsync();
        await AssertHandoffAsync(await fixture.HandoffAsync(identity, new(), "2.5.0"));
        await AssertFailureAsync(await fixture.HandoffAsync(identity with { Sha = new string('a', 40) }, new(), null), 2, "identity");
        string shallow = await fixture.CloneShallowAsync();
        await AssertFailureAsync(await fixture.HandoffAsync(identity with { Sha = await fixture.GitAsync("-C", shallow, "rev-parse", "HEAD") }, new() { WorkingDirectory = shallow }, null), 1, "history");
        ProcessResult snapshot = await fixture.HandoffAsync(identity, new() { Fault = "snapshot" }, null);
        await Assert.That(snapshot.ExitCode).IsEqualTo(1);
        await Assert.That(snapshot.StandardOutput).IsEmpty();
        await Assert.That(snapshot.StandardError).IsEmpty();
    }

    private static string FindResolver()
    {
        for (DirectoryInfo? directory = new(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
        {
            if (File.Exists(Path.Combine(directory.FullName, "dotnet-deck.slnx")))
            {
                string resolver = Path.Combine(directory.FullName, "ci", "woodpecker", "version.sh");
                return File.Exists(resolver) ? resolver : throw new FileNotFoundException("Missing Woodpecker version resolver", resolver);
            }
        }

        throw new DirectoryNotFoundException("Cannot locate dotnet-deck.slnx");
    }

    private static async Task<ProcessResult> RunProcessAsync(ProcessStartInfo startInfo, byte[]? standardInput, Func<Process, CancellationToken, Task>? onStarted)
    {
        startInfo.UseShellExecute = false;
        startInfo.RedirectStandardInput = true;
        startInfo.RedirectStandardOutput = true;
        startInfo.RedirectStandardError = true;
        using var process = new Process { StartInfo = startInfo };
        using var watchdog = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        if (!process.Start())
        {
            throw new InvalidOperationException($"Could not start fixture process {startInfo.FileName}");
        }

        try
        {
            Task<byte[]> output = ReadBytesAsync(process.StandardOutput.BaseStream, watchdog.Token);
            Task<byte[]> error = ReadBytesAsync(process.StandardError.BaseStream, watchdog.Token);
            Task input = WriteInputAsync(process.StandardInput.BaseStream, standardInput, watchdog.Token);
            if (onStarted is not null)
            {
                await onStarted(process, watchdog.Token);
            }

            await Task.WhenAll(input, process.WaitForExitAsync(watchdog.Token), output, error).WaitAsync(watchdog.Token);
            return new(process.ExitCode, await output, await error);
        }
        catch
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
            }

            process.StandardInput.Close();
            process.StandardOutput.Close();
            process.StandardError.Close();
            await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(5));
            throw;
        }
    }

    private static async Task<byte[]> ReadBytesAsync(Stream stream, CancellationToken cancellationToken)
    {
        using var buffer = new MemoryStream();
        await stream.CopyToAsync(buffer, cancellationToken);
        return buffer.ToArray();
    }

    private static async Task WriteInputAsync(Stream stream, byte[]? input, CancellationToken cancellationToken)
    {
        try
        {
            if (input is not null)
            {
                await stream.WriteAsync(input, cancellationToken);
            }
        }
        finally
        {
            stream.Close();
        }
    }

    private static async Task AssertVersionAsync(ProcessResult result, string version)
    {
        await Assert.That(result.ExitCode).IsEqualTo(0);
        await Assert.That(result.StandardOutput.AsSpan().SequenceEqual(Encoding.ASCII.GetBytes(version + "\n"))).IsTrue();
        await Assert.That(result.StandardError.AsSpan().SequenceEqual(Encoding.ASCII.GetBytes(SuccessDiagnostic))).IsTrue();
    }

    private static async Task AssertHandoffAsync(ProcessResult result)
    {
        await Assert.That(result.ExitCode).IsEqualTo(0);
        await Assert.That(result.StandardOutput).IsEmpty();
        await Assert.That(result.StandardError.AsSpan().SequenceEqual(Encoding.ASCII.GetBytes(SuccessDiagnostic))).IsTrue();
    }

    private static async Task AssertFailureAsync(ProcessResult result, int exitCode, string reason)
    {
        await Assert.That(result.ExitCode).IsEqualTo(exitCode);
        await Assert.That(result.StandardOutput).IsEmpty();
        await Assert.That(result.StandardError.AsSpan().SequenceEqual(Encoding.ASCII.GetBytes($"netdeck_version result=failed reason={reason}\n"))).IsTrue();
    }

    private sealed record EventIdentity(string? Event, string? Branch, string? Ref)
    {
        public string? Sha { get; init; }
    }

    private sealed record ProcessResult(int ExitCode, byte[] StandardOutput, byte[] StandardError);

    private sealed record GitReply(string[] Arguments, byte[] StandardOutput);

    private sealed class ResolverInvocation
    {
        public string[] Arguments { get; init; } = [];
        public string? WorkingDirectory { get; init; }
        public GitReply? Reply { get; init; }
        public string? Fault { get; init; }
        public bool AuditGit { get; init; }
    }

    private sealed class VersionFixture : IAsyncDisposable
    {
        private readonly string _resolver;
        private readonly string _git;
        private readonly string _home;
        private readonly string _template;
        private readonly string _hooks;

        private VersionFixture(string root, string resolver, string git)
        {
            Root = root;
            _resolver = resolver;
            _git = git;
            Repository = Path.Combine(root, "repo");
            _home = Path.Combine(root, "home");
            _template = Path.Combine(root, "template");
            _hooks = Path.Combine(root, "hooks");
        }

        public string Root { get; }
        public string Repository { get; }

        public static async Task<VersionFixture> CreateAsync()
        {
            if (!OperatingSystem.IsLinux())
            {
                TUnit.Core.Skip.Test("Woodpecker version history requires Linux.");
            }

            string resolver = FindResolver();
            string tempParent = Path.GetTempPath();
            if (tempParent.IndexOfAny([':', '\r', '\n']) >= 0)
            {
                throw new InvalidOperationException("Unsafe temporary path for version fixture");
            }

            string canonicalCheckout = await CanonicalAsync(Path.GetDirectoryName(Path.GetDirectoryName(Path.GetDirectoryName(resolver)))!);
            string canonicalTemp = await CanonicalAsync(tempParent);
            if (canonicalTemp == canonicalCheckout || canonicalTemp.StartsWith(canonicalCheckout + Path.DirectorySeparatorChar, StringComparison.Ordinal))
            {
                throw new InvalidOperationException("Temporary directory must be outside the checkout");
            }

            for (DirectoryInfo? parent = new(canonicalTemp); parent is not null; parent = parent.Parent)
            {
                if (File.Exists(Path.Combine(parent.FullName, ".git")) || Directory.Exists(Path.Combine(parent.FullName, ".git")))
                {
                    throw new InvalidOperationException("Temporary parent belongs to a Git worktree");
                }
            }

            string git = File.Exists("/usr/bin/git") ? "/usr/bin/git" : "/bin/git";
            if (!File.Exists(git) || !File.Exists("/usr/bin/timeout"))
            {
                throw new FileNotFoundException("Version fixture requires Git and GNU timeout");
            }

            string root = Directory.CreateTempSubdirectory("netdeck-version-").FullName;
            var fixture = new VersionFixture(root, resolver, git);
            try
            {
                foreach (string directory in new[] { fixture.Repository, fixture._home, fixture._template, fixture._hooks, Path.Combine(root, "nonrepo") })
                {
                    Directory.CreateDirectory(directory);
                }

                await fixture.GitAsync("init", "-q", "--initial-branch=main", "--object-format=sha1", "--template=" + fixture._template);
                foreach ((string key, string value) in new[]
                {
                    ("user.name", "CI Fixture"), ("user.email", "fixture@example.invalid"),
                    ("core.hooksPath", fixture._hooks), ("core.autocrlf", "false"),
                    ("commit.gpgSign", "false"), ("tag.gpgSign", "false"),
                    ("advice.nestedTag", "false"), ("gc.auto", "0")
                })
                {
                    await fixture.GitAsync("config", key, value);
                }

                return fixture;
            }
            catch
            {
                await fixture.DisposeAsync();
                throw;
            }
        }

        private static async Task<string> CanonicalAsync(string path)
        {
            var start = Start("/usr/bin/realpath", "/");
            start.ArgumentList.Add(path);
            ProcessResult result = await RunProcessAsync(start, null, null);
            if (result.ExitCode != 0)
            {
                throw new InvalidOperationException("Cannot canonicalize fixture path");
            }

            return Encoding.UTF8.GetString(result.StandardOutput).TrimEnd('\n');
        }

        private static ProcessStartInfo Start(string executable, string workingDirectory)
        {
            var start = new ProcessStartInfo(executable) { WorkingDirectory = workingDirectory };
            start.Environment.Clear();
            start.Environment["PATH"] = SystemPath;
            start.Environment["LC_ALL"] = "C";
            return start;
        }

        private ProcessStartInfo GitStart(string workingDirectory)
        {
            ProcessStartInfo start = Start(_git, workingDirectory);
            start.Environment["HOME"] = _home;
            start.Environment["GIT_CONFIG_NOSYSTEM"] = "1";
            start.Environment["GIT_CONFIG_GLOBAL"] = "/dev/null";
            start.Environment["GIT_TERMINAL_PROMPT"] = "0";
            start.Environment["GIT_ALLOW_PROTOCOL"] = "file";
            start.Environment["GIT_AUTHOR_DATE"] = "2000-01-01T00:00:00Z";
            start.Environment["GIT_COMMITTER_DATE"] = "2000-01-01T00:00:00Z";
            return start;
        }

        public async Task<ProcessResult> GitBytesAsync(string[] arguments, byte[]? standardInput)
        {
            ProcessStartInfo start = GitStart(Repository);
            foreach (string argument in arguments)
            {
                start.ArgumentList.Add(argument);
            }

            return await RunProcessAsync(start, standardInput, null);
        }

        public async Task<string> GitAsync(params string[] arguments)
        {
            ProcessResult result = await GitBytesAsync(arguments, null);
            if (result.ExitCode != 0 || result.StandardError.Length != 0)
            {
                throw new InvalidOperationException($"Fixture Git failed ({string.Join(' ', arguments)}): {Encoding.UTF8.GetString(result.StandardError)}");
            }

            return Encoding.UTF8.GetString(result.StandardOutput).TrimEnd('\n');
        }

        public async Task<string> CommitAsync(string message)
        {
            await GitAsync("commit", "-q", "--allow-empty", "--cleanup=verbatim", "-m", message);
            return await GitAsync("rev-parse", "HEAD");
        }

        public async Task<string> RawCommitAsync(string parent, string tree, byte[] message)
        {
            byte[] header = Encoding.ASCII.GetBytes($"tree {tree}\nparent {parent}\nauthor Fixture <fixture@example.invalid> 946684800 +0000\ncommitter Fixture <fixture@example.invalid> 946684800 +0000\n\n");
            ProcessResult result = await GitBytesAsync(["hash-object", "--literally", "-t", "commit", "-w", "--stdin"], [.. header, .. message]);
            if (result.ExitCode != 0)
            {
                throw new InvalidOperationException("Failed to construct fixture commit");
            }

            string oid = Encoding.ASCII.GetString(result.StandardOutput).TrimEnd('\n');
            await GitAsync("reset", "-q", "--hard", oid);
            return oid;
        }

        public async Task<string> CloneShallowAsync()
        {
            string clone = Path.Combine(Root, "shallow");
            ProcessStartInfo start = GitStart(Root);
            foreach (string arg in new[] { "clone", "-q", "--depth=1", "--no-local", "--template=" + _template, new Uri(Repository + Path.DirectorySeparatorChar).AbsoluteUri, clone })
            {
                start.ArgumentList.Add(arg);
            }

            ProcessResult result = await RunProcessAsync(start, null, null);
            if (result.ExitCode != 0)
            {
                throw new InvalidOperationException("Could not construct shallow fixture clone: " + Encoding.UTF8.GetString(result.StandardError));
            }

            return clone;
        }

        public async Task<EventIdentity> MainIdentityAsync() => new("push", "main", "refs/heads/main") { Sha = await GitAsync("rev-parse", "HEAD") };

        public async Task<ProcessResult> MainAsync(ResolverInvocation? invocation = null) => await ResolveAsync(await MainIdentityAsync(), invocation ?? new());

        public async Task<ProcessResult> PrAsync() => await ResolveAsync(new("pull_request", "main", "refs/pull/1/head") { Sha = await GitAsync("rev-parse", "HEAD") }, new());

        public Task<ProcessResult> ResolveAsync(EventIdentity identity, ResolverInvocation invocation) => InvokeAsync(identity, invocation, (false, null));

        public Task<ProcessResult> HandoffAsync(EventIdentity identity, ResolverInvocation invocation, string? expectedVersion) => InvokeAsync(identity, invocation, (true, expectedVersion));

        private async Task<ProcessResult> InvokeAsync(EventIdentity identity, ResolverInvocation invocation, (bool Handoff, string? ExpectedVersion) mode)
        {
            bool handoff = mode.Handoff;
            string? expectedVersion = mode.ExpectedVersion;
            string directory = Directory.CreateDirectory(Path.Combine(Root, "invocation-" + Guid.NewGuid().ToString("N", CultureInfo.InvariantCulture))).FullName;
            string scratch = Path.Combine(directory, "scratch");
            Directory.CreateDirectory(scratch);
            string receipt = Path.Combine(directory, "receipt");
            string audit = Path.Combine(directory, "audit");
            bool proxy = invocation.Reply is not null || invocation.Fault is not null || invocation.AuditGit || handoff;
            if (proxy)
            {
                await WriteProxyAsync(directory, invocation, handoff);
            }

            ProcessStartInfo start = Start(handoff ? "/bin/sh" : "/bin/bash", invocation.WorkingDirectory ?? Repository);
            start.Environment["TMPDIR"] = scratch;
            start.Environment["PATH"] = proxy ? directory + ":" + SystemPath : SystemPath;
            SetIdentity(start, identity);
            if (handoff)
            {
                start.ArgumentList.Add("-c");
                start.ArgumentList.Add(invocation.Fault == "snapshot"
                    ? "snapshot() { return 1; }; snapshot || exit \"$?\"; version=$(/bin/bash \"$1\") || exit \"$?\"; build() { printf '%s' \"$1\" > \"$2\"; }; build \"$version\" \"$2\""
                    : "version=$(/bin/bash \"$1\") || exit \"$?\"; build() { printf '%s' \"$1\" > \"$2\"; }; build \"$version\" \"$2\"");
                start.ArgumentList.Add("version-consumer");
                start.ArgumentList.Add(_resolver);
                start.ArgumentList.Add(receipt);
                if (invocation.Fault != "snapshot")
                {
                    start.Environment["SECRET_SENTINEL"] = "synthetic-secret";
                    start.Environment["GIT_CONFIG_COUNT"] = "1";
                    start.Environment["GIT_CONFIG_KEY_0"] = "core.bare";
                    start.Environment["GIT_CONFIG_VALUE_0"] = "true";
                    start.Environment["GIT_OBJECT_DIRECTORY"] = Path.Combine(Root, "missing-object-dir");
                }
            }
            else if (invocation.Fault == "output-error")
            {
                start.ArgumentList.Add("-c");
                start.ArgumentList.Add("exec /bin/bash \"$1\" > /dev/full");
                start.ArgumentList.Add("version-output-test");
                start.ArgumentList.Add(_resolver);
            }
            else
            {
                start.ArgumentList.Add(_resolver);
                foreach (string argument in invocation.Arguments)
                {
                    start.ArgumentList.Add(argument);
                }
            }

            try
            {
                ProcessResult result = await RunProcessAsync(start, null, invocation.Fault == "canceled"
                    ? async (process, token) =>
                    {
                        await WaitForMarkerAsync(Path.Combine(directory, "git-ready"), token);
                        ProcessStartInfo signal = Start("/bin/bash", Root);
                        signal.ArgumentList.Add("-c");
                        signal.ArgumentList.Add("kill -TERM -- \"$1\"");
                        signal.ArgumentList.Add("version-signal");
                        signal.ArgumentList.Add(process.Id.ToString(CultureInfo.InvariantCulture));
                        if ((await RunProcessAsync(signal, null, null)).ExitCode != 0)
                        {
                            throw new InvalidOperationException("Could not signal owned version resolver");
                        }
                    }
                    : null);
                if (invocation.Reply is not null || invocation.Fault is "fail" or "warning" or "scratch-write" or "deadline" or "canceled")
                {
                    await Assert.That(File.Exists(Path.Combine(directory, "matched"))).IsTrue();
                }

                if (invocation.AuditGit || handoff)
                {
                    bool expectedAudit = handoff ? invocation.Fault != "snapshot" : IsGitEligible(identity, invocation);

                    await Assert.That(File.Exists(audit) && new FileInfo(audit).Length > 0).IsEqualTo(expectedAudit);
                }

                if (handoff)
                {
                    await Assert.That(File.Exists(receipt)).IsEqualTo(expectedVersion is not null);
                    if (expectedVersion is not null)
                    {
                        await Assert.That((await File.ReadAllBytesAsync(receipt)).AsSpan().SequenceEqual(Encoding.ASCII.GetBytes(expectedVersion))).IsTrue();
                    }
                }

                if (invocation.Fault is "deadline" or "canceled")
                {
                    await Assert.That(Directory.EnumerateFileSystemEntries(scratch).Any()).IsFalse();
                    await Assert.That(File.Exists(Path.Combine(directory, "git-ready"))).IsTrue();
                    await Assert.That(File.Exists(Path.Combine(directory, "timeout-ready"))).IsTrue();
                }

                return result;
            }
            finally
            {
                await CheckOwnedProcessesAsync(directory);
                Directory.Delete(directory, recursive: true);
            }
        }

        private static bool IsGitEligible(EventIdentity identity, ResolverInvocation invocation)
        {
            string? sha = identity.Sha;
            bool validSha = sha is { Length: 40 } && sha.Any(character => character != '0') &&
                sha.All(character => character is >= '0' and <= '9' or >= 'a' and <= 'f');
            bool main = identity.Event == "push" && identity.Branch == "main" && identity.Ref == "refs/heads/main";
            bool pr = identity.Event == "pull_request" && !string.IsNullOrEmpty(identity.Branch) &&
                identity.Ref is not null && System.Text.RegularExpressions.Regex.IsMatch(identity.Ref, @"\Arefs/pull/[1-9][0-9]*/head\z");
            return validSha && invocation.Arguments.Length == 0 && (main || pr);
        }

        private static void SetIdentity(ProcessStartInfo start, EventIdentity identity)
        {
            foreach ((string key, string? value) in new[]
            {
                ("CI_PIPELINE_EVENT", identity.Event), ("CI_COMMIT_BRANCH", identity.Branch),
                ("CI_COMMIT_REF", identity.Ref), ("CI_COMMIT_SHA", identity.Sha)
            })
            {
                if (value is not null)
                {
                    start.Environment[key] = value;
                }
            }
        }

        private async Task WriteProxyAsync(string directory, ResolverInvocation invocation, bool handoff)
        {
            if (!OperatingSystem.IsLinux())
            {
                throw new PlatformNotSupportedException("Version proxy requires Linux");
            }
            string proxy = Path.Combine(directory, "git");
            byte[] arguments = invocation.Reply is null ? [] : Encoding.UTF8.GetBytes(string.Join('\0', invocation.Reply.Arguments) + "\0");
            await File.WriteAllBytesAsync(Path.Combine(directory, "expected"), arguments);
            await File.WriteAllBytesAsync(Path.Combine(directory, "payload"), invocation.Reply?.StandardOutput ?? []);
            string mode = invocation.Fault ?? (handoff ? "handoff" : invocation.AuditGit ? "audit" : "reply");
            await File.WriteAllTextAsync(Path.Combine(directory, "mode"), mode);
            string script = """
                #!/bin/bash
                set -u
                dir=${BASH_SOURCE[0]%/*}
                mode=$(<"$dir/mode")
                if [[ $mode == handoff || $mode == scratch-write ]]; then
                    [[ ! ${SECRET_SENTINEL+x} && ! ${GIT_CONFIG_COUNT+x} && ! ${GIT_OBJECT_DIRECTORY+x} && ! ${HOME+x} ]] || exit 2
                    case $1 in rev-parse|config|rev-list|for-each-ref|cat-file) ;; *) exit 3;; esac
                fi
                printf '%s\n' "$1" >> "$dir/audit"
                if [[ $mode == fail ]]; then : > "$dir/matched"; echo 'secret sentinel' >&2; exit 1; fi
                if [[ $mode == warning ]]; then : > "$dir/matched"; echo 'secret sentinel' >&2; fi
                if [[ $mode == scratch-write && $1 == for-each-ref ]]; then
                    scratch=$(dirname "$(readlink /proc/self/fd/2)")
                    [[ $scratch == "$dir/scratch"/* && ${scratch##*/} != scratch ]] || exit 7
                    ln -s /dev/full "$scratch/requests" || exit 7
                    : > "$dir/matched"
                fi
                if [[ ( $mode == deadline || $mode == canceled ) && $1 == cat-file && $2 == --batch ]]; then
                    : > "$dir/matched"
                    stat=$(<"/proc/$$/stat")
                    rest=${stat##*) }
                    set -- $rest
                    printf '%s %s\n' "$$" "${20}" > "$dir/git-ready.tmp"
                    mv "$dir/git-ready.tmp" "$dir/git-ready"
                    exec < "$dir/unwritten-fifo"
                    exit 9
                fi
                if [[ -s $dir/expected ]] && printf '%s\0' "$@" | cmp -s - "$dir/expected"; then
                    : > "$dir/matched"
                    if [[ $1 == cat-file ]]; then cat > /dev/null; fi
                    cat "$dir/payload"
                    exit 0
                fi
                exec REAL_GIT "$@"
                """.Replace("REAL_GIT", _git, StringComparison.Ordinal);
            await File.WriteAllTextAsync(proxy, script);
            File.SetUnixFileMode(proxy, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            if (invocation.Fault is "deadline" or "canceled")
            {
                string timeout = """
                    #!/bin/bash
                    dir=${BASH_SOURCE[0]%/*}
                    [[ $1 == --signal=TERM && $2 == --kill-after=1s && $3 == 120s ]] || exit 99
                    stat=$(<"/proc/$$/stat")
                    rest=${stat##*) }
                    set -- $rest
                    printf '%s %s\n' "$$" "${20}" > "$dir/timeout-ready.tmp"
                    mv "$dir/timeout-ready.tmp" "$dir/timeout-ready"
                    shift 3
                    exec /usr/bin/timeout --signal=TERM --kill-after=1s DURATION "$@"
                    """.Replace("DURATION", invocation.Fault == "deadline" ? "3s" : "120s", StringComparison.Ordinal);
                // The positional arguments must be shifted before reading /proc state; preserve them explicitly.
                timeout = timeout.Replace("stat=$(<\"/proc/$$/stat\")", "arguments=(\"$@\"); stat=$(<\"/proc/$$/stat\")", StringComparison.Ordinal)
                    .Replace("shift 3\nexec /usr/bin/timeout", "set -- \"${arguments[@]:3}\"\nexec /usr/bin/timeout", StringComparison.Ordinal);
                string path = Path.Combine(directory, "timeout");
                await File.WriteAllTextAsync(path, timeout);
                File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
                ProcessStartInfo fifo = Start("/usr/bin/mkfifo", Root);
                fifo.ArgumentList.Add(Path.Combine(directory, "unwritten-fifo"));
                if ((await RunProcessAsync(fifo, null, null)).ExitCode != 0)
                {
                    throw new InvalidOperationException("Could not construct version FIFO");
                }
            }
        }

        private static async Task WaitForMarkerAsync(string path, CancellationToken token)
        {
            using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(20));
            while (!File.Exists(path) && await timer.WaitForNextTickAsync(token))
            {
            }
        }

        private static async Task CheckOwnedProcessesAsync(string directory)
        {
            foreach (string name in new[] { "git-ready", "timeout-ready" })
            {
                string marker = Path.Combine(directory, name);
                if (!File.Exists(marker))
                {
                    continue;
                }

                string[] fields = (await File.ReadAllTextAsync(marker)).Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
                int pid = int.Parse(fields[0], CultureInfo.InvariantCulture);
                string start = fields[1];
                using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(20));
                using var bound = new CancellationTokenSource(TimeSpan.FromSeconds(5));
                while (IsMatchingLiveProcess(pid, start) && await timer.WaitForNextTickAsync(bound.Token))
                {
                }

                if (IsMatchingLiveProcess(pid, start))
                {
                    Process.GetProcessById(pid).Kill();
                    throw new InvalidOperationException($"Fixture process {name} survived resolver completion");
                }
            }
        }

        private static bool IsMatchingLiveProcess(int pid, string start)
        {
            string path = $"/proc/{pid}/stat";
            if (!File.Exists(path))
            {
                return false;
            }

            string stat = File.ReadAllText(path);
            string[] fields = stat[(stat.LastIndexOf(')') + 2)..].Split(' ', StringSplitOptions.RemoveEmptyEntries);
            return fields[19] == start && fields[0] != "Z";
        }

        public ValueTask DisposeAsync()
        {
            Directory.Delete(Root, recursive: true);
            return ValueTask.CompletedTask;
        }
    }
}
