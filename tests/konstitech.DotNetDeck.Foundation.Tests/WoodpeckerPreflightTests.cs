using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using Woodpecker.Preflight;

namespace konstitech.DotNetDeck.Foundation.Tests;

public class WoodpeckerPreflightTests
{
    private const string Success = "woodpecker-preflight: OK (configuration only; no services started)\n";
    private const string Usage = "usage: woodpecker-preflight --env-file ENV_FILE\n";
    private const string Marker = "DO_NOT_ECHO_SYNTHETIC_SECRET";

    [Test]
    public async Task AcceptsValidConfigWithoutStartingServices()
    {
        if (!OperatingSystem.IsLinux()) return;
        using var fixture = new Fixture();
        var result = await fixture.Run();
        await AssertResult(result, 0, Success, string.Empty);
        var expected = new[] { "compose", "--project-directory", fixture.Directory, "--env-file", fixture.EnvFile, "-f", Path.Combine(fixture.Directory, "compose.yaml"), "config", "--format", "json" };
        await Assert.That(File.ReadAllLines(fixture.Arguments)).IsEquivalentTo(expected);
        var environment = File.ReadAllLines(fixture.ChildEnvironment);
        await Assert.That(environment.Any(line => line.StartsWith("WOODPECKER_", StringComparison.OrdinalIgnoreCase))).IsFalse();
        await Assert.That(environment).Contains("COMPOSE_DISABLE_ENV_FILE=1");
        await Assert.That(environment).Contains("UNRELATED_SENTINEL=retained");
    }

    [Test]
    public async Task RejectsInvalidInvocationAndHandlesHelp()
    {
        if (!OperatingSystem.IsLinux()) return;
        using var fixture = new Fixture();
        var required = "woodpecker-preflight: error: --env-file is required and positional arguments are not accepted\n";
        foreach (var args in new[] { Array.Empty<string>(), new[] { "--env-file=" }, new[] { "positional" }, new[] { "--env-file", fixture.EnvFile, "positional" }, new[] { "--", "--env-file", fixture.EnvFile } })
        {
            await AssertResult(await fixture.Run(args), 2, string.Empty, Usage + required);
            await Assert.That(File.Exists(fixture.Arguments)).IsFalse();
        }
        await AssertResult(await fixture.Run(["--unknown"]), 2, string.Empty, "flag provided but not defined: -unknown\n" + Usage);
        await AssertResult(await fixture.Run(["--env-file"]), 2, string.Empty, "flag needs an argument: -env-file\n" + Usage);
        foreach (var help in new[] { "-h", "--h", "-help", "--help=ignored" })
        {
            await AssertResult(await fixture.Run([help]), 0, string.Empty, Usage);
        }
        await Assert.That(File.Exists(fixture.Arguments)).IsFalse();
        await AssertResult(await fixture.Run(["--env-file", "missing", "--env-file", fixture.EnvFile]), 0, Success, string.Empty);
    }

    [Test]
    public async Task RejectsBadComposeResults()
    {
        if (!OperatingSystem.IsLinux()) return;
        using var fixture = new Fixture();
        fixture.Failure = true;
        await AssertResult(await fixture.Run(), 1, string.Empty, "woodpecker-preflight: Compose rendering failed; check Docker Compose, public options and secret files\n");
        fixture.Failure = false;
        foreach (var json in new[] { Marker, "/*" + Marker + "*/{}" })
        {
            fixture.Json = json;
            await AssertResult(await fixture.Run(), 1, string.Empty, "woodpecker-preflight: Compose returned invalid JSON\n");
        }
        foreach (var json in new[] { "null", "[]", "{}", "{\"services\":[]}" })
        {
            fixture.Json = json;
            await AssertResult(await fixture.Run(), 1, string.Empty, "woodpecker-preflight: invalid rendered configuration\n");
        }
    }

    [Test]
    public async Task UsesLastDuplicateJsonProperty()
    {
        if (!OperatingSystem.IsLinux()) return;
        using var fixture = new Fixture();
        fixture.Json = fixture.Json.Replace("\"WOODPECKER_HOST\":\"https://ci.invalid\"", "\"WOODPECKER_HOST\":\"http://" + Marker + ".invalid\",\"WOODPECKER_HOST\":\"https://ci.invalid\"", StringComparison.Ordinal);
        await AssertResult(await fixture.Run(), 0, Success, string.Empty);
        fixture.Json = fixture.Json.Replace("\"WOODPECKER_HOST\":\"http://" + Marker + ".invalid\",\"WOODPECKER_HOST\":\"https://ci.invalid\"", "\"WOODPECKER_HOST\":\"https://ci.invalid\",\"WOODPECKER_HOST\":\"http://" + Marker + ".invalid\"", StringComparison.Ordinal);
        await AssertResult(await fixture.Run(), 1, string.Empty, "woodpecker-preflight: invalid WOODPECKER_HOST: use a real HTTPS origin without a path\n");
    }

