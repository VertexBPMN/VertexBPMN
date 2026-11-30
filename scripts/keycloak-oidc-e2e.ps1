[CmdletBinding()]
param(
    [ValidateRange(60, 300)]
    [int]$AccessTokenLifespan = 70,
    [switch]$SecurityAcceptance,
    [switch]$PasskeyAcceptance,
    [ValidatePattern("^[a-z0-9-]{0,40}$")]
    [string]$TestInstance = $env:VERTEXBPMN_KEYCLOAK_TEST_INSTANCE,
    [switch]$DiagnosticBuild,
    [switch]$NoBuild,
    [string]$ResultsDirectory,
    [switch]$GitIdentityAcceptance,
    [string]$TestMethod,
    [switch]$KeepKeycloak
)

$ErrorActionPreference = "Stop"
$repositoryRoot = Split-Path -Parent $PSScriptRoot
$keycloakScript = Join-Path $PSScriptRoot "keycloak-oidc-test.ps1"
$apiProject = Join-Path $repositoryRoot "src/VertexBPMN.Api/VertexBPMN.Api.csproj"
$studioProject = Join-Path $repositoryRoot "src/VertexBPMN.Studio/VertexBPMN.Studio.csproj"
if ([string]::IsNullOrWhiteSpace($ResultsDirectory)) {
    $ResultsDirectory = Join-Path $repositoryRoot "tests/VertexBPMN.Studio.UiTests/TestResults/keycloak-oidc"
} else {
    $ResultsDirectory = [IO.Path]::GetFullPath($ResultsDirectory)
}
$studioPublishDirectory = Join-Path $ResultsDirectory "studio-publish"
$studioPublishedAssembly = Join-Path $studioPublishDirectory "VertexBPMN.Studio.dll"
$apiAssembly = Join-Path $repositoryRoot "src/VertexBPMN.Api/bin/Release/net11.0/VertexBPMN.Api.dll"
$uiTestProject = Join-Path $repositoryRoot "tests/VertexBPMN.Studio.UiTests/VertexBPMN.Studio.UiTests.csproj"
$uiTestAssembly = Join-Path $repositoryRoot "tests/VertexBPMN.Studio.UiTests/bin/Release/net11.0/VertexBPMN.Studio.UiTests.dll"
$requiredVariables = @(
    "VERTEXBPMN_KEYCLOAK_ADMIN_PASSWORD",
    "VERTEXBPMN_KEYCLOAK_DB_PASSWORD",
    "VERTEXBPMN_KEYCLOAK_STUDIO_CLIENT_SECRET",
    "VERTEXBPMN_KEYCLOAK_TEST_USER_PASSWORD"
)
$apiProcess = $null
$studioProcess = $null
$previousTestInstance = $env:VERTEXBPMN_KEYCLOAK_TEST_INSTANCE
$previousAccountManagementUrl = $env:StudioAuthentication__AccountManagementUrl
$previousPasskeyRegistration = $env:StudioAuthentication__PasskeyRegistrationEnabled
$previousPasskeyAcceptance = $env:VERTEXBPMN_KEYCLOAK_PASSKEY_ACCEPTANCE

function Assert-Prerequisites {
    if (-not (Get-Command wslc.exe -ErrorAction SilentlyContinue)) {
        throw "wslc.exe is required for the local Keycloak acceptance test."
    }
    $missing = @($requiredVariables | Where-Object {
        [string]::IsNullOrWhiteSpace([Environment]::GetEnvironmentVariable($_))
    })
    if ($missing.Count -gt 0) {
        throw "Set the required process secrets before running the test: $($missing -join ', ')."
    }
}

function Wait-ForEndpoint {
    param(
        [Parameter(Mandatory)][string]$Uri,
        [Parameter(Mandatory)][string]$Name,
        [Parameter(Mandatory)][System.Diagnostics.Process]$Process,
        [int]$TimeoutSeconds = 180
    )

    $deadline = [DateTime]::UtcNow.AddSeconds($TimeoutSeconds)
    $handler = [System.Net.Http.HttpClientHandler]::new()
    $handler.AllowAutoRedirect = $false
    $client = [System.Net.Http.HttpClient]::new($handler)
    $client.Timeout = [TimeSpan]::FromSeconds(5)
    try {
        do {
            if ($Process.HasExited) {
                throw "$Name process exited with code $($Process.ExitCode) before becoming ready."
            }
            try {
                $response = $client.GetAsync($Uri).GetAwaiter().GetResult()
                try {
                    if ([int]$response.StatusCode -in @(200, 302)) { return }
                }
                finally { $response.Dispose() }
            }
            catch [System.Net.Http.HttpRequestException] {
                # Kestrel or Keycloak is still starting.
            }
            catch [System.Threading.Tasks.TaskCanceledException] {
                # A dependency may be accepting connections before it can answer.
            }
            Start-Sleep -Milliseconds 500
        } while ([DateTime]::UtcNow -lt $deadline)
    }
    finally {
        $client.Dispose()
        $handler.Dispose()
    }

    throw "$Name did not become ready at $Uri within $TimeoutSeconds seconds."
}

