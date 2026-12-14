#Requires -Version 7.4
param(
    [Parameter(Mandatory)][string]$RabbitHome,
    [Parameter(Mandatory)][string]$ErlangHome,
    [Parameter(Mandatory)][string]$RedisServer,
    [Parameter(Mandatory)][string]$Browser,
    [ValidatePattern("^[a-zA-Z0-9_.~=|]+$")][string]$TestFilter
)
$ErrorActionPreference = 'Stop'
$root = (Resolve-Path "$PSScriptRoot/../..").Path
$run = [IO.Directory]::CreateTempSubdirectory('NebimLab-Verify-').FullName
Write-Output "Artifacts: $run"
$owned = [Collections.Generic.List[Diagnostics.Process]]::new()

function Get-LoopbackPort {
    $listener = [Net.Sockets.TcpListener]::new([Net.IPAddress]::Loopback, 0)
    try { $listener.Start(); return $listener.LocalEndpoint.Port }
    finally { $listener.Stop() }
}

function Wait-ForListener($child, $port) {
    for ($i = 0; $i -lt 120; $i++) {
        if ($child.HasExited) { throw "Service exited. Inspect logs in $run" }
        $socket = [Net.Sockets.TcpClient]::new()
        try {
            $socket.Connect('127.0.0.1', $port)
            return
        } catch { Start-Sleep -Milliseconds 300 }
        finally { $socket.Dispose() }
    }
    throw "Service startup timed out on $port"
}

function Start-TestBroker($name) {
    $dir = (New-Item -ItemType Directory -Path "$run/$name").FullName
    $port = Get-LoopbackPort
    $dist = Get-LoopbackPort
    @(
        "listeners.tcp.default = 127.0.0.1:$port"
        "distribution.listener.interface = 127.0.0.1"
        "distribution.listener.port_range.min = $dist"
        "distribution.listener.port_range.max = $dist"
    ) | Set-Content "$dir/rabbitmq.conf" -Encoding ascii
    $settings = @{
        ERLANG_HOME = $ErlangHome
        ERL_EPMD_ADDRESS = '127.0.0.1'
        ERL_EPMD_PORT = [string]$epmdPort
        RABBITMQ_NODENAME = "nl$([guid]::NewGuid().ToString('N'))@localhost"
        RABBITMQ_BASE = $dir
        RABBITMQ_CONFIG_FILE = "$dir\rabbitmq.conf"
        RABBITMQ_MNESIA_BASE = "$dir\db"
        RABBITMQ_LOG_BASE = "$dir\log"
        RABBITMQ_SERVER_ADDITIONAL_ERL_ARGS = "+S 2:2 -setcookie $cookie"
    }
    $child = Start-Process -FilePath "$RabbitHome\sbin\rabbitmq-server.bat" -Environment $settings -WorkingDirectory $dir -WindowStyle Hidden -PassThru -RedirectStandardOutput "$dir/out.log" -RedirectStandardError "$dir/err.log"
    $owned.Add($child)
    Wait-ForListener $child $port
    return @{ Child = $child; Uri = "amqp://guest:guest@127.0.0.1:$port/" }
}

function Stop-TestProcess($child) {
    if ($owned.Contains($child) -and !$child.HasExited) {
        $child.Kill($true)
        $child.WaitForExit()
    }
}

Push-Location $root
try {
    $cookie = [guid]::NewGuid().ToString('N')
    $epmdPort = Get-LoopbackPort
    $epmdExe = Get-ChildItem "$ErlangHome/erts-*/bin/epmd.exe" | Select-Object -First 1
    $epmd = Start-Process $epmdExe.FullName -ArgumentList "-address 127.0.0.1 -port $epmdPort" -WindowStyle Hidden -PassThru
    $owned.Add($epmd)
    Wait-ForListener $epmd $epmdPort
    $redisPort = Get-LoopbackPort
    $redis = Start-Process $RedisServer -ArgumentList "--bind 127.0.0.1 --port $redisPort" -WorkingDirectory $run -PassThru -WindowStyle Hidden -RedirectStandardOutput "$run/redis.log" -RedirectStandardError "$run/redis.err"
    $owned.Add($redis)
    Wait-ForListener $redis $redisPort
    $primary = Start-TestBroker 'primary'
    $source = Start-TestBroker 'source'
    $signal = "$run/loss"
    $settings = @{
        NebimLab_TestSqlServer = 'Server=lpc:localhost;Database=tempdb;Integrated Security=True;Encrypt=True;TrustServerCertificate=True'
        NebimLab_TestBrowserScript = "$root\tools\panel-smoke\panel-workflow.cjs"
        NebimLab_TestBrowserExecutable = $Browser
        NebimLab_TestRedis = "127.0.0.1:$redisPort"
        NebimLab_TestRabbitMq = $primary.Uri
        NebimLab_LostBroker = $source.Uri
        NebimLab_LossSignal = $signal
    }
    $arguments = 'test NebimLab.sln -c Release --no-restore --settings tools/verification/coverage.runsettings --collect:"Code Coverage" --logger "trx;LogFileName=release.trx" --results-directory "' + $run + '"'
    if ($TestFilter) { $arguments += " --filter $TestFilter" }
    $test = Start-Process dotnet -ArgumentList $arguments -Environment $settings -WindowStyle Hidden -PassThru -RedirectStandardOutput "$run/test.log" -RedirectStandardError "$run/test.err"
    $owned.Add($test)
    $deadline = [datetime]::UtcNow.AddMinutes(12)
    while (!$test.WaitForExit(250)) {
        if ([datetime]::UtcNow -gt $deadline) { throw "Test timeout." }
        if ((Test-Path -LiteralPath $signal) -and !(Test-Path -LiteralPath "$signal.offline") -and !(Test-Path -LiteralPath "$signal.failed")) {
            if ($source.Child.HasExited) {
                New-Item -Path "$signal.failed" -ItemType File | Out-Null
            } else {
                Stop-TestProcess $source.Child
                New-Item -Path "$signal.offline" -ItemType File | Out-Null
            }
        }
    }
    Get-Content "$run/test.log", "$run/test.err"
    if ($test.ExitCode -eq 0) {
        [xml]$result = Get-Content "$run/release.trx" -Raw
        if ($result.TestRun.ResultSummary.Counters.notExecuted -ne '0') { throw "Tests were skipped." }
        $report = Get-ChildItem "$run/*/*.cobertura.xml" | Select-Object -First 1
        [xml]$coverage = Get-Content $report.FullName -Raw
        if (!$coverage.coverage.'lines-valid') { throw "Missing coverage data." }
        $coverage.coverage.packages.package | Select-Object name, line-rate, branch-rate
        $coverage.coverage | Select-Object lines-covered, lines-valid, line-rate, branch-rate | Format-List
    }
    if ($test.ExitCode -ne 0) { throw "Test exit code: $($test.ExitCode)" }
}
finally {
    for ($i = $owned.Count - 1; $i -ge 0; $i--) { Stop-TestProcess $owned[$i] }
    Pop-Location
}
