param([Parameter(Mandatory)][ValidateSet('Build', 'Verify')][string] $Mode)

$ErrorActionPreference = 'Stop'
$rid = 'win-x64'
$expectedRuntimeArchitecture = [System.Runtime.InteropServices.Architecture]::X64
$expectedDeveloperArchitecture = 'x64'
$dotnetCliLanguage = 'en-US'
$dumpbinLanguage = '1033'
$hostRidPattern = '^\s*RID:\s+{0}\s*$' -f [regex]::Escape($rid)
$peMachinePattern = '^8664 machine \(x64\)$'
$peMagicPattern = '^20B magic # \(PE32\+\)$'
$peExecutablePattern = '^Executable$'
$peDllPattern = '^DLL$'
$sdkVersion = '10.0.115'
$solution = 'dotnet-deck.slnx'
$foundationProject = 'tests/konstitech.DotNetDeck.Foundation.Tests/konstitech.DotNetDeck.Foundation.Tests.csproj'
$foundationFilter = '/*/konstitech.DotNetDeck.Foundation.Tests/*/*'
$tuiProject = 'src/konstitech.DotNetDeck.Tui/konstitech.DotNetDeck.Tui.csproj'
$outputDir = 'artifacts/win-x64'
$binary = Join-Path $outputDir 'dotnet-deck.exe'
$smokeArgument = '--ci-smoke'
$smokeExit = 2
$smokeTimeoutMilliseconds = 10000
$smokeDiagnostic = 'NDK001: This initialization build does not accept arguments.'
$phase = if ($Mode -eq 'Build') { 'host' } else { 'verify' }

function Invoke-Checked([string] $FilePath, [string[]] $ArgumentList) {
    & $FilePath @ArgumentList
    if ($LASTEXITCODE -ne 0) { throw "Native command failed: $FilePath" }
}

function Assert-NativeAotSmoke([string] $Path) {
    $start = [System.Diagnostics.ProcessStartInfo]::new()
    $start.FileName = (Resolve-Path -LiteralPath $Path).Path
    $start.UseShellExecute = $false
    $start.RedirectStandardInput = $true
    $start.RedirectStandardOutput = $true
    $start.RedirectStandardError = $true
    $start.ArgumentList.Add($smokeArgument)
    [void] $start.Environment.Remove('DOTNETDECK_OTLP_LOGS_ENDPOINT')
    $process = [System.Diagnostics.Process]::new()
    $process.StartInfo = $start
    try {
        if (-not $process.Start()) { throw 'Smoke process failed to start' }
        $process.StandardInput.Close()
        $stdout = $process.StandardOutput.ReadToEndAsync()
        $stderr = $process.StandardError.ReadToEndAsync()
        if (-not $process.WaitForExit($smokeTimeoutMilliseconds)) {
            $process.Kill($true)
            $process.WaitForExit()
            throw 'Smoke process timed out'
        }
        $stdout.GetAwaiter().GetResult() | Out-Null
        $errorOutput = $stderr.GetAwaiter().GetResult()
        if ($process.ExitCode -ne $smokeExit -or -not $errorOutput.Contains($smokeDiagnostic)) {
            throw 'Smoke result did not match the argument rejection contract'
        }
    }
    finally { $process.Dispose() }
}

try {
    if ($Mode -eq 'Build') {
        $env:DOTNET_NOLOGO = '1'
        $env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'
        $env:GIT_TERMINAL_PROMPT = '0'
        $env:DOTNET_CLI_UI_LANGUAGE = $dotnetCliLanguage
        if (-not $IsWindows -or
            [System.Runtime.InteropServices.RuntimeInformation]::OSArchitecture -ne $expectedRuntimeArchitecture -or
            [System.Runtime.InteropServices.RuntimeInformation]::ProcessArchitecture -ne $expectedRuntimeArchitecture -or
            $env:VSCMD_ARG_HOST_ARCH -ne $expectedDeveloperArchitecture -or $env:VSCMD_ARG_TGT_ARCH -ne $expectedDeveloperArchitecture) {
            throw 'A native Windows x64 developer environment is required'
        }
        if ([string]::IsNullOrWhiteSpace($env:WindowsSdkDir) -or
            [string]::IsNullOrWhiteSpace($env:WindowsSDKVersion) -or
            -not (Test-Path -LiteralPath $env:WindowsSdkDir -PathType Container) -or
            -not (Test-Path -LiteralPath (Join-Path (Join-Path $env:WindowsSdkDir 'Include') $env:WindowsSDKVersion) -PathType Container)) {
            throw 'Windows SDK directory and version are required'
        }
        foreach ($tool in @('cl.exe', 'link.exe', 'dumpbin.exe')) {
            if (-not (Get-Command $tool -CommandType Application -ErrorAction SilentlyContinue)) { throw "Missing tool: $tool" }
        }
        $selectedSdk = @(Invoke-Checked 'dotnet' @('--version'))
        if ($selectedSdk.Count -ne 1 -or $selectedSdk[0].Trim() -cne $sdkVersion) { throw 'Unexpected .NET SDK' }
        $info = @(Invoke-Checked 'dotnet' @('--info'))
        if (-not ($info | Where-Object { $_ -match $hostRidPattern })) { throw 'Unexpected .NET host RID' }
        $phase = 'checkout'
        $inside = @(Invoke-Checked 'git' @('rev-parse', '--is-inside-work-tree'))
        if ($inside.Count -ne 1 -or $inside[0] -cne 'true') { throw 'A Git worktree is required' }
        Invoke-Checked 'git' @('rev-parse', '--verify', 'HEAD')
        $phase = 'restore'
        Invoke-Checked 'dotnet' @('restore', $solution)
        $phase = 'foundation'
        Invoke-Checked 'dotnet' @('run', '--project', $foundationProject, '-c', 'Release', '--no-restore', '--', '--treenode-filter', $foundationFilter)
        $phase = 'publish'
        if (Test-Path -LiteralPath $outputDir) { throw 'Publish output already exists' }
        Invoke-Checked 'dotnet' @('publish', $tuiProject, '-c', 'Release', '-r', $rid, '-o', $outputDir)
    }
    else {
        if (-not (Test-Path -LiteralPath $binary -PathType Leaf)) { throw 'Published executable is missing' }
        $env:VSLANG = $dumpbinLanguage
        $headers = @(Invoke-Checked 'dumpbin.exe' @('/headers', $binary))
        if (-not ($headers | Where-Object { $_.Trim() -match $peMachinePattern }) -or
            -not ($headers | Where-Object { $_.Trim() -match $peMagicPattern }) -or
            -not ($headers | Where-Object { $_.Trim() -match $peExecutablePattern }) -or
            ($headers | Where-Object { $_.Trim() -match $peDllPattern })) {
            throw 'Published executable is not a PE32+ x64 executable'
        }
        $phase = 'smoke'
        Assert-NativeAotSmoke $binary
        Write-Output "netdeck_native_aot rid=$rid phase=smoke status=passed"
    }
    exit 0
}
catch {
    [Console]::Error.WriteLine("netdeck_native_aot rid=$rid phase=$phase status=failed")
    [Console]::Error.WriteLine($_.Exception.Message)
    exit 1
}