    [Test]
    public async Task RejectsJsonCommentsAndTrailingCommasBeforeValidation()
    {
        if (!OperatingSystem.IsLinux()) return;
        using var fixture = new Fixture();
        foreach (var json in new[] { "{\"services\":{\"woodpecker-server\":{\"environment\":{\"WOODPECKER_HOST\":\"http://" + Marker + ".invalid\"/*" + Marker + "*/}}}}", "{\"services\":{\"woodpecker-server\":{\"environment\":{\"WOODPECKER_HOST\":\"http://" + Marker + ".invalid\",}}}}" })
        {
            fixture.Json = json;
            await AssertResult(await fixture.Run(), 1, string.Empty, "woodpecker-preflight: Compose returned invalid JSON\n");
        }
    }

    [Test]
    public async Task ValidatesPublicValues()
    {
        if (!OperatingSystem.IsLinux()) return;
        using var fixture = new Fixture();
        foreach (var (field, values, diagnostic) in new[]
        {
            ("WOODPECKER_HOST", new[] { "http://ci.invalid", "https://ci.invalid/", "https://ci.invalid:0", "https://localhost", "https://127.0.0.1", "https://bad_label.invalid", "https://ci.invalid\\@evil.invalid", "https://" + new string('a', 64) + ".invalid" }, "invalid WOODPECKER_HOST: use a real HTTPS origin without a path"),
            ("WOODPECKER_ADMIN", new[] { "", "-a", "a,b", new string('a', 40) }, "invalid WOODPECKER_ADMIN: use one GitHub login"),
            ("WOODPECKER_GITHUB_CLIENT", new[] { "", " ", "YOUR_ID", "change_me", "example" }, "invalid WOODPECKER_GITHUB_CLIENT: replace the sample client ID"),
        })
        {
            foreach (var value in values)
            {
                fixture.SetPublic(field, value);
                await AssertResult(await fixture.Run(), 1, string.Empty, "woodpecker-preflight: " + diagnostic + "\n");
            }
            fixture.SetPublic(field, field switch { "WOODPECKER_HOST" => "https://ci.invalid", "WOODPECKER_ADMIN" => "verification-user", _ => "verification-client" });
        }
    }

    [Test]
    public async Task ValidatesSecretFiles()
    {
        if (!OperatingSystem.IsLinux() || (GetEffectiveUserId() != 0 && GetEffectiveUserId() != 1000)) return;
        using var fixture = new Fixture();
        await AssertResult(await fixture.Run(), 0, Success, string.Empty);
        foreach (var (content, mode, error) in new[]
        {
            ("", UnixFileMode.UserRead, "invalid secret file"),
            (new string('a', 4097), UnixFileMode.UserRead, "invalid secret file"),
            (" \n", UnixFileMode.UserRead, "invalid github-secret content"),
            ("synthetic-oauth-value", UnixFileMode.UserRead | UnixFileMode.OtherRead, "invalid secret file"),
        })
        {
            fixture.WriteSecret(fixture.GithubSecret, content, mode);
            var result = await fixture.Run();
            await Assert.That(result.ExitCode).IsEqualTo(1);
            await Assert.That(result.Error).StartsWith("woodpecker-preflight: " + error);
            await Assert.That(result.Output).IsEmpty();
        }
        fixture.WriteSecret(fixture.GithubSecret, "synthetic-oauth-value", UnixFileMode.UserRead);
        foreach (var token in new[] { new string('a', 63), new string('g', 64), new string('a', 64) + "\n\n" })
        {
            fixture.WriteSecret(fixture.AgentSecret, token, UnixFileMode.UserRead | UnixFileMode.GroupRead);
            await AssertResult(await fixture.Run(), 1, string.Empty, "woodpecker-preflight: invalid agent-secret content\n");
        }
        File.Delete(fixture.GithubSecret);
        File.CreateSymbolicLink(fixture.GithubSecret, fixture.AgentSecret);
        await AssertResult(await fixture.Run(), 1, string.Empty, "woodpecker-preflight: invalid secret file: check type, owner 1000, mode and size\n");
    }

    [Test]
    public async Task KeepsIndependentInvocationsIsolated()
    {
        if (!OperatingSystem.IsLinux()) return;
        using var valid = new Fixture();
        using var invalid = new Fixture();
        invalid.Json = Marker;
        var results = await Task.WhenAll(valid.Run(), invalid.Run());
        await AssertResult(results[0], 0, Success, string.Empty);
        await AssertResult(results[1], 1, string.Empty, "woodpecker-preflight: Compose returned invalid JSON\n");
    }

    private static async Task AssertResult(Result result, int status, string output, string error)
    {
        await Assert.That(result.ExitCode).IsEqualTo(status);
        await Assert.That(result.Output).IsEqualTo(output);
        await Assert.That(result.Error).IsEqualTo(error);
        await Assert.That(result.Output + result.Error).DoesNotContain(Marker);
        await Assert.That(result.Output + result.Error).DoesNotContain("Exception");
    }

