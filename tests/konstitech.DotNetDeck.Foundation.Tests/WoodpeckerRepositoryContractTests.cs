using System.Diagnostics;
using System.Globalization;

namespace konstitech.DotNetDeck.Foundation.Tests;

public class WoodpeckerRepositoryContractTests
{
    private const string LinuxWorkflow = ".woodpecker/linux.yaml";
    private const string Runbook = "docs/woodpecker-linux.md";

    [Test]
    public async Task LinuxWorkflowRetainsPinnedBuildPolicyAsync()
    {
        string text = ReadArtifact(FindRoot(), LinuxWorkflow);
        await AssertLiteralsAsync(text, LinuxWorkflow, ([
            "push", "pull_request", "linux/amd64", "backend: docker", "limit: 1",
            "woodpeckerci/plugin-git:2.12.1@sha256:b8d2401997be68ec25d62bd753fe5d30236e029fe007a5e823177e0e485ae205",
            "ubuntu:24.04@sha256:2198e4c65076e9cb0b3d695219df667c0e3b0072da64ca3c2648aca17dcecaf5",
            "10.0.115", "sha512sum --check --status", "bash ./ci/woodpecker/linux-checks.sh"
        ], true));
        await AssertLiteralsAsync(text, LinuxWorkflow, (["python3"], false));
    }

    [Test]
    public async Task ComposeRetainsSecurityPolicyAsync()
    {
        const string artifact = "devops/woodpecker/compose.yaml";
        string text = ReadArtifact(FindRoot(), artifact);
        await AssertLiteralsAsync(text, artifact, ([
            "netdeck-woodpecker", "woodpecker-server", "woodpecker-agent", "internal: true", "127.0.0.1:8000:8000",
            "woodpeckerci/woodpecker-server:v3.21.0@sha256:54000bd06b022dcac0b8fd987072c43766ed10b7643cf25ad9ff70af51196f08",
            "woodpeckerci/woodpecker-agent:v3.21.0@sha256:9cf65859a977c20b44f27d4a1d69a5d1fcb2dfae21d2f6a08711f2b3cfac4e72",
            "read_only: true", "no-new-privileges:true", "ALL", "server-data:/var/lib/woodpecker",
            "/var/run/docker.sock:/var/run/docker.sock", "WOODPECKER_OPEN: \"false\"",
            "WOODPECKER_GITHUB_SECRET_FILE", "WOODPECKER_AGENT_SECRET_FILE",
            "/run/secrets/github-secret", "/run/secrets/agent-secret", "service_healthy", "6442450944", "200000"
        ], true));
        await AssertLiteralsAsync(text, artifact, ([
            "privileged: true", "network_mode: host", "WOODPECKER_GITHUB_SECRET:", "WOODPECKER_AGENT_SECRET:"
        ], false));
    }

