param([string]$BaseAddress, [string]$ApiKey, [string]$WorkDirectory)
$ErrorActionPreference = 'Stop'
$client = [Net.Http.HttpClient]::new()
$client.DefaultRequestHeaders.Add('X-API-Key', $ApiKey)
$endpoint = "$BaseAddress/api/plugins/execute/vertexbpmn-mcp-agent-plugin/ExecuteAsync"
function New-Input($label) {
    $json = @{parameters=@(@{configuration=@{agentName='fixture'};variables=@{label=$label}})} | ConvertTo-Json -Depth 6
    return [Net.Http.StringContent]::new($json, [Text.Encoding]::UTF8, 'application/json')
}
$firstInput = New-Input 'alpha'
$secondInput = New-Input 'beta'
try {
    $first = $client.PostAsync($endpoint, $firstInput)
    $deadline = [DateTime]::UtcNow.AddSeconds(20)
    while (!(Test-Path -LiteralPath (Join-Path $WorkDirectory 'alpha-poll.txt')) -and !$first.IsCompleted -and [DateTime]::UtcNow -lt $deadline) {
        Start-Sleep -Milliseconds 100
    }
    if ($first.IsCompleted -or !(Test-Path -LiteralPath (Join-Path $WorkDirectory 'alpha-poll.txt'))) { throw 'First agent job did not reach its wait state.' }
    $second = $client.PostAsync($endpoint, $secondInput)
    foreach ($job in @(@{task=$second;value='beta'},@{task=$first;value='alpha'})) {
        $response = $job.task.GetAwaiter().GetResult()
        try {
            $null = $response.EnsureSuccessStatusCode()
            $result = $response.Content.ReadAsStringAsync().GetAwaiter().GetResult() | ConvertFrom-Json
            if (!$result.success -or $result.result.result -ne "agent-$($job.value)") { throw "Unexpected output for $($job.value)." }
        } finally { $response.Dispose() }
    }
    Write-Output 'PASS two signed plug-in operations poll real HTTP 202 jobs and receive their own out-of-order responses.'
} finally {
    $firstInput.Dispose()
    $secondInput.Dispose()
    $client.Dispose()
}