function Stop-ExactProcess {
    param([System.Diagnostics.Process]$Process)
    if ($null -eq $Process) { return }
    try {
        if (-not $Process.HasExited) {
            $Process.Kill($true)
            $Process.WaitForExit(30000)
        }
    }
    finally { $Process.Dispose() }
}

Assert-Prerequisites
New-Item -ItemType Directory -Path $resultsDirectory -Force | Out-Null
$apiStdout = Join-Path $resultsDirectory "api.stdout.log"
$apiStderr = Join-Path $resultsDirectory "api.stderr.log"
$studioStdout = Join-Path $resultsDirectory "studio.stdout.log"
$studioStderr = Join-Path $resultsDirectory "studio.stderr.log"
foreach ($artifact in @(
    $apiStdout,
    $apiStderr,
    $studioStdout,
    $studioStderr,
    (Join-Path $resultsDirectory "dependencies.db"),
    (Join-Path $resultsDirectory "dependencies.db-shm"),
    (Join-Path $resultsDirectory "dependencies.db-wal")
)) {
    Remove-Item -LiteralPath $artifact -Force -ErrorAction SilentlyContinue
}

$buildProperties = @('-p:SkipBpmnIoAssetBuild=true')
if ($DiagnosticBuild) {
    Write-Warning 'Diagnostic build: analyzers are disabled. This run is not strict-build or production acceptance.'
    $buildProperties += @('-p:RunAnalyzers=false', '-p:EnforceCodeStyleInBuild=false', '-p:TreatWarningsAsErrors=false')
}
if ($NoBuild) {
    foreach ($assembly in @($apiAssembly, $uiTestAssembly)) {
        if (-not (Test-Path -LiteralPath $assembly -PathType Leaf)) { throw "Missing prebuilt Release assembly: $assembly" }
    }
} else {
    Write-Host "Building API, Studio and the local browser acceptance test..."
    & dotnet build $apiProject --configuration Release --no-restore --disable-build-servers -m:1 @buildProperties
    if ($LASTEXITCODE -ne 0) { throw "The API build failed with exit code $LASTEXITCODE." }
    & dotnet build $uiTestProject --configuration Release --no-restore --disable-build-servers -m:1 @buildProperties
    if ($LASTEXITCODE -ne 0) { throw "The UI acceptance test build failed with exit code $LASTEXITCODE." }
}
$publishOptions = @()
if ($NoBuild) { $publishOptions += '--no-build' }
& dotnet publish $studioProject --configuration Release --no-restore --disable-build-servers -m:1 --output $studioPublishDirectory @buildProperties @publishOptions
if ($LASTEXITCODE -ne 0) { throw "The Studio publish failed with exit code $LASTEXITCODE." }

