# Offline smoke test. Does not connect to SOLIDWORKS or create a document.
param([string]$Executable = (Join-Path $PSScriptRoot 'bin\sw-local.exe'))
$ErrorActionPreference = 'Stop'
$utf8 = [Text.UTF8Encoding]::new($false)
$spec = Get-Content -Raw -Encoding UTF8 -LiteralPath (Join-Path $PSScriptRoot 'tools.json') | ConvertFrom-Json
$messages = @(
    @{jsonrpc='2.0';id=1;method='initialize';params=@{protocolVersion='2025-06-18';capabilities=@{};clientInfo=@{name='offline-check';version='1.0'}}}
    @{jsonrpc='2.0';method='notifications/initialized';params=@{}}
    @{jsonrpc='2.0';id=2;method='tools/list';params=@{}}
    @{jsonrpc='2.0';id=3;method='tools/call';params=@{name='sw_open';arguments=@{name='probe';kind='invalid'}}}
    @{jsonrpc='2.0';id=4;method='ping';params=@{}}
)
$start = [Diagnostics.ProcessStartInfo]::new()
$start.FileName = (Resolve-Path -LiteralPath $Executable).Path
$start.UseShellExecute = $false
$start.CreateNoWindow = $true
$start.RedirectStandardInput = $true
$start.RedirectStandardOutput = $true
$start.StandardOutputEncoding = $utf8
$process = [Diagnostics.Process]::new()
$process.StartInfo = $start
try {
    if (-not $process.Start()) { throw 'Unable to start MCP server' }
    $reading = $process.StandardOutput.ReadToEndAsync()
    $wire = (($messages | ForEach-Object { ConvertTo-Json -InputObject $_ -Compress -Depth 10 }) -join [char]10) + [char]10
    $bytes = $utf8.GetBytes($wire)
    $process.StandardInput.BaseStream.Write($bytes, 0, $bytes.Length)
    $process.StandardInput.BaseStream.Close()
    if (-not $process.WaitForExit(15000)) {
        $process.Kill()
        throw 'Smoke test timed out'
    }
    if ($process.ExitCode -ne 0) { throw "Server exited with code $($process.ExitCode)" }
    $raw = $reading.GetAwaiter().GetResult()
    $reply = @($raw -split '\r?\n' | Where-Object { $_.Trim() } | ForEach-Object { $_ | ConvertFrom-Json })
    if (($reply.id -join ',') -ne '1,2,3,4') { throw 'Unexpected JSON-RPC response order' }
    if ($reply[0].result.serverInfo.name -ne 'solidworks-local') { throw 'Server name mismatch' }
    $listed = @($reply[1].result.tools)
    if ($listed.Count -ne 14 -or (Compare-Object $spec.tools.name $listed.name)) { throw 'Tool list mismatch' }
    if ($listed[0].description -ne $spec.tools[0].description) { throw 'UTF-8 mismatch' }
    if ($reply[2].result.isError -ne $true) { throw 'Invalid kind was accepted' }
    if ($null -eq $reply[3].result) { throw 'Ping failed after invalid request' }
    Write-Output "PASS  solidworks-local $($reply[0].result.serverInfo.version) | $($listed.Count) tools | UTF-8 | bad input rejected | ping"
} finally {
    $process.Dispose()
}
