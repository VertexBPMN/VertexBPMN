param(
    [string]$Runner = (Join-Path $PSScriptRoot '../tests/PerformanceRunner/bin/Release/net11.0/PerformanceRunner.dll'),
    [ValidateRange(1, 200)][int]$ColdSamples = 9,
    [ValidateRange(1, 20)][int]$Repetitions = 3,
    [ValidateSet('all', 'cold', 'repeat', 'churn')][string]$Group = 'all'
)

$ErrorActionPreference = 'Stop'
$binary = (Resolve-Path -LiteralPath $Runner).Path

function Invoke-Sample([string]$Strategy, [string]$Model, [string]$Workload, [int]$Iterations, [int]$Trial) {
    $json = & dotnet $binary --dmn-probe $Strategy $Model $Workload $Iterations
    if ($LASTEXITCODE -ne 0) { throw "DMN process failed ($Strategy, $Model, $Workload, trial $Trial)." }
    $record = $json | ConvertFrom-Json
    $record | Add-Member -NotePropertyName trial -NotePropertyValue $Trial
    $record | ConvertTo-Json -Compress
}

function Get-Strategies([int]$Trial) {
    if ($Trial % 2 -eq 1) { return 'reparse', 'cache' }
    return 'cache', 'reparse'
}

foreach ($model in 'table', 'graph') {
    if ($Group -in 'all', 'cold') {
        for ($trial = 1; $trial -le $ColdSamples; $trial++) {
            foreach ($strategy in (Get-Strategies $trial)) {
                Invoke-Sample $strategy $model cold 1 $trial
            }
        }
    }
    if ($Group -in 'all', 'repeat') {
        $iterations = if ($model -eq 'table') { 96 } else { 16 }
        for ($trial = 1; $trial -le $Repetitions; $trial++) {
            foreach ($strategy in (Get-Strategies $trial)) {
                Invoke-Sample $strategy $model repeat $iterations $trial
            }
        }
    }
}
if ($Group -in 'all', 'churn') {
    foreach ($iterations in 128, 256) {
        foreach ($workload in 'churn', 'parallel-churn') {
            foreach ($strategy in 'reparse', 'cache') {
                Invoke-Sample $strategy table $workload $iterations 1
            }
        }
    }
}
