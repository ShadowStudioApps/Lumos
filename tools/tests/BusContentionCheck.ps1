# PowerShell 7. Build with build.cmd testapp and run bin\test\Lumos.Test.exe first. Only acquires the existing mutex,
# never reads/writes the bus. Other monitoring tools can also be delayed.
$ErrorActionPreference = 'Stop'
if (Get-Process -Name Lumos -ErrorAction SilentlyContinue) { throw 'Exit the normal Lumos app before testing.' }
$lumos = Get-Process -Name Lumos.Test
if (@($lumos).Count -ne 1) { throw 'Expected one isolated Lumos.Test process' }
$clock = [Diagnostics.Stopwatch]::StartNew()
function Write-Check([string]$message) {
    Write-Output ("{0:yyyy-MM-dd HH:mm:ss.fff} {1}" -f (Get-Date), $message)
}
Write-Check "Watching Lumos PID $($lumos.Id)"
$held = 0
foreach ($second in 18,58,118,187,251,329,413,495,576,600) {
    while ($clock.Elapsed.TotalSeconds -lt $second) {
        if ($lumos.HasExited) { throw 'Lumos exited during the test' }
        Start-Sleep -Milliseconds 250
    }
    if ($second -eq 600) { break }
    if ($clock.Elapsed.TotalSeconds -gt ($second + 2)) { continue } # slept
    $mutex = [Threading.MutexAcl]::OpenExisting('Global\Access_SMBUS.HTP.Method',
        [Security.AccessControl.MutexRights]'Synchronize,Modify')
    try {
        try { $owned = $mutex.WaitOne(1000) }
        catch [Threading.AbandonedMutexException] { $owned = $true }
        if (!$owned) { Write-Check 'Another holder, skipping'; continue }
        try {
            $start = Get-Date
            [Threading.Thread]::Sleep(3000)
        } finally { $mutex.ReleaseMutex() }
        $held++
        Write-Check ("Released after 3 s hold starting {0:HH:mm:ss.fff}" -f $start)
    } finally { $mutex.Dispose() }
}
if ($lumos.HasExited -or !$held) { throw 'No live test result' }
Write-Check "Lumos PID $($lumos.Id) alive after 600 s, holds=$held"
