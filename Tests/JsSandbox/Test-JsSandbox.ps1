param(
    [Parameter(Mandatory = $true)][string]$JsSandboxExe,
    [Parameter(Mandatory = $true)][string]$WorkDirectory
)

$ErrorActionPreference = 'Stop'
$exe = (Resolve-Path -LiteralPath $JsSandboxExe).ProviderPath
$root = (Resolve-Path -LiteralPath $WorkDirectory).ProviderPath
$run = Join-Path $root ('JsSandbox-test-' + [Guid]::NewGuid().ToString('N'))
[IO.Directory]::CreateDirectory($run) | Out-Null

function Invoke-Case([string]$Name, [string]$Script, [string]$Expected, [int]$Timeout = 15, [int]$Memory = 1024) {
    $source = Join-Path $run ($Name + '.js')
    $output = Join-Path $run ($Name + '.json')
    [IO.File]::WriteAllText($source, $Script, [Text.UTF8Encoding]::new($false))
    & $exe $source $output --timeout-seconds $Timeout --memory-mib $Memory
    $exitCode = $LASTEXITCODE
    $result = Get-Content -LiteralPath $output -Raw -Encoding UTF8 | ConvertFrom-Json
    if ($result.Status -ne $Expected -or $result.ExitCode -ne $exitCode -or
        (($result.Status -eq 'ok') -ne ($exitCode -eq 0))) {
        throw "$Name returned '$($result.Status)' (exit $exitCode). Expected '$Expected'. Artifacts: $run"
    }
    if ((Get-Item -LiteralPath $output).Length -gt 1MB) {
        throw "$Name exceeded the result size limit."
    }
    $profileRoot = Join-Path $run '.JsSandbox'
    if ((Test-Path -LiteralPath $profileRoot) -and @(Get-ChildItem -LiteralPath $profileRoot -Directory -Force).Count -ne 0) {
        throw "$Name left a browser profile or workspace after exit."
    }
    Write-Host "PASS $Name ($Expected)"
    return $result
}

$result = Invoke-Case 'normal' @'
export function run(measure) {
    const value = measure("sample", "sort", 1, () => [5, 1, 4, 2, 3].sort((left, right) => left - right));
    return { value };
}
'@ 'ok'
if (($result.Result.value -join ',') -ne '1,2,3,4,5' -or @($result.Measurements).Count -ne 1 -or $result.Measurements[0].elapsedMilliseconds -lt 0) {
    throw 'Unexpected result for the normal calculation.'
}

$null = Invoke-Case 'exception' 'export function run() { throw new Error("test error"); }' 'javascript-error'
$null = Invoke-Case 'timeout' 'export function run() { while (true) {} }' 'timeout' 10
$null = Invoke-Case 'memory' @'
export function run() {
    const buffers = [];
    while (true) {
        const buffer = new Uint8Array(16 * 1024 * 1024);
        buffer.fill(1);
        buffers.push(buffer);
    }
}
'@ 'memory-limit' 30
$null = Invoke-Case 'output' 'export function run() { return "x".repeat(2 * 1024 * 1024); }' 'output-limit'

$sentinel = Join-Path $run 'local-file.txt'
[IO.File]::WriteAllText($sentinel, 'host-only', [Text.UTF8Encoding]::new($false))
$fileUrl = [Uri]::new($sentinel).AbsoluteUri | ConvertTo-Json -Compress
$listener = [Net.Sockets.TcpListener]::new([Net.IPAddress]::Loopback, 0)
$listener.Start()
try {
    $port = $listener.LocalEndpoint.Port
    $script = @'
export async function run() {
    const denied = async (action) => {
        try { await action(); return false; } catch { return true; }
    };
    return {
        network: await denied(() => fetch("http://127.0.0.1:__PORT__/")),
        library: await denied(() => import("http://127.0.0.1:__PORT__/library.js")),
        file: await denied(() => fetch(__FILE_URL__)),
        dom: typeof document === "undefined",
        host: !globalThis.chrome?.webview,
        storage: !navigator.storage && typeof indexedDB === "undefined"
    };
}
'@
    $script = $script.Replace('__PORT__', [string]$port).Replace('__FILE_URL__', $fileUrl)
    $result = Invoke-Case 'isolation' $script 'ok'
    if ($listener.Pending() -or !$result.Result.network -or !$result.Result.library -or !$result.Result.file -or
        !$result.Result.dom -or !$result.Result.host -or !$result.Result.storage) {
        throw 'A denied Worker capability was accessible.'
    }
}
finally {
    $listener.Stop()
}

Write-Host "Results: $run"