    [Test]
    public async Task RunbookRetainsOperatorSafetyPolicyAsync()
    {
        string root = FindRoot();
        string text = ReadArtifact(root, Runbook);
        await AssertLiteralsAsync(text.ToLowerInvariant(), Runbook, ([
            "operator-only", "root-equivalent", "non-root operator", "group membership", "chmod authority",
            "backup", "restore", "rollback", "numeric-owner", "checksum", "webhook", "approval", "queued"
        ], true));

        string webhook = ReadRunbookSection(text, "## Pinned webhook authentication and secrets", "## Main merge acceptance evidence");
        await AssertLiteralsAsync(webhook, Runbook, ([
            "v3.20.1", "3f1bb0bd0db28e410ad797034d75780116122c91", "/api/hook?access_token=REDACTED", "HS256",
            "Woodpecker v3.20.1 does not configure a GitHub webhook HMAC secret or validate X-Hub-Signature-256."
        ], true));
        await AssertLiteralsAsync(webhook.ToLowerInvariant(), Runbook, ([
            "bearer", "no expiry", "replay", "query string", "oauth client secret", "agent shared secret",
            "backups", "does not guarantee credential rotation"
        ], true));

        string backup = ReadRunbookSection(text, "## Consistent backup and restore", "## Upgrade and rollback");
        await AssertLiteralsAsync(backup, Runbook, ([
            "not a symlink", "chmod 0700 infra/woodpecker/backups", "umask 077", "--numeric-owner",
            "stop woodpecker-agent woodpecker-server"
        ], true));
        await AssertLiteralsAsync(ReadArtifact(root, ".gitignore"), ".gitignore", ([
            "/infra/woodpecker/.env", "/infra/woodpecker/secrets/", "/infra/woodpecker/backups/"
        ], true));
        await AssertLiteralsAsync(ReadArtifact(root, "devops/woodpecker/.env.example"), "devops/woodpecker/.env.example", ([
            "WOODPECKER_HOST=", "WOODPECKER_ADMIN=", "WOODPECKER_GITHUB_CLIENT=", "WOODPECKER_AGENT_SECRET_GID=1000"
        ], true));
        await AssertLiteralsAsync(ReadArtifact(root, "README.md"), "README.md", (["docs/woodpecker-linux.md"], true));
    }

    [Test]
    [Arguments("pull_request", "main", true)]
    [Arguments("pull_request", "feature", true)]
    [Arguments("push", "main", true)]
    [Arguments("push", "feature", false)]
    [Arguments("tag", "", false)]
    [Arguments("pull_request_closed", "main", false)]
    [Arguments("cron", "main", false)]
    [Arguments("manual", "main", false)]
    public async Task LinuxWorkflowSelectsExpectedEventsAsync(string eventName, string branch, bool expectedSelected)
    {
        var alternatives = ParseLinuxRootWhen(ReadArtifact(FindRoot(), LinuxWorkflow));
        bool selected = IsSelected(alternatives, eventName, branch);
        await Assert.That(selected).IsEqualTo(expectedSelected)
            .Because($"{LinuxWorkflow}: event '{eventName}', branch '{branch}', expected {expectedSelected}, actual {selected}");
    }

    [Test]
    public async Task MacOsWorkflowDelegatesToScriptAsync()
    {
        const string workflow = ".woodpecker/macos.yaml";
        const string script = "devops/woodpecker/native-aot-macos.sh";
        string root = FindRoot();
        string text = ReadArtifact(root, workflow);
        const string command = "      - /bin/bash devops/woodpecker/native-aot-macos.sh";
        await Assert.That(ContainsWholeLine(text, command)).IsTrue().Because($"{workflow}: missing complete command line '{command}'");
        await Assert.That(await IsRegularDelegateAsync(Path.Combine(root, script))).IsTrue().Because($"{script}: delegate is not a regular file");
    }

    [Test]
    public async Task WindowsWorkflowDelegatesToScriptAsync()
    {
        const string workflow = ".woodpecker/windows.yaml";
        const string script = "devops/woodpecker/native-aot-windows.ps1";
        string root = FindRoot();
        string text = ReadArtifact(root, workflow);
        foreach (string command in new[]
        {
            "      - '& ./devops/woodpecker/native-aot-windows.ps1 -Mode Build; exit $LASTEXITCODE'",
            "      - '& ./devops/woodpecker/native-aot-windows.ps1 -Mode Verify; exit $LASTEXITCODE'"
        })
            await Assert.That(ContainsWholeLine(text, command)).IsTrue().Because($"{workflow}: missing complete command line '{command}'");
        await Assert.That(await IsRegularDelegateAsync(Path.Combine(root, script))).IsTrue().Because($"{script}: delegate is not a regular file");
    }

