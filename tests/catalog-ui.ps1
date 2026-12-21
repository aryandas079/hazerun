param([switch]$Android,[string]$Executable)
$ErrorActionPreference='Stop'
Add-Type -AssemblyName UIAutomationClient,UIAutomationTypes
$root = Join-Path (Resolve-Path .) ('out\ui-'+[guid]::NewGuid().ToString('N'))
$env:HAZERUN_HOME=(New-Item -ItemType Directory -Path $root).FullName
$env:ANDROID_AVD_HOME=(New-Item -ItemType Directory -Path "$root\avd").FullName
if(!$Executable){$Executable=Join-Path (Get-AppxPackage AryanDas.HazeRun).InstallLocation 'HazeRun.exe'}
$p=Start-Process -FilePath $Executable -PassThru
try {
for($i=0;$i -lt 30;$i++){Start-Sleep -Milliseconds 500;$p.Refresh(); if($p.MainWindowHandle -ne 0 -and (Test-Path "$root\library.db")){break}}
if(!(Test-Path "$root\library.db")){throw 'Profile check failed'}
$win=[Windows.Automation.AutomationElement]::FromHandle($p.MainWindowHandle)
function Find-UiName($name,$scope=$win) { $scope.FindFirst([Windows.Automation.TreeScope]::Descendants,[Windows.Automation.PropertyCondition]::new([Windows.Automation.AutomationElement]::NameProperty,$name)) }
function Show-UiList { $win.FindAll([Windows.Automation.TreeScope]::Descendants,[Windows.Automation.Condition]::TrueCondition)|ForEach-Object { if($_.Current.Name){"$($_.Current.ClassName) $($_.Current.Name)"}} |Where-Object {$_ -notmatch 'LibraryRow|NamedContainerAutomationPeer'}|Select-Object -First 28 }
function Invoke-UiElement($el){
    $pattern=$null
    if($el.TryGetCurrentPattern([Windows.Automation.InvokePattern]::Pattern,[ref]$pattern)){ $pattern.Invoke() }
    else{ $el.GetCurrentPattern([Windows.Automation.SelectionItemPattern]::Pattern).Select() }
}
function Open-Navigation {
    $toggle=Find-UiName 'Open Navigation'
    if($toggle){ Invoke-UiElement $toggle; Start-Sleep -Milliseconds 550 }
}
Start-Sleep -Seconds 3

function Find-ButtonText($pattern){
    $win.FindAll([Windows.Automation.TreeScope]::Descendants,[Windows.Automation.PropertyCondition]::new([Windows.Automation.AutomationElement]::ControlTypeProperty,[Windows.Automation.ControlType]::Button))|Where-Object {$_.Current.Name -like $pattern}|Select-Object -First 1
}
Open-Navigation
if(Find-UiName 'Alternative OS'){throw 'Separate menu entry still present'}
$category=if($Android){'Android'}else{'BSD & Unix'}
$nav=Find-UiName $category
if(!$nav){Show-UiList;throw 'Missing navigation item'}
Invoke-UiElement $nav
Start-Sleep -Seconds 2
$title=if($Android){'Android 11'}else{'Haiku'}
$button=Find-ButtonText "$title,*Download & Install"
if(!$button){Show-UiList;throw 'No install button'}
"Clicking $($button.Current.Name)"
Invoke-UiElement $button
if($Android){
    for($i=0;$i -lt 45;$i++){
        Start-Sleep -Seconds 1
        if(Find-ButtonText 'Accept & install'){"PASS Android 11 reached SDK approval";return}
        if(Find-ButtonText 'Android 11,*Play'){"PASS Android 11 created and registered";return}
    }
    Show-UiList;throw 'Android click not processed'
}
Start-Sleep -Milliseconds 500
$queue=Find-ButtonText 'FreeDOS,*Download & Install'
if(!$queue){Show-UiList; throw 'FreeDOS unavailable'}
Invoke-UiElement $queue
Start-Sleep -Milliseconds 500
if(!(Find-ButtonText 'FreeDOS,*Queued')){Show-UiList;throw 'Queue did not update'}
"PASS FreeDOS queued"
Open-Navigation
Invoke-UiElement (Find-UiName 'Download Manager')
for($i=0;$i -lt 35;$i++){
    Start-Sleep -Milliseconds 750
    $part=Get-ChildItem -LiteralPath $root -Recurse -Filter '*.partial' | Select-Object -First 1
    if($part){
        try{ $f=[IO.File]::Open($part.FullName,'Open','Read','ReadWrite, Delete');$count=$f.Length;$f.Dispose() }catch{continue}
        if($count -gt 0){
            "PASS Haiku transfer $count bytes"
            $remove=Find-ButtonText 'FreeDOS,*Remove'
            if(!$remove){Show-UiList;throw 'Queued release missing'}
            Invoke-UiElement $remove
            Start-Sleep -Milliseconds 450
            if(Find-ButtonText 'FreeDOS,*Remove'){throw 'Remove failed'}
            "PASS removed pending install"
            Invoke-UiElement (Find-ButtonText 'Pause')
            Start-Sleep -Seconds 2
            return
        }
    }
}
Show-UiList; throw 'No Haiku transfer'
}finally{if(!$p.HasExited){[void]$p.CloseMainWindow()};$p.Dispose()}
