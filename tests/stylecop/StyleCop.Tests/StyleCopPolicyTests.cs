using System.Diagnostics;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace konstitech.DotNetDeck.StyleCop.Tests;

public class StyleCopPolicyTests
{
    private const string Happy = "namespace Probe; internal static class Example { internal static int Get() => default; }\n";
    private const string Semicolon = "namespace Probe; internal static class Example { internal static int Get() => default ; }\n";
    private const string ValueDefault = "namespace Probe; internal static class Example { internal static int Get() => new int(); }\n";
    private const string Version = "1.2.0-beta.556";
    private static string Root => FindRoot();

    [Test]
    [Arguments("happy")]
    [Arguments("semicolon")]
    [Arguments("default")]
    [Arguments("generated")]
    [Arguments("empty")]
    [Arguments("generated-compiler-error")]
    public async Task CompileProbe(string caseId, CancellationToken cancellationToken)
    {
        using var probe = ProbeWorkspace.Create(Path.GetTempPath(), "stylecop-probe-");
        var source = caseId switch { "semicolon" or "generated" => Semicolon, "default" => ValueDefault, "empty" => "", "generated-compiler-error" => "#error compiler-isolation\n", _ => Happy };
        var fileName = caseId is "generated" or "generated-compiler-error" ? "Probe.g.cs" : "Probe.cs";
        probe.WriteProbe(Root, source, fileName);
        RequireStage(caseId + "-restore", await RunDotNet(probe.Path, ["restore", "Probe.csproj", "--disable-build-servers"], cancellationToken), true);
        var failing = caseId is "semicolon" or "default" or "generated-compiler-error";
        var result = await BuildProbe(probe.Path, cancellationToken);
        var output = RequireStage(caseId, result, !failing);
        var diagnostic = caseId switch { "semicolon" => "SA1002", "default" => "SA1129", "generated-compiler-error" => "CS1029", _ => null };
        if (diagnostic is not null)
        {
            Require(HasDiagnostic(output, fileName, diagnostic), result, (caseId, $"Missing {diagnostic} in {fileName}"));
            Require(!output.StandardOutput.Contains("SA0001", StringComparison.Ordinal), result, (caseId, "Unexpected SA0001"));
        }
        else
        {
            Require(!Regex.IsMatch(output.StandardOutput, @"\bSA[0-9]{4}\b"), result, (caseId, "Unexpected StyleCop diagnostic"));
        }

        RequireNoLoadFailure(caseId, result);
    }

    [Test]
    public async Task ReplaysEffectivePolicy(CancellationToken cancellationToken)
    {
        CheckCentralPin();
        for (var index = 0; index < 2; index++)
        {
            using var probe = ProbeWorkspace.Create(Path.GetTempPath(), "stylecop-replay-");
            probe.WriteProbe(Root, Happy, "Probe.cs");
            RequireStage($"replay-{index}-restore", await RunDotNet(probe.Path, ["restore", "Probe.csproj", "--disable-build-servers"], cancellationToken), true);
            await CheckEffectiveMetadata(Path.Combine(probe.Path, "Probe.csproj"), null, cancellationToken);
            var result = await BuildProbe(probe.Path, cancellationToken);
            RequireStage($"replay-{index}-build", result, true);
            RequireNoLoadFailure($"replay-{index}", result);
        }
    }

