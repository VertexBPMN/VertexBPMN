#requires -Version 7.4
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$PublishedApi,
    [Parameter(Mandatory)][string]$WorkDirectory,
    [string]$AgentPlugin
)
$ErrorActionPreference = 'Stop'
$api = (Resolve-Path -LiteralPath $PublishedApi).Path
$work = [IO.Directory]::CreateDirectory((Join-Path $WorkDirectory ([guid]::NewGuid().ToString('N')))).FullName
$fixture = Join-Path $PSScriptRoot '../tests/Fixtures/TrustedPlugin'
$trace = Join-Path $work 'callbacks.log'
$dll = Join-Path $work 'ReferencePlugin.dll'
$envelope = "$dll.p7m"
Add-Type -AssemblyName System.Security.Cryptography.Pkcs

function New-Publisher($key, $name) {
    $request = [Security.Cryptography.X509Certificates.CertificateRequest]::new(
        "CN=$name", $key, 'SHA256', [Security.Cryptography.RSASignaturePadding]::Pkcs1)
    $request.CertificateExtensions.Add([Security.Cryptography.X509Certificates.X509KeyUsageExtension]::new('DigitalSignature', $true))
    $oids = [Security.Cryptography.OidCollection]::new()
    $null = $oids.Add([Security.Cryptography.Oid]::new('1.3.6.1.5.5.7.3.3'))
    $request.CertificateExtensions.Add([Security.Cryptography.X509Certificates.X509EnhancedKeyUsageExtension]::new($oids, $true))
    return $request.CreateSelfSigned([DateTimeOffset]::UtcNow.AddMinutes(-5), [DateTimeOffset]::UtcNow.AddHours(2))
}

function Write-SignedManifest($publisher, $assemblyDigest, $outputPath = $envelope, $metadata = @{ Id='acceptance'; Name='Acceptance fixture'; Version='1.0.0' }) {
    $metadata.AssemblySha256 = $assemblyDigest
    $manifest = $metadata | ConvertTo-Json -Depth 8 -Compress
    $content = [Security.Cryptography.Pkcs.ContentInfo]::new([Text.Encoding]::UTF8.GetBytes($manifest))
    $cms = [Security.Cryptography.Pkcs.SignedCms]::new($content)
    $signer = [Security.Cryptography.Pkcs.CmsSigner]::new($publisher)
    $signer.IncludeOption = [Security.Cryptography.X509Certificates.X509IncludeOption]::EndCertOnly
    $signer.DigestAlgorithm = [Security.Cryptography.Oid]::new('2.16.840.1.101.3.4.2.1')
    $cms.ComputeSignature($signer, $true)
    [IO.File]::WriteAllBytes($outputPath, $cms.Encode())
}

function Assert-Rejected($case, $file, $expected) {
    $result = Invoke-WebRequest "$url/api/plugins/load" -Method Post -Headers $headers -ContentType 'application/json' -Body (@{pluginPath=$file} | ConvertTo-Json) -SkipHttpErrorCheck
    if ($result.StatusCode -ne 400 -or ($result.Content | ConvertFrom-Json).error -notmatch $expected) {
        throw "$case returned HTTP $($result.StatusCode): $($result.Content)"
    }
    if (([IO.File]::ReadAllLines($trace) -join ',') -ne 'constructor,initialized,executed,shutdown') {
        throw "$case unexpectedly invoked a plug-in callback."
    }
    Write-Output "PASS $case (HTTP 400, no callback)"
}