try {
    Write-Host "Starting the dedicated Keycloak test realm..."
    $env:VERTEXBPMN_KEYCLOAK_TEST_INSTANCE = $TestInstance
    & $keycloakScript -Action Start -AccessTokenLifespan $AccessTokenLifespan -SecurityAcceptance:$SecurityAcceptance -RequirePasskeyEnrollment:$PasskeyAcceptance

    $env:ASPNETCORE_ENVIRONMENT = "OidcTest"
    $env:DOTNET_ENVIRONMENT = "OidcTest"
    $env:OperationalMode = "OidcTest"
    $env:Database__ApplyMigrationsOnStartup = "true"
    $env:Operational__Metrics__Enabled = "false"
    $env:Runtime__Outbox__Enabled = "false"
    $env:Runtime__Outbox__Provider = "Disabled"
    $env:ConnectionStrings__DependencyRegistry = "Data Source=$resultsDirectory/dependencies.db"
    $env:Jwt__Authority = "http://localhost:58080/realms/vertexbpmn"
    $env:Jwt__Issuer = "http://localhost:58080/realms/vertexbpmn"
    $env:Jwt__Audience = "vertexbpmn-api"
    $env:Jwt__ClockSkewSeconds = "0"
    $env:Jwt__RequireHttpsMetadata = "false"
    $env:Jwt__UseDevelopmentApiKey = "false"

    Write-Host "Starting the real API directly for deterministic browser acceptance..."
    $apiProcess = Start-Process dotnet `
        -ArgumentList @($apiAssembly, "--urls", "http://localhost:51870") `
        -WorkingDirectory (Split-Path -Parent $apiProject) `
        -PassThru -WindowStyle Hidden `
        -RedirectStandardOutput $apiStdout -RedirectStandardError $apiStderr
    Wait-ForEndpoint -Uri "http://localhost:51870/api/ready" -Name "VertexBPMN API" -Process $apiProcess

    # WSLC can lose a published host port while the .NET applications are
    # starting although the container itself keeps running. Re-verify and, if
    # necessary, rebind Keycloak before Studio loads OIDC metadata.
    & $keycloakScript -Action Wait

    $env:ApiBaseUrl = "http://localhost:51870/"
    $env:DataProtection__KeyRingPath = Join-Path $resultsDirectory "studio-keyring"
    $env:StudioHttpsRedirection__Enabled = "false"
    $env:StudioAuthentication__Authority = "http://localhost:58080/realms/vertexbpmn"
    if ($PasskeyAcceptance) {
        $env:StudioAuthentication__PasskeyRegistrationEnabled = "true"
        $env:StudioAuthentication__AccountManagementUrl = "http://localhost:58080/realms/vertexbpmn/account/"
    }
    $env:StudioAuthentication__ClientId = "vertexbpmn-studio"
    $env:StudioAuthentication__ClientSecret = $env:VERTEXBPMN_KEYCLOAK_STUDIO_CLIENT_SECRET
    $env:StudioAuthentication__ClaimsScope = "vertexbpmn-claims"
    $env:StudioAuthentication__RequireClientSecret = "true"
    $env:StudioAuthentication__RequireHttpsMetadata = "false"
    $env:StudioAuthentication__LocalDevelopmentEnabled = "false"
    $env:StudioAuthentication__UiTestEnabled = "false"
    $env:AllowedHosts = "localhost;127.0.0.1"
    $env:ReverseProxy__Enabled = "true"
    $env:ReverseProxy__KnownProxies__0 = "127.0.0.1"
    $env:ReverseProxy__KnownProxies__1 = "::1"

    Write-Host "Starting the real Studio directly for deterministic browser acceptance..."
    $studioProcess = Start-Process dotnet `
        -ArgumentList @($studioPublishedAssembly, "--urls", "http://localhost:5263") `
        -WorkingDirectory $studioPublishDirectory `
        -PassThru -WindowStyle Hidden `
        -RedirectStandardOutput $studioStdout -RedirectStandardError $studioStderr
    Wait-ForEndpoint -Uri "http://localhost:5263/" -Name "VertexBPMN Studio" -Process $studioProcess

    # Keep the final precondition explicit so a disappearing WSLC port is
    # reported/rebound before the browser and key-rotation assertions begin.
    & $keycloakScript -Action Wait

    $env:VERTEXBPMN_OIDC_TEST_STUDIO_URL = "http://localhost:5263/"
    $env:VERTEXBPMN_OIDC_TEST_STUDIO_REPLICA_URL = "http://localhost:5264/"
    $env:VERTEXBPMN_OIDC_TEST_STUDIO_ASSEMBLY = $studioPublishedAssembly
    $env:VERTEXBPMN_OIDC_TEST_API_URL = "http://localhost:51870/"
    $env:VERTEXBPMN_OIDC_TEST_ALTERNATE_API_URL = "http://localhost:51871/"
    $env:VERTEXBPMN_OIDC_TEST_API_ASSEMBLY = $apiAssembly
    $env:VERTEXBPMN_OIDC_TEST_RESULTS_DIR = $resultsDirectory
    $env:VERTEXBPMN_KEYCLOAK_TEST_USER = "vertexbpmn-user"
    $env:VERTEXBPMN_KEYCLOAK_TEST_CONTAINER = "vertexbpmn-keycloak-test$(if ($TestInstance) { "-$TestInstance" })"
    $env:VERTEXBPMN_KEYCLOAK_PASSKEY_ACCEPTANCE = if ($PasskeyAcceptance) { "1" } else { "0" }
    $env:VERTEXBPMN_KEYCLOAK_TEST_SCRIPT = $keycloakScript
    $env:VERTEXBPMN_KEYCLOAK_STUDIO_CLIENT_ID = "vertexbpmn-studio"
    $env:VERTEXBPMN_KEYCLOAK_SECURITY_CLIENT_ID = "vertexbpmn-security-test"
    $env:VERTEXBPMN_KEYCLOAK_WRONG_AUDIENCE_CLIENT_ID = "vertexbpmn-wrong-audience-test"
    $env:VERTEXBPMN_KEYCLOAK_EXPIRING_CLIENT_ID = "vertexbpmn-expiring-test"
    $env:VERTEXBPMN_KEYCLOAK_ACCESS_TOKEN_LIFESPAN = $AccessTokenLifespan.ToString([Globalization.CultureInfo]::InvariantCulture)
    $env:VERTEXBPMN_KEYCLOAK_SECURITY_CLIENT_SECRET = $env:VERTEXBPMN_KEYCLOAK_STUDIO_CLIENT_SECRET
    $testFilters = if ([string]::IsNullOrWhiteSpace($TestMethod)) {
        $classes = @("-class", "*KeycloakOidcLocalAcceptanceTests")
        if ($SecurityAcceptance) {
            $classes += @("-class", "*KeycloakOidcSecurityAcceptanceTests")
        }
        if ($PasskeyAcceptance -and -not $SecurityAcceptance) {
            $classes = @("-class", "*KeycloakOidcSecurityAcceptanceTests", "-trait", "Category=KeycloakPasskeyAcceptance")
        }
        $classes
    }
    else {
        @("-method", $TestMethod)
    }
    if (-not $PasskeyAcceptance) {
        $testFilters += @("-trait-", "Category=KeycloakPasskeyAcceptance")
    }
    Write-Host "Running real browser login, API authorization, refresh and logout$(if ($SecurityAcceptance) { ' plus K05 security acceptance' })..."
    & dotnet $uiTestAssembly @testFilters -parallelMode none -result-xml (Join-Path $resultsDirectory "acceptance.xml")
    if ($LASTEXITCODE -ne 0) {
        throw "The Keycloak browser acceptance test failed with exit code $LASTEXITCODE."
    }
    if ($GitIdentityAcceptance) {
        $gitTestProject = Join-Path $repositoryRoot 'tests/VertexBPMN.SourceControl.Tests/VertexBPMN.SourceControl.Tests.csproj'
        if (-not $NoBuild) {
            & dotnet build $gitTestProject --configuration Release --no-restore --disable-build-servers -m:1 @buildProperties
            if ($LASTEXITCODE -ne 0) { throw 'The Git identity acceptance build failed.' }
        }
        $previousGitOptIn = $env:VERTEXBPMN_KEYCLOAK_GIT_ACCEPTANCE
        try {
            $env:VERTEXBPMN_KEYCLOAK_GIT_ACCEPTANCE = '1'
            & dotnet test --project $gitTestProject --configuration Release --no-build --no-restore --filter-class '*KeycloakGitLocalAcceptanceTests' --timeout 10m --results-directory $resultsDirectory
            if ($LASTEXITCODE -ne 0) { throw 'The real Keycloak Git identity acceptance failed.' }
        }
        finally { $env:VERTEXBPMN_KEYCLOAK_GIT_ACCEPTANCE = $previousGitOptIn }
    }
}
catch {
    Write-Host "Keycloak OIDC acceptance failed: $($_.Exception.Message)" -ForegroundColor Red
    foreach ($log in @($apiStderr, $apiStdout, $studioStderr, $studioStdout)) {
        if (Test-Path $log) {
            Write-Host "--- $(Split-Path -Leaf $log) ---"
            Get-Content $log -Tail 80
        }
    }
    throw
}
finally {
    Stop-ExactProcess -Process $studioProcess
    Stop-ExactProcess -Process $apiProcess
    if (-not $KeepKeycloak) {
        & $keycloakScript -Action Remove
    }
    $env:VERTEXBPMN_KEYCLOAK_TEST_INSTANCE = $previousTestInstance
    $env:StudioAuthentication__AccountManagementUrl = $previousAccountManagementUrl
    $env:StudioAuthentication__PasskeyRegistrationEnabled = $previousPasskeyRegistration
    $env:VERTEXBPMN_KEYCLOAK_PASSKEY_ACCEPTANCE = $previousPasskeyAcceptance
}