    [Test]
    public async Task UnsuppressedSA0001Fails(CancellationToken cancellationToken)
    {
        using var probe = ProbeWorkspace.Create(Path.GetTempPath(), "stylecop-unsuppressed-");
        probe.WriteProbe(Root, Happy, "Probe.cs");
        var props = Path.Combine(probe.Path, "Directory.Build.props");
        var lines = File.ReadAllLines(props).ToList();
        var matches = lines.FindAll(line => line.Trim() == "<NoWarn>$(NoWarn);SA0001</NoWarn>");
        if (matches.Count != 1) throw new InvalidOperationException("SA0001 suppression must appear exactly once.");
        lines.Remove(matches[0]);
        File.WriteAllLines(props, lines);
        RequireStage("unsuppressed-restore", await RunDotNet(probe.Path, ["restore", "Probe.csproj", "--disable-build-servers"], cancellationToken), true);
        var result = await BuildProbe(probe.Path, cancellationToken);
        var output = RequireStage("unsuppressed", result, false);
        var errors = Regex.Matches(output.StandardOutput + output.StandardError, @"\berror\s+([A-Z]{2,}[0-9]+)\b").Select(match => match.Groups[1].Value).Distinct().ToArray();
        Require(errors.SequenceEqual(["SA0001"]), result, ("unsuppressed", "Expected only SA0001 error"));
    }

    [Test]
    public async Task TextIsNotCompiled(CancellationToken cancellationToken)
    {
        using var probe = ProbeWorkspace.Create(Path.GetTempPath(), "stylecop-text-");
        probe.WriteProbe(Root, Happy, "Probe.cs");
        File.WriteAllText(Path.Combine(probe.Path, "Note.txt"), Semicolon);
        RequireStage("text-restore", await RunDotNet(probe.Path, ["restore", "Probe.csproj", "--disable-build-servers"], cancellationToken), true);
        var result = await BuildProbe(probe.Path, cancellationToken);
        var output = RequireStage("text-build", result, true);
        Require(!output.StandardOutput.Contains("SA1002", StringComparison.Ordinal), result, ("text-build", "Text was analyzed"));
        RequireNoLoadFailure("text-build", result);
        var items = RequireStage("text-items", await RunDotNet(probe.Path, ["msbuild", "Probe.csproj", "-nologo", "-getItem:Compile"], cancellationToken), true);
        using var json = JsonDocument.Parse(items.StandardOutput);
        var names = json.RootElement.GetProperty("Items").GetProperty("Compile").EnumerateArray().Select(item => Path.GetFileName(item.GetProperty("Identity").GetString())).ToArray();
        if (!names.Contains("Probe.cs") || names.Contains("Note.txt")) throw new InvalidOperationException("Non-C# source entered Compile items.");
    }

    [Test]
    public async Task EmptyFeedCannotRestoreStyleCop(CancellationToken cancellationToken)
    {
        using var probe = ProbeWorkspace.Create(Path.GetTempPath(), "stylecop-feed-");
        probe.WriteProbe(Root, Happy, "Probe.cs");
        Directory.CreateDirectory(Path.Combine(probe.Path, "empty-feed"));
        Directory.CreateDirectory(Path.Combine(probe.Path, "empty-packages"));
        File.WriteAllText(Path.Combine(probe.Path, "NuGet.Config"), "<configuration><packageSources><clear/><add key=\"empty\" value=\"empty-feed\"/></packageSources><fallbackPackageFolders><clear/></fallbackPackageFolders></configuration>");
        var result = await RunDotNet(probe.Path, ["restore", "Probe.csproj", "--disable-build-servers", "--configfile", "NuGet.Config", "--packages", "empty-packages", "--no-http-cache", "-p:RestoreFallbackFolders=", "-p:NuGetAudit=false"], cancellationToken);
        var output = RequireStage("empty-feed", result, false);
        Require(Regex.IsMatch(output.StandardOutput + output.StandardError, @"(?m)^.*NU1101.*StyleCop\.Analyzers.*$"), result, ("empty-feed", "NU1101 not attributable to StyleCop"));
        if (Directory.Exists(Path.Combine(probe.Path, "bin", "Release"))) throw new InvalidOperationException("Build output exists after restore failure.");
    }

