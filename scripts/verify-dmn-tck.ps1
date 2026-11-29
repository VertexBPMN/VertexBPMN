param(
    [string]$TckRoot = $env:DMN_TCK_ROOT
)

$ErrorActionPreference = 'Stop'
$repositoryRoot = Split-Path -Parent $PSScriptRoot
$project = Join-Path $repositoryRoot 'tests/VertexBPMN.DmnTckRunner/VertexBPMN.DmnTckRunner.csproj'
$pinnedCorpus = [string]::IsNullOrWhiteSpace($TckRoot)
$temporaryRoot = $null

function Test-PinnedCorpus([string]$root) {
    if (-not (Test-Path -LiteralPath $root -PathType Container)) { return $false }
    $root = (Get-Item -LiteralPath $root).FullName
    # Hash file names and contents independently of compression, timestamps and directory enumeration order.
    [string[]]$manifest = @(foreach ($file in Get-ChildItem -LiteralPath $root -Recurse -File -Force) {
        $relative = $file.FullName.Substring($root.Length + 1).Replace('\', '/')
        $hash = (Get-FileHash -LiteralPath $file.FullName -Algorithm SHA256).Hash
        "$hash $relative"
    })
    [Array]::Sort($manifest, [StringComparer]::Ordinal)
    $sha = [Security.Cryptography.SHA256]::Create()
    try {
        $digest = [BitConverter]::ToString($sha.ComputeHash([Text.Encoding]::UTF8.GetBytes(($manifest -join "`n")))).Replace('-', '')
        # Requalify this fixture fingerprint and the case count when changing eng/dmn-tck.version.
        return $digest -eq 'FC730E988D0520D41F5C0D4D63DF8FE774718FAB77FD617AE2DEEFE870C7E3EB'
    }
    finally { $sha.Dispose() }
}

try {
    if ($pinnedCorpus) {
        $revision = (Get-Content (Join-Path $repositoryRoot 'eng/dmn-tck.version') -Raw).Trim()
        if ($revision -notmatch '^[0-9a-f]{40}$') { throw 'Expected a full Git commit ID in eng/dmn-tck.version.' }
        $cache = Join-Path ([IO.Path]::GetTempPath()) "vertexbpmn-dmn-tck-$revision-fixtures"
        $legacy = Join-Path ([IO.Path]::GetTempPath()) "vertexbpmn-dmn-tck-$revision/TestCases"
        foreach ($candidate in $cache, $legacy) {
            try {
                if (Test-PinnedCorpus $candidate) { $TckRoot = $candidate; break }
            }
            catch { Write-Verbose "Skipping unreadable TCK cache at $candidate." }
        }
    }
    if ([string]::IsNullOrWhiteSpace($TckRoot)) {
        $scratchPath = [IO.Path]::Combine([IO.Path]::GetTempPath(), "vertexbpmn-tck-" + [guid]::NewGuid().ToString('N'))
        $temporaryRoot = New-Item -ItemType Directory -Path $scratchPath
        $archive = Join-Path $temporaryRoot.FullName 'tck.tar.gz'
        Invoke-WebRequest -UseBasicParsing -Uri "https://codeload.github.com/dmn-tck/tck/tar.gz/$revision" -OutFile $archive
        $subtree = "tck-$revision/TestCases"
        & tar -xzf $archive -C $temporaryRoot.FullName $subtree
        if ($LASTEXITCODE -ne 0) { throw "Could not extract $subtree from the pinned TCK archive." }
        $TckRoot = Join-Path $temporaryRoot.FullName $subtree
        if (-not (Test-PinnedCorpus $TckRoot)) { throw "TCK fixture fingerprint differs from the pinned corpus at $revision." }
        if (-not (Test-Path -LiteralPath $cache)) {
            try {
                [IO.Directory]::Move($TckRoot, $cache)
                $TckRoot = $cache
            }
            catch [IO.IOException] {
                # Another verifier may have published the cache. This run can use its own verified copy.
                if (-not (Test-Path -LiteralPath $cache -PathType Container)) { throw }
            }
        }
    }

    # Build output goes to stderr so stdout remains the runner's JSON result.
    & dotnet build $project --configuration Release --nologo | ForEach-Object { [Console]::Error.WriteLine($_) }
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
    $report = & dotnet run --project $project --configuration Release --no-build --no-restore -- $TckRoot
    $runnerExitCode = $LASTEXITCODE
    $report
    if ($runnerExitCode -ne 0) { exit $runnerExitCode }
    if ($pinnedCorpus) {
        # The pinned revision has 3,391 Level 2/3 cases. Requalify the count when updating eng/dmn-tck.version.
        $expectedCases = 3391
        $executed = (($report -join [Environment]::NewLine) | ConvertFrom-Json).total
        if ($executed -ne $expectedCases) {
            throw "Incomplete pinned DMN-TCK run: expected $expectedCases cases, executed $executed."
        }
    }
}
finally {
    if ($null -ne $temporaryRoot) {
        if ((Resolve-Path -LiteralPath $temporaryRoot.FullName).ProviderPath -ne $scratchPath) {
            throw 'Unexpected TCK extraction directory during cleanup.'
        }
        Remove-Item -LiteralPath $temporaryRoot.FullName -Recurse -Force
    }
}
