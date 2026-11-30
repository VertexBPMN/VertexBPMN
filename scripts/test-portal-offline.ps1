[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$PreviousPublish,
    [Parameter(Mandatory)][string]$CurrentPublish,
    [Parameter(Mandatory)][string]$NextPublish,
    [Parameter(Mandatory)][string]$ResultsDirectory,
    [Parameter(Mandatory)][uri]$LocalAuthority,
    [int]$ApiPort = 51849,
    [string]$ApiAssembly,
    [string]$ChromiumExecutable = $env:VERTEXBPMN_CHROMIUM
)
$ErrorActionPreference = 'Stop'
if (-not $LocalAuthority.IsLoopback) { throw 'Use an isolated loopback Keycloak realm.' }
$root = Split-Path -Parent $PSScriptRoot
$api = Join-Path $root 'src/VertexBPMN.Api'
if (-not $ApiAssembly) { $ApiAssembly = Join-Path $api 'bin/Release/net11.0/VertexBPMN.Api.dll' }
$ApiAssembly = (Resolve-Path -LiteralPath $ApiAssembly).Path
$runner = Join-Path $root 'tests/VertexBPMN.Studio.UiTests/published-portal-offline.mjs'
$results = (New-Item -ItemType Directory -Path $ResultsDirectory -Force).FullName
$db = (New-Item -ItemType Directory -Path (Join-Path $results ([guid]::NewGuid().ToString('N')))).FullName
foreach ($file in @("$PreviousPublish/VertexBPMN.Portal.dll","$CurrentPublish/VertexBPMN.Portal.dll","$NextPublish/VertexBPMN.Portal.dll")) {
    if (-not (Test-Path -LiteralPath $file -PathType Leaf)) { throw "Missing release file $file" }
}
if (-not $env:VERTEXBPMN_KEYCLOAK_TEST_USER_PASSWORD -or -not $env:VERTEXBPMN_KEYCLOAK_STUDIO_CLIENT_SECRET) {
    throw 'Set the credentials for the local Keycloak security test realm.'
}
$process = [Diagnostics.ProcessStartInfo]::new('dotnet')
$process.UseShellExecute = $false
$process.CreateNoWindow = $true
$process.WorkingDirectory = $db
$url = "http://localhost:$ApiPort"
foreach ($argument in @($ApiAssembly, '--contentRoot', $api, '--urls', $url)) {
    $process.ArgumentList.Add($argument)
}
foreach ($context in 'BpmnDbContext','TenantDbContext','SimulationScenarioDbContext','ProcessMiningEvents','DecisionDbContext','IdentityDbContext','DependencyRegistry') {
    $process.Environment["ConnectionStrings__$context"] = "Data Source=$db/$context.db;Pooling=False"
}
$settings = @{
    ASPNETCORE_ENVIRONMENT='OidcTest'; DOTNET_ENVIRONMENT='OidcTest'; OperationalMode='OidcTest'
    Database__ApplyMigrationsOnStartup='true'; Jwt__Authority=$LocalAuthority.AbsoluteUri.TrimEnd('/')
    Jwt__Issuer=$LocalAuthority.AbsoluteUri.TrimEnd('/'); Jwt__Audience='vertexbpmn-api'; Jwt__RequireHttpsMetadata='false'
    Jwt__UseDevelopmentApiKey='false'; Runtime__Outbox__Enabled='false'; Runtime__Outbox__Provider='Disabled'
    Operational__Metrics__Enabled='false'; Logging__LogLevel__Default='Warning'
}
foreach ($setting in $settings.GetEnumerator()) { $process.Environment[$setting.Key] = $setting.Value }
$apiProcess = [Diagnostics.Process]::Start($process)
try {
    $ready = $false
    for ($i=0; $i -lt 120; $i++) {
        if ($apiProcess.HasExited) { throw "API startup failed with exit code $($apiProcess.ExitCode)" }
        try { $ready = (Invoke-WebRequest "$url/api/ready" -TimeoutSec 2).StatusCode -eq 200 } catch { $ready = $false }
        if ($ready) { break }
        Start-Sleep -Milliseconds 500
    }
    if (-not $ready) { throw 'Local API readiness timed out.' }
    $env:Portal__ApiBaseUrl=$url
    $env:Oidc__Authority=$settings.Jwt__Authority
    $env:Oidc__RequireHttpsMetadata='false'
    $env:Oidc__ClientId='vertexbpmn-studio'
    $env:Oidc__ClientSecret=$env:VERTEXBPMN_KEYCLOAK_STUDIO_CLIENT_SECRET
    $env:ConnectionStrings__OidcSessionStore="Data Source=$db/portal-sessions.db"
    if ($ChromiumExecutable) { $env:VERTEXBPMN_CHROMIUM=$ChromiumExecutable }
    node $runner $PreviousPublish $CurrentPublish $NextPublish $db
    if ($LASTEXITCODE) { throw "Published portal acceptance failed with exit code $LASTEXITCODE." }
} finally {
    if (-not $apiProcess.HasExited) { $apiProcess.Kill(); $apiProcess.WaitForExit() }
    $apiProcess.Dispose()
}