    [Test]
    public async Task InvalidAnalyzerFailsToLoad(CancellationToken cancellationToken)
    {
        using var probe = ProbeWorkspace.Create(Path.GetTempPath(), "stylecop-bad-analyzer-");
        probe.WriteProbe(Root, Happy, "Probe.cs");
        File.WriteAllText(Path.Combine(probe.Path, "Probe.csproj"), "<Project Sdk=\"Microsoft.NET.Sdk\"><ItemGroup><Analyzer Include=\"BrokenAnalyzer.dll\" /></ItemGroup></Project>");
        RequireStage("bad-analyzer-restore", await RunDotNet(probe.Path, ["restore", "Probe.csproj", "--disable-build-servers"], cancellationToken), true);
        File.WriteAllText(Path.Combine(probe.Path, "BrokenAnalyzer.dll"), "not a managed assembly");
        var result = await BuildProbe(probe.Path, cancellationToken);
        var output = RequireStage("bad-analyzer", result, false);
        Require(Regex.IsMatch(output.StandardOutput + output.StandardError, @"(?m)^.*\bCS803[24]\b.*BrokenAnalyzer\.dll.*$"), result, ("bad-analyzer", "Missing analyzer loader diagnostic"));
        Require(!Regex.IsMatch(output.StandardOutput + output.StandardError, @"\bSA(?:1002|1129)\b"), result, ("bad-analyzer", "False positive policy error"));
    }

    [Test]
    public async Task SolutionAndFoundationRemainCompatible(CancellationToken cancellationToken)
    {
        CheckCentralPin();
        var solution = XDocument.Load(Path.Combine(Root, "dotnet-deck.slnx"));
        var paths = solution.Descendants("Project").Select(element => (string?)element.Attribute("Path") ?? "").ToArray();
        var expected = new[] { "Domain", "Application", "Infrastructure", "Tui" }.Select(name => $"src/konstitech.DotNetDeck.{name}/konstitech.DotNetDeck.{name}.csproj")
            .Concat(new[] { "Foundation.Tests", "EditorProbe" }.Select(name => $"tests/konstitech.DotNetDeck.{name}/konstitech.DotNetDeck.{name}.csproj")).ToArray();
        if (paths.Length != 6 || !paths.Order().SequenceEqual(expected.Order())) throw new InvalidOperationException("Six-project solution contract changed.");
        using var artifacts = ProbeWorkspace.Create(Path.Combine(Root, "artifacts"), "stylecop-compat-");
        var path = artifacts.Path;
        RequireStage("compat-restore", await RunDotNet(Root, ["restore", "dotnet-deck.slnx", "--disable-build-servers", "--artifacts-path", path, "-p:Configuration=Release"], cancellationToken), true);
        RequireStage("compat-build", await RunDotNet(Root, ["build", "dotnet-deck.slnx", "-c", "Release", "--no-restore", "--disable-build-servers", "--artifacts-path", path, "-p:UseSharedCompilation=false"], cancellationToken), true);
        foreach (var project in paths) await CheckEffectiveMetadata(Path.Combine(Root, project), path, cancellationToken);
        await CheckFoundationFilter(path, ("FoundationContractTests/*", false), cancellationToken);
        await CheckFoundationFilter(path, ("FoundationArityTests/PolicyDeclarationsRespectArityBoundary", true), cancellationToken);
    }

    private static async Task CheckFoundationFilter(string artifacts, (string Filter, bool ExactlyOne) selection, CancellationToken cancellationToken)
    {
        var result = await RunDotNet(Root, ["run", "--project", "tests/konstitech.DotNetDeck.Foundation.Tests/konstitech.DotNetDeck.Foundation.Tests.csproj", "-c", "Release", "--no-build", "--no-restore", "--artifacts-path", artifacts, "--", "--treenode-filter", "/*/konstitech.DotNetDeck.Foundation.Tests/" + selection.Filter], cancellationToken);
        var output = RequireStage(selection.Filter, result, true);
        var text = output.StandardOutput + output.StandardError;
        var match = Regex.Match(text, @"\bsucceeded\s*:\s*([0-9]+)\b", RegexOptions.IgnoreCase);
        Require(match.Success && int.Parse(match.Groups[1].Value) > 0 && (!selection.ExactlyOne || match.Groups[1].Value == "1") && Regex.IsMatch(text, @"\bfailed\s*:\s*0\b", RegexOptions.IgnoreCase), result, (selection.Filter, "Foundation reported incorrect pass/failure counts"));
    }