Copy-Item -LiteralPath (Join-Path $fixture 'ReferencePlugin.cs'), (Join-Path $fixture 'ReferencePlugin.csproj') -Destination $work
& dotnet build (Join-Path $work 'ReferencePlugin.csproj') -c Release "-p:PluginContract=$api" -p:ImportDirectoryBuildProps=false -p:ImportDirectoryBuildTargets=false -p:NuGetAudit=false --disable-build-servers -m:1
if ($LASTEXITCODE -ne 0) { throw 'Reference plug-in build failed.' }
$original = [IO.File]::ReadAllBytes((Join-Path $work 'bin/Release/net11.0/ReferencePlugin.dll'))
[IO.File]::WriteAllBytes($dll, $original)
$hash = [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($original))
$key = [Security.Cryptography.RSA]::Create(3072)
$otherKey = [Security.Cryptography.RSA]::Create(3072)
$cert = New-Publisher $key 'Local acceptance publisher'
$unknown = New-Publisher $otherKey 'Untrusted acceptance publisher'
$apiKey = [guid]::NewGuid().ToString('N')
$headers = @{'X-API-Key'=$apiKey}
$listener = [Net.Sockets.TcpListener]::new([Net.IPAddress]::Loopback, 0)
$listener.Start()
$port = $listener.LocalEndpoint.Port
$listener.Stop()
$url = "http://127.0.0.1:$port"
$process = [Diagnostics.Process]::new()
$agentServer = $null
try {
    Write-SignedManifest $cert $hash
    $start = [Diagnostics.ProcessStartInfo]::new('dotnet')
    $start.UseShellExecute = $false
    $start.CreateNoWindow = $true
    $start.WorkingDirectory = $work
    $start.ArgumentList.Add($api)
    $start.ArgumentList.Add('--contentRoot')
    $start.ArgumentList.Add([IO.Path]::GetDirectoryName($api))
    $settings = @{
        ASPNETCORE_ENVIRONMENT='Development'; DOTNET_ENVIRONMENT='Development'; OperationalMode='Development'
        ASPNETCORE_URLS=$url; PathBase='/'; ApiKeys__0=$apiKey; Modules__Plugins='true'; Modules__BackgroundJobs='false'
        Database__ApplyMigrationsOnStartup='true'; Dependencies__Plugins__Enabled='true'; Dependencies__Plugins__Directory=$work
        Dependencies__Plugins__Files__0='ReferencePlugin.dll'; 'Dependencies__Plugins__Sha256__ReferencePlugin.dll'=$hash
        Dependencies__Plugins__TrustedPublisherSha256__0=$cert.GetCertHashString([Security.Cryptography.HashAlgorithmName]::SHA256)
        VERTEXBPMN_FIXTURE_TRACE=$trace; Logging__LogLevel__Default='Critical'
    }
    if ($AgentPlugin) {
        $agentDll = Join-Path $work 'VertexBPMN.McpAgentPlugin.dll'
        Copy-Item -LiteralPath $AgentPlugin -Destination $agentDll
        $agentHash = (Get-FileHash -LiteralPath $agentDll -Algorithm SHA256).Hash
        $metadata = Get-Content (Join-Path $PSScriptRoot '../src/VertexBPMN.Integration/McpAgentPlugin/plugin.json') -Raw | ConvertFrom-Json -AsHashtable
        Write-SignedManifest $cert $agentHash "$agentDll.p7m" $metadata
        $settings['Dependencies__Plugins__Files__1'] = 'VertexBPMN.McpAgentPlugin.dll'
        $settings['Dependencies__Plugins__Sha256__VertexBPMN.McpAgentPlugin.dll'] = $agentHash
        $agentServer = Start-ThreadJob -FilePath (Join-Path $fixture 'agent-job-server.ps1') -ArgumentList $work
        $portFile = Join-Path $work 'agent-port.txt'
        $deadline = [DateTime]::UtcNow.AddSeconds(15)
        while (!(Test-Path -LiteralPath $portFile) -and [DateTime]::UtcNow -lt $deadline) { Start-Sleep -Milliseconds 100 }
        $agentPort = [int]([IO.File]::ReadAllText($portFile))
        $agentConfig = Join-Path $work 'agents.json'
        @{agents=@(@{name='fixture';type='REST';url="http://127.0.0.1:$agentPort/jobs"})} | ConvertTo-Json -Depth 4 | Set-Content -LiteralPath $agentConfig
        $settings['agentsConfigPath'] = $agentConfig
    }
    foreach ($context in @('BpmnDbContext','TenantDbContext','SimulationScenarioDbContext','ProcessMiningEvents','DecisionDbContext')) {
        $settings["ConnectionStrings__$context"] = 'Data Source=' + (Join-Path $work "$context.db")
    }
    foreach ($setting in $settings.GetEnumerator()) { $start.Environment[$setting.Key] = $setting.Value }
    $process.StartInfo = $start
    if (!$process.Start()) { throw 'Unable to start published host.' }
    $ready = $false
    $deadline = [DateTime]::UtcNow.AddSeconds(120)
    while (!$ready -and [DateTime]::UtcNow -lt $deadline) {
        if ($process.HasExited) { throw "Published host exited with $($process.ExitCode)." }
        try { $ready = (Invoke-WebRequest "$url/api/plugins/acceptance" -Headers $headers -TimeoutSec 2 -SkipHttpErrorCheck).StatusCode -eq 200 }
        catch [System.Net.Http.HttpRequestException], [System.OperationCanceledException], [TimeoutException] { }
        if (!$ready) { Start-Sleep -Milliseconds 250 }
    }
    if (!$ready) { throw 'Published host did not expose the trusted plug-in.' }
    $outcome = Invoke-RestMethod "$url/api/plugins/execute/acceptance/ExecuteAsync" -Method Post -Headers $headers -ContentType 'application/json' -Body '{"parameters":[]}'
    if (!$outcome.success -or $outcome.result -ne 'trusted fixture executed') { throw 'Initialized plug-in operation failed.' }
    $null = Invoke-RestMethod "$url/api/plugins/unload/acceptance" -Method Post -Headers $headers
    if ((Invoke-WebRequest "$url/api/plugins/acceptance" -Headers $headers -SkipHttpErrorCheck).StatusCode -ne 404) { throw 'Plug-in still loaded.' }
    if (([IO.File]::ReadAllLines($trace) -join ',') -ne 'constructor,initialized,executed,shutdown') { throw 'Unexpected lifecycle callbacks.' }
    Write-Output "PASS startup, initialize, execute, unload. Host/contract $([Reflection.AssemblyName]::GetAssemblyName($api).Version), fixture $([Reflection.AssemblyName]::GetAssemblyName($dll).Version)."
    if ($AgentPlugin) {
        & (Join-Path $fixture 'verify-agent-jobs.ps1') -BaseAddress $url -ApiKey $apiKey -WorkDirectory $work
    }

    $alternate = Join-Path $work 'unlisted.dll'
    [IO.File]::WriteAllBytes($alternate, $original)
    Assert-Rejected 'unlisted assembly' $alternate 'allowlisted'
    Write-SignedManifest $unknown $hash
    Assert-Rejected 'unknown publisher' $dll 'publisher'
    Write-SignedManifest $cert ('F' * 64)
    Assert-Rejected 'wrong signed digest' $dll 'SHA-256'
    Write-SignedManifest $cert $hash
    $signedBytes = [IO.File]::ReadAllBytes($envelope)
    $nameOffset = [Text.Encoding]::ASCII.GetString($signedBytes).IndexOf('Acceptance fixture', [StringComparison]::Ordinal)
    if ($nameOffset -lt 0) { throw 'Fixture metadata missing from signed envelope.' }
    $signedBytes[$nameOffset] = [byte][char]'X'
    [IO.File]::WriteAllBytes($envelope, $signedBytes)
    Assert-Rejected 'changed signed metadata' $dll '.+'
    Write-SignedManifest $cert $hash
    $different = [byte[]]$original.Clone()
    $different[-1] = $different[-1] -bxor 1
    [IO.File]::WriteAllBytes($dll, $different)
    Assert-Rejected 'changed assembly' $dll 'SHA-256'
    $file = [IO.File]::OpenWrite($dll)
    try { $file.SetLength(50MB + 1) } finally { $file.Dispose() }
    try { Assert-Rejected 'oversized assembly' $dll '52428800' } finally { [IO.File]::WriteAllBytes($dll, $original) }
    [IO.File]::WriteAllBytes($envelope, [byte[]]@(0, 1, 2))
    Assert-Rejected 'invalid signature envelope' $dll '.+'
    [IO.File]::Delete($envelope)
    Assert-Rejected 'unsigned assembly' $dll '.+'
} finally {
    if ($agentServer) {
        if ($agentPort) {
            try { $null = Invoke-WebRequest "http://127.0.0.1:$agentPort/shutdown" -TimeoutSec 2 -SkipHttpErrorCheck } catch [Net.Http.HttpRequestException] { }
        }
        Stop-Job -Job $agentServer
        Remove-Job -Job $agentServer
    }
    if ($process.Id -and !$process.HasExited) {
        $process.Kill($true)
        $process.WaitForExit()
    }
    $process.Dispose()
    $cert.Dispose()
    $unknown.Dispose()
    $key.Dispose()
    $otherKey.Dispose()
}
