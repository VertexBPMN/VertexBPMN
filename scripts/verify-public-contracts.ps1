#requires -Version 7.4
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$PublishedApi,
    [Parameter(Mandatory)][string]$SdkAssembly,
    [Parameter(Mandatory)][string]$WorkDirectory,
    [string[]]$Families = @()
)
$ErrorActionPreference = 'Stop'
$api = (Resolve-Path -LiteralPath $PublishedApi).Path
$sdk = (Resolve-Path -LiteralPath $SdkAssembly).Path
$work = [IO.Directory]::CreateDirectory((Join-Path $WorkDirectory ([guid]::NewGuid().ToString('N')))).FullName
$project = Join-Path $work 'PublicContracts.csproj'
Get-ChildItem (Join-Path $PSScriptRoot '../tests/Fixtures/PublicContracts') -File | Copy-Item -Destination $work
& dotnet build $project -c Release "-p:PublishedApiDirectory=$([IO.Path]::GetDirectoryName($api))" "-p:SdkAssembly=$sdk" -p:ImportDirectoryBuildProps=false -p:ImportDirectoryBuildTargets=false -p:NuGetAudit=false --disable-build-servers -m:1
if ($LASTEXITCODE -ne 0) { throw 'Contract probe build failed.' }
function Get-Port {
    $socket = [Net.Sockets.TcpListener]::new([Net.IPAddress]::Loopback, 0)
    $socket.Start()
    try { return $socket.LocalEndpoint.Port } finally { $socket.Stop() }
}
$httpUrl = "http://127.0.0.1:$(Get-Port)"
do { $grpcUrl = "http://127.0.0.1:$(Get-Port)" } while ($grpcUrl -eq $httpUrl)
$secret = [Convert]::ToBase64String([Security.Cryptography.RandomNumberGenerator]::GetBytes(48))
$start = [Diagnostics.ProcessStartInfo]::new('dotnet')
$start.UseShellExecute = $false
$start.CreateNoWindow = $true
$start.WorkingDirectory = $work
$start.ArgumentList.Add($api)
$start.ArgumentList.Add('--contentRoot')
$start.ArgumentList.Add([IO.Path]::GetDirectoryName($api))
$settings = @{
    ASPNETCORE_ENVIRONMENT='Development'; DOTNET_ENVIRONMENT='Development'; OperationalMode='Development'; PathBase='/'
    Kestrel__Endpoints__ContractsHttp__Url=$httpUrl; Kestrel__Endpoints__ContractsHttp__Protocols='Http1'
    Kestrel__Endpoints__ContractsGrpc__Url=$grpcUrl; Kestrel__Endpoints__ContractsGrpc__Protocols='Http2'
    Jwt__UseDevelopmentApiKey='false'; Jwt__Authority=''; Jwt__Issuer='vertex-public-contracts'; Jwt__Audience='vertexbpmn-api'; Jwt__SecretKey=$secret
    Database__ApplyMigrationsOnStartup='true'; Modules__Plugins='false'; Modules__BackgroundJobs='false'; Modules__Grpc='true'
    AdvancedFeatures__CmmnExecution='true'; Logging__LogLevel__Default='Critical'
    RateLimiting__PermitLimit='1000'
}
foreach ($context in @('BpmnDbContext','TenantDbContext','SimulationScenarioDbContext','ProcessMiningEvents','DecisionDbContext')) {
    $settings["ConnectionStrings__$context"] = 'Data Source=' + (Join-Path $work "$context.db")
}
foreach ($entry in $settings.GetEnumerator()) { $start.Environment[$entry.Key] = $entry.Value }
$process = [Diagnostics.Process]::Start($start)
try {
    $ready = $false
    $deadline = [DateTime]::UtcNow.AddMinutes(4)
    while (!$ready -and [DateTime]::UtcNow -lt $deadline) {
        if ($process.HasExited) { throw "Published API exited ($($process.ExitCode))." }
        try { $ready = (Invoke-WebRequest "$httpUrl/api/engine/capabilities" -TimeoutSec 2 -SkipHttpErrorCheck).StatusCode -in 200,401,403 }
        catch [Net.Http.HttpRequestException], [OperationCanceledException], [TimeoutException] { }
        if (!$ready) { Start-Sleep -Milliseconds 200 }
    }
    if (!$ready) { throw 'Published API did not become ready.' }
    $probe = [Diagnostics.ProcessStartInfo]::new('dotnet')
    $probe.UseShellExecute = $false
    $probe.CreateNoWindow = $true
    $probe.WorkingDirectory = $work
    $probe.Environment['VERTEXBPMN_PUBLIC_PROBE_KEY'] = $secret
    $probe.ArgumentList.Add((Join-Path $work 'bin/Release/net11.0/PublicContracts.dll'))
    $probe.ArgumentList.Add($httpUrl)
    $probe.ArgumentList.Add($grpcUrl)
    foreach ($family in $Families) { $probe.ArgumentList.Add($family) }
    $probe.RedirectStandardOutput = $true
    $run = [Diagnostics.Process]::Start($probe)
    try {
        while (($line = $run.StandardOutput.ReadLine()) -ne $null) { Write-Output $line }
        $run.WaitForExit()
        if ($run.ExitCode -ne 0) { throw "Public contract checks failed ($($run.ExitCode))." }
    } finally { $run.Dispose() }
} finally {
    if (!$process.HasExited) { $process.Kill($true); $process.WaitForExit() }
    $process.Dispose()
}
