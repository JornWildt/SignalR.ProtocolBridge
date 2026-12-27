param([int]$Cycles = 100, [int]$Seconds = 60, [int]$Port = 5088)
$ErrorActionPreference = 'Stop'
Push-Location (Split-Path -Parent $PSScriptRoot)
try {
    & tests\SignalR.ProtocolBridge.Tests\bin\Release\net48\SignalR.ProtocolBridge.Tests.exe
    if ($LASTEXITCODE) { throw 'Unit tests failed' }
    $url = "http://127.0.0.1:$Port"
    foreach ($framework in 'net8.0','net10.0') {
        Write-Output "Testing $framework"
        $server = Start-Process dotnet -ArgumentList "tests/TestHub.Server/bin/Release/$framework/TestHub.Server.dll --urls $url" -PassThru -WindowStyle Hidden
        try {
            for ($i = 0; $i -lt 50; $i++) {
                if ($server.HasExited) { throw 'Server exited early' }
                try { if ((Invoke-RestMethod "$url/health" -TimeoutSec 1) -eq 'ready') { break } }
                catch { Start-Sleep -Milliseconds 200 }
            }
            if ($i -eq 50 -or $server.HasExited) { throw 'Server unavailable' }
            & samples\Net48.ConsoleClient\bin\Release\net48\Net48.ConsoleClient.exe "$url/hub"
            if ($LASTEXITCODE) { throw 'Sample failed' }
            & tests\SignalR.ProtocolBridge.IntegrationTests\bin\Release\net48\SignalR.ProtocolBridge.IntegrationTests.exe "$url/" $Cycles $Seconds
            if ($LASTEXITCODE) { throw "Integration tests failed on $framework" }
        } finally {
            if (!$server.HasExited) { $server.Kill(); $server.WaitForExit() }
            $server.Dispose()
        }
    }
} finally { Pop-Location }
