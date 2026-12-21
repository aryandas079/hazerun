param([string]$Version = "1.0.4.0", [switch]$Compact)
$ErrorActionPreference = 'Stop'
$pkg = Get-AppxPackage -Name AryanDas.HazeRun
if (!$pkg -or $pkg.Version -ne $Version -or $pkg.Publisher -ne 'CN=Aryan Das') { throw 'Requested installed identity unavailable.' }
if (Get-Process -Name HazeRun -ErrorAction SilentlyContinue) { throw 'Defer testing while another GUI or worker is active.' }
$exe = Join-Path $pkg.InstallLocation 'HazeRun.exe'
$dll = Join-Path $pkg.InstallLocation 'HazeRun.dll'
if (![Text.Encoding]::Unicode.GetString([IO.File]::ReadAllBytes($dll)).Contains('HAZERUN_HOME')) {
    throw 'Cannot confirm test root support.'
}
Add-Type -AssemblyName UIAutomationClient,UIAutomationTypes
$root = Join-Path (Resolve-Path "$PSScriptRoot\..") ("out\checks\gui-" + [guid]::NewGuid().ToString('N'))
$env:HAZERUN_HOME = (New-Item -ItemType Directory -Path $root).FullName
$start = @{ FilePath = $exe; PassThru = $true }
if ($Compact) { $start.ArgumentList = '--compact' }
$watch = [Diagnostics.Stopwatch]::StartNew()
$process = Start-Process @start
try {
    while ($watch.Elapsed.TotalSeconds -lt 90) {
        if ($process.HasExited) { throw "Exited before displaying Home, code $($process.ExitCode)" }
        $process.Refresh()
        if ($process.MainWindowHandle -ne [IntPtr]::Zero) {
            $window = [Windows.Automation.AutomationElement]::FromHandle($process.MainWindowHandle)
            $homeElement = $window.FindFirst([Windows.Automation.TreeScope]::Descendants,
                [Windows.Automation.PropertyCondition]::new([Windows.Automation.AutomationElement]::NameProperty,'Home'))
            $search = $window.FindFirst([Windows.Automation.TreeScope]::Descendants,
                [Windows.Automation.PropertyCondition]::new([Windows.Automation.AutomationElement]::NameProperty,'Search'))
            if ($homeElement -and $search -and !$search.Current.IsOffscreen -and (Test-Path "$root\library.db")) {
                $rect = $window.Current.BoundingRectangle
                "PASS installed $Version, visible Home search, isolated database, $($rect.Width)x$($rect.Height), $($watch.ElapsedMilliseconds) ms, $($process.WorkingSet64) bytes"
                Get-FileHash -LiteralPath $exe,$dll | Select-Object -ExpandProperty Hash
                return
            }
        }
        Start-Sleep -Milliseconds 250
    }
    throw 'Visible Home and isolated library were not both observed.'
} finally {
    if (!$process.HasExited) { [void]$process.CloseMainWindow() }
    $process.Dispose()
}
