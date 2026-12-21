param([Parameter(Mandatory)][version]$Candidate)
$ErrorActionPreference = 'Stop'
$installed = Get-AppxPackage -Name AryanDas.HazeRun
if ($installed -and $Candidate -le [version]$installed.Version) {
    throw 'Upgrade blocked. The candidate identity must be strictly newer.'
}
$sessions = Get-CimInstance Win32_Process -Filter "Name='HazeRun.exe' OR Name='qemu-system-x86_64.exe'" |
    ForEach-Object {
        if ($_.Name -eq 'HazeRun.exe') {
            if ($_.CommandLine -match '--vm-worker') { 'worker' } else { 'GUI or unknown HazeRun process' }
        } elseif (!$_.CommandLine -or $_.CommandLine -match 'HazeRun-[a-f0-9]{32}') { 'managed or unidentified QEMU guest' }
    }
if ($sessions) {
    throw ("Upgrade deferred. Verify guest shutdown and close HazeRun. Active processes include " + ($sessions -join ', '))
}
"No active HazeRun processes detected. Version check passed. This command does not install the package."
