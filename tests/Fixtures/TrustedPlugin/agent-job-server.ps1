param([string]$WorkDirectory)
$ErrorActionPreference = 'Stop'
$portProbe = [Net.Sockets.TcpListener]::new([Net.IPAddress]::Loopback, 0)
$portProbe.Start()
$port = $portProbe.LocalEndpoint.Port
$portProbe.Stop()
$server = [Net.HttpListener]::new()
$server.Prefixes.Add("http://127.0.0.1:$port/")
$server.Start()
$betaCompleted = $false
try {
    [IO.File]::WriteAllText((Join-Path $WorkDirectory 'agent-port.txt'), "$port")
    while ($server.IsListening) {
        $context = $server.GetContext()
        $request = $context.Request
        $response = $context.Response
        $path = $request.Url.AbsolutePath
        $status = 404
        $payload = @{}
        if ($request.HttpMethod -eq 'POST' -and $path -eq '/jobs') {
            $reader = [IO.StreamReader]::new($request.InputStream)
            try { $label = ($reader.ReadToEnd() | ConvertFrom-Json).label } finally { $reader.Dispose() }
            if ($label -in 'alpha','beta') {
                $response.Headers['Location'] = "/status/$label"
                $payload = @{correlationId=$label}
                $status = 202
            }
        } elseif ($path -eq '/status/alpha' -and !$betaCompleted) {
            [IO.File]::WriteAllText((Join-Path $WorkDirectory 'alpha-poll.txt'), 'waiting')
            $status = 202
        } elseif ($path -in '/status/beta','/status/alpha') {
            $id = $path.Substring('/status/'.Length)
            if ($id -eq 'beta') { $betaCompleted = $true }
            $payload = @{correlationId=$id;result="agent-$id"}
            $status = 200
        }
        $bytes = [Text.Encoding]::UTF8.GetBytes(($payload | ConvertTo-Json -Compress))
        $response.ContentType = 'application/json'
        $response.StatusCode = $status
        $response.ContentLength64 = $bytes.Length
        $response.OutputStream.Write($bytes)
        $response.Close()
        if ($path -eq '/shutdown') { break }
    }
} finally { $server.Close() }
