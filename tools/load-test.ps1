param(
    [string]$BaseUrl = "http://localhost:17080",
    [string[]]$Paths = @("/", "/Courts"),
    [int]$TotalRequests = 200,
    [int]$Concurrency = 20,
    [int]$TimeoutSeconds = 15
)

$ErrorActionPreference = "Stop"
$BaseUrl = $BaseUrl.TrimEnd("/")

Write-Host "Load test: $TotalRequests requests, concurrency=$Concurrency -> $BaseUrl ($($Paths -join ', '))"

$urls = for ($i = 0; $i -lt $TotalRequests; $i++) {
    "$BaseUrl$($Paths[$i % $Paths.Count])"
}

$swTotal = [System.Diagnostics.Stopwatch]::StartNew()
$results = $urls | ForEach-Object -ThrottleLimit $Concurrency -Parallel {
    $sw = [System.Diagnostics.Stopwatch]::StartNew()
    $status = ""
    try {
        $resp = Invoke-WebRequest -Uri $_ -TimeoutSec $using:TimeoutSeconds -SkipCertificateCheck -UseBasicParsing -MaximumRedirection 0
        $status = "HTTP $([int]$resp.StatusCode)"
    }
    catch {
        if ($_.Exception.Response) {
            $status = "HTTP $([int]$_.Exception.Response.StatusCode)"
        } else {
            $status = "ERR: $($_.Exception.GetType().Name)"
        }
    }
    finally {
        $sw.Stop()
    }
    [pscustomobject]@{ Status = $status; Ms = $sw.Elapsed.TotalMilliseconds }
}
$swTotal.Stop()

$sorted = @($results | ForEach-Object { $_.Ms } | Sort-Object)
function Percentile([double[]]$data, [double]$p) {
    if ($data.Length -eq 0) { return 0 }
    $idx = [Math]::Min($data.Length - 1, [Math]::Max(0, [int][Math]::Ceiling($p * $data.Length) - 1))
    return [Math]::Round($data[$idx], 2)
}

$rps = [Math]::Round($TotalRequests / [Math]::Max(0.001, $swTotal.Elapsed.TotalSeconds), 2)
$avg = if ($sorted.Length -gt 0) { [Math]::Round(($sorted | Measure-Object -Average).Average, 2) } else { 0 }

Write-Host ""
Write-Host "=== RESULT ==="
Write-Host ("Total time : {0:N2} s" -f $swTotal.Elapsed.TotalSeconds)
Write-Host ("Throughput : {0:N2} req/s" -f $rps)
Write-Host ("Latency ms : avg={0}  p50={1}  p95={2}  p99={3}  max={4}" -f $avg, (Percentile $sorted 0.50), (Percentile $sorted 0.95), (Percentile $sorted 0.99), (Percentile $sorted 1.00))
Write-Host "Status codes:"
$results | Group-Object Status | Sort-Object Name | ForEach-Object {
    Write-Host ("  {0}: {1}" -f $_.Name, $_.Count)
}
