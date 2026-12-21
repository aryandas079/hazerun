param(
 [ValidateSet("Check","Create","Start","Stop","Pause","Resume","Restart","Eject","Status","Snapshot")]
 [string]$Action,
 [ValidatePattern('^HazeRun-[a-f0-9]{32}$')][string]$Name,
 [string]$VmId,[string]$Folder,[string]$Iso,[int]$Ram,[int]$Cpu,[int]$Disk
)
$ErrorActionPreference='Stop'
if(!(Get-Module -ListAvailable Hyper-V)){throw 'Hyper-V tools unavailable. Use supported Windows Pro or Enterprise with Hyper-V and virtualization enabled.'}
Import-Module Hyper-V
Get-VMHost -ErrorAction Stop | Out-Null
if($Action -eq 'Check'){return}
if(!$Name){throw 'No managed name'}
if($Action -eq 'Create'){
    if($Ram -lt 4096 -or $Cpu -lt 2 -or $Disk -lt 64){throw 'Windows 11 needs at least 4096 MB, 2 virtual processors and a 64 GB disk.'}
    if(!(Test-Path -LiteralPath $Iso -PathType Leaf)){throw 'Media missing'}
    $switch=Get-VMSwitch -Name 'Default Switch' -ErrorAction Stop
    if(Get-VM -Name $Name -ErrorAction SilentlyContinue){throw 'Name already in use'}
    $vm=New-VM -Name $Name -Generation 2 -Path $Folder -NewVHDPath (Join-Path $Folder 'system.vhdx') -NewVHDSizeBytes ($Disk*1GB) -MemoryStartupBytes ($Ram*1MB)
    $identity=[IO.File]::Open((Join-Path $Folder 'hyper-id.txt'),[IO.FileMode]::CreateNew)
    try { $data=[Text.Encoding]::ASCII.GetBytes($vm.Id.ToString()); $identity.Write($data,0,$data.Length); $identity.Flush($true) } finally { $identity.Dispose() }
    Set-VMProcessor -VM $vm -Count $Cpu
    Set-VMKeyProtector -VM $vm -NewLocalKeyProtector
    Enable-VMTPM -VM $vm
    $dvd=Add-VMDvdDrive -VM $vm -Path $Iso -Passthru
    Set-VMFirmware -VM $vm -EnableSecureBoot On -SecureBootTemplate MicrosoftWindows -FirstBootDevice $dvd
    Connect-VMNetworkAdapter -VM $vm -SwitchName $switch.Name
    if((Get-VMDvdDrive -VM $vm).Path -ne $Iso){throw 'Media not attached'}
} else {
    $vm=Get-VM -Id ([guid]$VmId) -ErrorAction Stop
}
if($vm.Name -ne $Name -or $vm.Generation -ne 2 -or (Get-VMHardDiskDrive -VM $vm).Path -ne (Join-Path $Folder 'system.vhdx')){throw 'Identity or disk changed'}
if($Action -in @('Create','Start')){
    if((Get-VMFirmware -VM $vm).SecureBoot -ne 'On' -or !(Get-VMSecurity -VM $vm).TpmEnabled){throw 'Verify TPM and Secure Boot'}
    if(!(Get-VMNetworkAdapter -VM $vm).SwitchName){throw 'Network switch missing'}
}
switch($Action){
 'Start' {Start-VM -VM $vm}
 'Stop' {Stop-VM -VM $vm -Confirm:$false}
 'Pause' {Suspend-VM -VM $vm}
 'Resume' {Resume-VM -VM $vm}
 'Restart' {Restart-VM -VM $vm -Confirm:$false}
 'Eject' {Get-VMDvdDrive -VM $vm | Set-VMDvdDrive -Path $null}
 'Snapshot' {Checkpoint-VM -VM $vm}
 'Status' {$vm.State.ToString()}
}