    [Test]
    [Arguments("", ".woodpecker/linux.yaml: expected root when alternatives")]
    [Arguments("labels:\nwhen:\n  - event: push\n", ".woodpecker/linux.yaml: expected root when alternatives")]
    [Arguments("when:\n  - event: \n", ".woodpecker/linux.yaml: unsupported event predicate")]
    [Arguments("when:\n  - event: [push]\n", ".woodpecker/linux.yaml: unsupported event predicate")]
    [Arguments("when:\n  - event: push#comment\n", ".woodpecker/linux.yaml: unsupported event predicate")]
    [Arguments("when:\n  - event: push\t\n", ".woodpecker/linux.yaml: unsupported event predicate")]
    [Arguments("when:\n  - event: push\n    branch: \n", ".woodpecker/linux.yaml: unsupported branch predicate")]
    [Arguments("when:\n  - event: push\n    branch: main other\n", ".woodpecker/linux.yaml: unsupported branch predicate")]
    [Arguments("when:\n    branch: main\n", ".woodpecker/linux.yaml: unsupported when structure")]
    [Arguments("when:\n  - event: push\n    branch: main\n    branch: feature\n", ".woodpecker/linux.yaml: unsupported when structure")]
    [Arguments("when:\n  - event: push\n    path: src\n", ".woodpecker/linux.yaml: unsupported when structure")]
    [Arguments("when:\nlabels:\n", ".woodpecker/linux.yaml: expected 2 event alternatives, found 0")]
    [Arguments("when:\n  - event: push\n", ".woodpecker/linux.yaml: expected 2 event alternatives, found 1")]
    [Arguments("when:\n  - event: push\n  - event: pull_request\n  - event: tag\n", ".woodpecker/linux.yaml: expected 2 event alternatives, found 3")]
    public async Task RejectsUnsupportedLinuxRootWhenAsync(string workflow, string expectedMessage)
    {
        var error = Assert.Throws<InvalidDataException>(() => ParseLinuxRootWhen(workflow));
        await Assert.That(error.Message).IsEqualTo(expectedMessage);
    }