    private static Task<StageResult> BuildProbe(string directory, CancellationToken cancellationToken) => RunDotNet(directory, ["build", "Probe.csproj", "-c", "Release", "--no-restore", "--no-incremental", "--disable-build-servers", "-p:UseSharedCompilation=false"], cancellationToken);

    private static async Task<StageResult> RunDotNet(string directory, IReadOnlyList<string> arguments, CancellationToken cancellationToken)
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(120));
        var info = new ProcessStartInfo(Environment.GetEnvironmentVariable("DOTNET_HOST_PATH") is { Length: > 0 } path ? path : "dotnet") { WorkingDirectory = directory };
        foreach (var argument in arguments) info.ArgumentList.Add(argument);
        info.Environment["DOTNET_CLI_UI_LANGUAGE"] = "en-US";
        info.Environment["DOTNET_NOLOGO"] = "1";
        info.Environment["DOTNET_CLI_WORKLOAD_UPDATE_NOTIFY_DISABLE"] = "true";
        info.Environment["MSBUILDDISABLENODEREUSE"] = "1";
        if (arguments.Contains("--artifacts-path")) info.Environment["DefaultItemExcludesInProjectFolder"] = "**/bin/**;**/obj/**";
        return await StageRunner.Run(info, new StageInterruption(cancellationToken, deadline.Token), null);
    }

    private static StageOutput RequireStage(string caseId, StageResult result, bool expectSuccess)
    {
        var expected = expectSuccess ? result.ExitCode == 0 : result.ExitCode is not null and not 0;
        Require(result.Outcome == StageOutcome.Exited && expected, result, (caseId, expectSuccess ? "Expected successful command" : "Expected failing command"));
        Console.WriteLine($"{caseId}: exited exit={result.ExitCode}");
        return result.Output;
    }

    private static void Require(bool condition, StageResult result, (string CaseId, string Reason) context)
    {
        if (!condition) throw new InvalidOperationException($"{context.CaseId}: {context.Reason}; outcome={result.Outcome}, exit={result.ExitCode}\nstdout:\n{result.Output.StandardOutput}\nstderr:\n{result.Output.StandardError}");
    }

    private static void RequireNoLoadFailure(string caseId, StageResult result) => Require(!Regex.IsMatch(result.Output.StandardOutput + result.Output.StandardError, @"\b(?:AD0001|CS8032|CS8034|CS9057)\b"), result, (caseId, "Analyzer load failure"));

    private static bool HasDiagnostic(StageOutput output, string file, string id) => Regex.IsMatch(output.StandardOutput + output.StandardError, @"(?m)^.*" + Regex.Escape(file) + @"(?:\(|:).*\berror " + id + @"\b.*$");

    private static void CheckCentralPin()
    {
        var pins = XDocument.Load(Path.Combine(Root, "Directory.Packages.props")).Descendants("PackageVersion").Where(element => string.Equals((string?)element.Attribute("Include"), "StyleCop.Analyzers", StringComparison.OrdinalIgnoreCase)).ToArray();
        if (pins.Length != 1 || (string?)pins[0].Attribute("Version") != Version) throw new InvalidOperationException("StyleCop central pin differs from 1.2.0-beta.556.");
    }

    private static async Task CheckEffectiveMetadata(string project, string? artifactsPath, CancellationToken cancellationToken)
    {
        var args = new List<string> { "msbuild", project, "-nologo", "-getItem:PackageReference", "-getProperty:EnforceCodeStyleInBuild,TreatWarningsAsErrors,Nullable,Deterministic,ManagePackageVersionsCentrally,ProjectAssetsFile" };
        AddProperties(args, artifactsPath);
        var output = RequireStage(project + "-metadata", await RunDotNet(Path.GetDirectoryName(project)!, args, cancellationToken), true);
        using var document = JsonDocument.Parse(output.StandardOutput);
        var properties = document.RootElement.GetProperty("Properties");
        foreach (var key in new[] { "EnforceCodeStyleInBuild", "TreatWarningsAsErrors", "Deterministic", "ManagePackageVersionsCentrally" })
            if (!string.Equals(properties.GetProperty(key).GetString(), "true", StringComparison.OrdinalIgnoreCase)) throw new InvalidOperationException($"{project}: {key} is disabled.");
        if (!string.Equals(properties.GetProperty("Nullable").GetString(), "enable", StringComparison.OrdinalIgnoreCase)) throw new InvalidOperationException($"{project}: nullable disabled.");
        var refs = document.RootElement.GetProperty("Items").GetProperty("PackageReference").EnumerateArray().Where(item => string.Equals(item.GetProperty("Identity").GetString(), "StyleCop.Analyzers", StringComparison.OrdinalIgnoreCase)).ToArray();
        if (refs.Length != 1 || Value(refs[0], "PrivateAssets") != "all" || Value(refs[0], "IncludeAssets") != "analyzers" || Value(refs[0], "Version") != "" || Value(refs[0], "VersionOverride") != "") throw new InvalidOperationException($"{project}: analyzer-only private package reference invalid.");
        using var assets = JsonDocument.Parse(File.ReadAllText(properties.GetProperty("ProjectAssetsFile").GetString()!));
        var targets = assets.RootElement.GetProperty("targets").EnumerateObject().Where(target => target.Name.Split('/')[0] == "net10.0").ToArray();
        if (targets.Length == 0) throw new InvalidOperationException($"{project}: net10.0 assets absent.");
        foreach (var target in targets) CheckTarget(target.Value, project);
        args = ["msbuild", project, "-nologo", "-t:ResolveLockFileAnalyzers", "-getItem:Analyzer"];
        AddProperties(args, artifactsPath);
        output = RequireStage(project + "-analyzer", await RunDotNet(Path.GetDirectoryName(project)!, args, cancellationToken), true);
        using var analyzers = JsonDocument.Parse(output.StandardOutput);
        if (!analyzers.RootElement.GetProperty("Items").GetProperty("Analyzer").EnumerateArray().Any(item => Path.GetFileName(item.GetProperty("Identity").GetString()) == "StyleCop.Analyzers.dll")) throw new InvalidOperationException($"{project}: resolved StyleCop analyzer absent.");
    }

    private static void CheckTarget(JsonElement target, string project)
    {
        var pins = target.EnumerateObject().Where(item => item.Name.StartsWith("StyleCop.Analyzers/", StringComparison.OrdinalIgnoreCase)).Select(item => item.Name).ToArray();
        if (pins.Length != 1 || !string.Equals(pins[0], "StyleCop.Analyzers/" + Version, StringComparison.OrdinalIgnoreCase)) throw new InvalidOperationException($"{project}: unexpected resolved StyleCop version.");
        foreach (var package in target.EnumerateObject().Where(item => item.Name.StartsWith("StyleCop.", StringComparison.OrdinalIgnoreCase)))
            foreach (var kind in new[] { "compile", "runtime" })
                if (package.Value.TryGetProperty(kind, out var group) && group.EnumerateObject().Any(item => Path.GetFileName(item.Name) != "_._")) throw new InvalidOperationException($"{project}: {package.Name} has {kind} assets.");
    }

    private static string Value(JsonElement element, string property) => element.TryGetProperty(property, out var value) ? value.GetString() ?? "" : "";

    private static void AddProperties(List<string> args, string? artifacts)
    {
        if (artifacts is null) return;
        args.Add("-p:Configuration=Release");
        args.Add("-p:ArtifactsPath=" + artifacts);
    }

    private static string FindRoot()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
            if (File.Exists(Path.Combine(directory.FullName, "dotnet-deck.slnx"))) return directory.FullName;
        throw new DirectoryNotFoundException("dotnet-deck.slnx not found above test executable.");
    }
}
