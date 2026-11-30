[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$ResultsDirectory,
    [string]$PostgresHost = "127.0.0.1",
    [int]$PostgresPort = 55432,
    [string]$RabbitMqHost = "127.0.0.1",
    [int]$RabbitMqPort = 55672,
    [string]$User = "vertexbpmn",
    [switch]$SkipBuild
)

$ErrorActionPreference = "Stop"
$root = Split-Path -Parent $PSScriptRoot
$results = [IO.Path]::GetFullPath($ResultsDirectory)
if ((Test-Path -LiteralPath $results) -and (Get-ChildItem -Force -LiteralPath $results)) {
    throw "Choose a new or empty results directory."
}
if (-not $env:VERTEXBPMN_WSLC_PASSWORD) { throw "Set VERTEXBPMN_WSLC_PASSWORD for the isolated PostgreSQL and RabbitMQ services." }
foreach ($port in @(58080, 5263)) {
    if ([Net.NetworkInformation.IPGlobalProperties]::GetIPGlobalProperties().GetActiveTcpListeners().Port -contains $port) {
        throw "The local capacity profile requires an unused TCP port $port."
    }
}
$null = New-Item -ItemType Directory -Force -Path $results
$instance = "capacity-" + [Guid]::NewGuid().ToString("N").Substring(0,12)
$working = [IO.Directory]::CreateDirectory([IO.Path]::Combine($results, $instance)).FullName
$keycloak = Join-Path $PSScriptRoot "keycloak-oidc-test.ps1"
$settings = @{
    VERTEXBPMN_CAPACITY_RESULTS = $results
    VERTEXBPMN_CAPACITY_STUDIO_PUBLISH = (Join-Path $working "studio")
    TMP = $working
    TEMP = $working
}
foreach ($name in @("ADMIN_PASSWORD","DB_PASSWORD","STUDIO_CLIENT_SECRET","TEST_USER_PASSWORD")) {
    $rng = [System.Security.Cryptography.RandomNumberGenerator]::Create()
    try {
        $bytes = New-Object byte[] 32
        $rng.GetBytes($bytes)
        $settings["VERTEXBPMN_KEYCLOAK_$name"] = [BitConverter]::ToString($bytes).Replace("-", "")
    } finally { $rng.Dispose() }
}
$previous = @{}
$realmStarted = $false
try {
    $probeArtifacts = Join-Path $working "probe"
    & dotnet build (Join-Path $root "utils/VertexBPMN.CapacityProbe/VertexBPMN.CapacityProbe.csproj") -c Release --output $probeArtifacts -m:1 --disable-build-servers
    if ($LASTEXITCODE) { throw "Capacity probe build failed." }
    $settings["VERTEXBPMN_CAPACITY_HOOK"] = Join-Path $probeArtifacts "VertexBPMN.CapacityProbe.dll"
    if (-not (Test-Path -LiteralPath $settings["VERTEXBPMN_CAPACITY_HOOK"])) { throw "Capacity probe assembly missing." }
    foreach ($entry in $settings.GetEnumerator()) {
        $previous[$entry.Key] = [Environment]::GetEnvironmentVariable($entry.Key)
        [Environment]::SetEnvironmentVariable($entry.Key, $entry.Value)
    }
    if (-not $SkipBuild) {
        foreach ($project in @("src/VertexBPMN.Api/VertexBPMN.Api.csproj", "tests/VertexBPMN.Studio.UiTests/VertexBPMN.Studio.UiTests.csproj")) {
            & dotnet build (Join-Path $root $project) -c Release --no-restore -p:SkipBpmnIoAssetBuild=true -m:1 --disable-build-servers
            if ($LASTEXITCODE) { throw "Capacity profile build failed for $project." }
        }
    }
    & dotnet publish (Join-Path $root "src/VertexBPMN.Studio/VertexBPMN.Studio.csproj") -c Release --no-build --no-restore -p:SkipBpmnIoAssetBuild=true -o $settings["VERTEXBPMN_CAPACITY_STUDIO_PUBLISH"]
    if ($LASTEXITCODE) { throw "Studio publish failed." }
    & dotnet publish (Join-Path $root "src/VertexBPMN.Api/VertexBPMN.Api.csproj") -c Release --no-build --no-restore -o (Join-Path $working "api")
    if ($LASTEXITCODE) { throw "API publish failed." }
    $realmStarted = $true
    & $keycloak -Action Start -TestInstance $instance -SecurityAcceptance -AccessTokenLifespan 1800
    & (Join-Path $PSScriptRoot "test-studio-e2e.ps1") -Infrastructure Existing -PostgresHost $PostgresHost -PostgresPort $PostgresPort -RabbitMqHost $RabbitMqHost -RabbitMqPort $RabbitMqPort -User $User -ResultsDirectory $results -Capacity -SkipBuild
    & python (Join-Path $PSScriptRoot "report-studio-capacity.py") $results
    if ($LASTEXITCODE) { throw "Capacity measurement failed. See summary.json." }
} finally {
    try {
        if ($realmStarted) { & $keycloak -Action Remove -TestInstance $instance }
    } finally {
        foreach ($key in $previous.Keys) { [Environment]::SetEnvironmentVariable($key, $previous[$key]) }
        if ([IO.Path]::GetDirectoryName($working) -eq $results -and [IO.Path]::GetFileName($working) -eq $instance) {
            for ($attempt = 1; $attempt -le 3 -and [IO.Directory]::Exists($working); $attempt++) {
                try { [IO.Directory]::Delete($working, $true) }
                catch [IO.IOException] {
                    if ($attempt -eq 3) { throw }
                    Start-Sleep -Seconds 2
                }
            }
        }
    }
}