    [Test]
    public async Task RejectsMissingOrDirectoryDelegateAsync()
    {
        string root = Path.Combine(Path.GetTempPath(), "woodpecker-delegate-" + Guid.NewGuid().ToString("N", CultureInfo.InvariantCulture));
        Directory.CreateDirectory(root);
        try
        {
            string directory = Path.Combine(root, "directory");
            Directory.CreateDirectory(directory);
            await Assert.That(await IsRegularDelegateAsync(Path.Combine(root, "missing.sh"))).IsFalse();
            await Assert.That(await IsRegularDelegateAsync(directory)).IsFalse();
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    private static string FindRoot()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
            if (File.Exists(Path.Combine(directory.FullName, "dotnet-deck.slnx"))) return directory.FullName;
        throw new DirectoryNotFoundException("Could not locate dotnet-deck.slnx above test output.");
    }

    private static string ReadArtifact(string root, string relativePath) =>
        File.ReadAllText(Path.Combine(root, relativePath)).Replace("\r\n", "\n", StringComparison.Ordinal);

    private static async Task AssertLiteralsAsync(string text, string artifact, (string[] Terms, bool ExpectedPresent) check)
    {
        foreach (string term in check.Terms)
        {
            bool present = text.Contains(term, StringComparison.Ordinal);
            await Assert.That(present).IsEqualTo(check.ExpectedPresent)
                .Because($"{artifact}: {(check.ExpectedPresent ? "missing required" : "contains forbidden")} literal '{term}'");
        }
    }

    private static string ReadRunbookSection(string text, string startHeading, string endHeading)
    {
        string startMarker = startHeading + "\n";
        int start = text.IndexOf(startMarker, StringComparison.Ordinal);
        if (start < 0) throw new InvalidDataException($"{Runbook}: missing section marker '{startMarker}'");
        start += startMarker.Length;
        string endMarker = endHeading + "\n";
        int end = text.IndexOf(endMarker, start, StringComparison.Ordinal);
        if (end < 0) throw new InvalidDataException($"{Runbook}: missing section marker '{endMarker}'");
        return text[start..end];
    }

    private static (string Event, string? Branch)[] ParseLinuxRootWhen(string workflow)
    {
        string[] lines = workflow.Split('\n');
        if (lines[0] != "when:") throw new InvalidDataException($"{LinuxWorkflow}: expected root when alternatives");

        var alternatives = new List<(string Event, string? Branch)>();
        foreach (string line in lines.Skip(1))
        {
            if (line.Length == 0) continue;
            if (line[0] != ' ') break;
            if (line.StartsWith("  - event: ", StringComparison.Ordinal))
            {
                string value = line[11..];
                if (!ValidPredicate(value)) throw new InvalidDataException($"{LinuxWorkflow}: unsupported event predicate");
                alternatives.Add((value, null));
            }
            else if (line.StartsWith("    branch: ", StringComparison.Ordinal))
            {
                if (alternatives.Count == 0 || alternatives[^1].Branch is not null)
                    throw new InvalidDataException($"{LinuxWorkflow}: unsupported when structure");
                string value = line[12..];
                if (!ValidPredicate(value)) throw new InvalidDataException($"{LinuxWorkflow}: unsupported branch predicate");
                var previous = alternatives[^1];
                alternatives[^1] = (previous.Event, value);
            }
            else throw new InvalidDataException($"{LinuxWorkflow}: unsupported when structure");
        }
        if (alternatives.Count != 2)
            throw new InvalidDataException($"{LinuxWorkflow}: expected 2 event alternatives, found {alternatives.Count.ToString(CultureInfo.InvariantCulture)}");
        return [.. alternatives];

        static bool ValidPredicate(string value) => value.Length > 0 && value.IndexOfAny([' ', '[', ']', '{', '}', '#', '\t']) < 0;
    }

    private static bool IsSelected((string Event, string? Branch)[] alternatives, string eventName, string branch) =>
        alternatives.Any(alternative => string.Equals(alternative.Event, eventName, StringComparison.Ordinal)
            && (alternative.Branch is null || string.Equals(alternative.Branch, branch, StringComparison.Ordinal)));

    private static bool ContainsWholeLine(string text, string expectedLine)
    {
        foreach (string line in text.Split('\n'))
            if (string.Equals(line, expectedLine, StringComparison.Ordinal)) return true;
        return false;
    }

    private static async Task<bool> IsRegularDelegateAsync(string absolutePath)
    {
        if (OperatingSystem.IsWindows())
        {
            if (!File.Exists(absolutePath) && !Directory.Exists(absolutePath)) return false;
            var attributes = File.GetAttributes(absolutePath);
            if ((attributes & FileAttributes.ReparsePoint) != 0)
            {
                var target = File.ResolveLinkTarget(absolutePath, true);
                if (target is null) return false;
                attributes = File.GetAttributes(target.FullName);
            }
            return (attributes & (FileAttributes.Directory | FileAttributes.Device | FileAttributes.ReparsePoint)) == 0;
        }

        var info = new ProcessStartInfo("/bin/sh")
        {
            UseShellExecute = false
        };
        info.Environment.Clear();
        info.ArgumentList.Add("-c");
        info.ArgumentList.Add("test -f \"$1\"");
        info.ArgumentList.Add("woodpecker-delegate-stat");
        info.ArgumentList.Add(absolutePath);
        using var process = Process.Start(info) ?? throw new InvalidOperationException($"Delegate metadata probe failed to start: {absolutePath}");
        try
        {
            await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(5));
        }
        catch (TimeoutException)
        {
            if (!process.HasExited) process.Kill();
            try
            {
                await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(5));
            }
            catch (TimeoutException error)
            {
                throw new TimeoutException($"Delegate metadata probe timed out and failed to reap: {absolutePath}", error);
            }
            throw new TimeoutException($"Delegate metadata probe timed out: {absolutePath}");
        }
        return process.ExitCode switch
        {
            0 => true,
            1 => false,
            _ => throw new InvalidOperationException($"Delegate metadata probe failed with status {process.ExitCode}: {absolutePath}")
        };
    }
}