    [DllImport("libc", EntryPoint = "geteuid")]
    private static extern uint GetEffectiveUserId();

    [DllImport("libc", EntryPoint = "getegid")]
    private static extern uint GetEffectiveGroupId();

    [DllImport("libc", EntryPoint = "chown", SetLastError = true, CharSet = CharSet.Ansi)]
    private static extern int ChangeOwner(string path, uint owner, uint group);

    private readonly record struct Result(int ExitCode, string Output, string Error);

    private sealed class Fixture : IDisposable
    {
        private readonly string docker;
        private readonly string jsonFile;
        private readonly uint group;
        private bool disposed;

        internal Fixture()
        {
            Directory = Path.Combine(Path.GetTempPath(), "preflight fixture " + Guid.NewGuid().ToString("N"));
            System.IO.Directory.CreateDirectory(Directory);
            EnvFile = Path.Combine(Directory, "public env");
            GithubSecret = Path.Combine(Directory, "github-secret");
            AgentSecret = Path.Combine(Directory, "agent-secret");
            Arguments = Path.Combine(Directory, "arguments");
            ChildEnvironment = Path.Combine(Directory, "environment");
            docker = Path.Combine(Directory, "fake docker");
            jsonFile = Path.Combine(Directory, "rendered.json");
            group = GetEffectiveUserId() == 0 ? 1000u : GetEffectiveGroupId();
            File.WriteAllText(EnvFile, "");
            File.WriteAllText(Path.Combine(Directory, "compose.yaml"), "services: {}\n");
            File.WriteAllText(docker, "#!/bin/sh\nprintf '%s\\n' \"$@\" > \"$FIXTURE_ARGS\"\nenv > \"$FIXTURE_ENV\"\nif [ \"$FIXTURE_FAIL\" = 1 ]; then echo " + Marker + " >&2; exit 1; fi\n/bin/cat \"$FIXTURE_JSON\"\n");
            File.SetUnixFileMode(docker, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            WriteSecret(GithubSecret, "synthetic-oauth-value", UnixFileMode.UserRead);
            WriteSecret(AgentSecret, new string('a', 64), UnixFileMode.UserRead | UnixFileMode.GroupRead);
            Json = JsonSerializer.Serialize(new
            {
                services = new Dictionary<string, object>
                {
                    ["woodpecker-server"] = new { environment = new Dictionary<string, string> { ["WOODPECKER_HOST"] = "https://ci.invalid", ["WOODPECKER_ADMIN"] = "verification-user", ["WOODPECKER_GITHUB_CLIENT"] = "verification-client" } },
                    ["woodpecker-agent"] = new { group_add = new[] { group.ToString(System.Globalization.CultureInfo.InvariantCulture) } },
                },
                secrets = new Dictionary<string, object> { ["github-secret"] = new { file = GithubSecret }, ["agent-secret"] = new { file = AgentSecret } },
            });
        }

        internal string Directory { get; }
        internal string EnvFile { get; }
        internal string GithubSecret { get; }
        internal string AgentSecret { get; }
        internal string Arguments { get; }
        internal string ChildEnvironment { get; }
        internal string Json { get; set; }
        internal bool Failure { get; set; }

        internal void SetPublic(string field, string value)
        {
            var root = System.Text.Json.Nodes.JsonNode.Parse(Json)!;
            root["services"]!["woodpecker-server"]!["environment"]![field] = value;
            Json = root.ToJsonString();
        }

        internal void WriteSecret(string path, string content, UnixFileMode mode)
        {
            File.WriteAllText(path, content, new UTF8Encoding(false));
            File.SetUnixFileMode(path, mode);
            if (GetEffectiveUserId() == 0 && ChangeOwner(path, 1000, group) != 0)
            {
                throw new IOException("Cannot create synthetic UID 1000 secret fixture.");
            }
        }

        internal async Task<Result> Run(string[]? args = null)
        {
            File.WriteAllText(jsonFile, Json);
            var child = new Dictionary<string, string>
            {
                ["FIXTURE_JSON"] = jsonFile,
                ["FIXTURE_ARGS"] = Arguments,
                ["FIXTURE_ENV"] = ChildEnvironment,
                ["FIXTURE_FAIL"] = Failure ? "1" : "0",
                ["WOODPECKER_HOST"] = Marker,
                ["woodpecker_admin"] = Marker,
                ["COMPOSE_DISABLE_ENV_FILE"] = "0",
                ["UNRELATED_SENTINEL"] = "retained",
                ["PATH"] = "/usr/bin:/bin",
            };
            using var output = new StringWriter();
            using var error = new StringWriter();
            var status = await Program.RunAsync(args ?? ["--env-file", EnvFile], new ComposeInvocation(Directory, docker, TimeProvider.System) { Environment = child }, (output, error));
            return new Result(status, output.ToString(), error.ToString());
        }

        public void Dispose()
        {
            if (disposed) return;
            disposed = true;
            System.IO.Directory.Delete(Directory, true);
        }
    }
}
