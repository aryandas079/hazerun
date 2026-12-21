param(
 [ValidateSet("Check","Create","Start","Stop","Pause","Resume","Restart","Eject","Status","Snapshot")]
 [string]$Action,
 [ValidatePattern('^HazeRun-[a-f0-9]{32}$')][string]$Name,
 [string]$Folder,[string]$Iso,[int]$Ram,[int]$Cpu,[int]$Disk
)
$ErrorActionPreference='Stop'
if(!(Get-Module -ListAvailable Hyper-V)){throw 'Hyper-V tools unavailable. Use supported Windows Pro or Enterprise with Hyper-V and virtualization enabled.'}
Import-Module Hyper-V
Get-VMHost -ErrorAction Stop | Out-Null
if($Action -eq 'Check'){return}
if(!$Name){throw 'No managed name'}
if($Action -eq 'Create'){
    if($Ram -lt 4096 -or $Cpu -lt 2 -or $Disk -lt 64){throw 'Windows 11 needs at least 4096 MB, 2 virtual processors and a 64 GB disk.'}
    $vm=New-VM -Name $Name -Generation 2 -Path $Folder -NewVHDPath (Join-Path $Folder 'system.vhdx') -NewVHDSizeBytes ($Disk*1GB) -MemoryStartupBytes ($Ram*1MB)
    Set-VMProcessor -VM $vm -Count $Cpu
    Set-VMKeyProtector -VM $vm -NewLocalKeyProtector
    Enable-VMTPM -VM $vm
    $dvd=Add-VMDvdDrive -VM $vm -Path $Iso -Passthru
    Set-VMFirmware -VM $vm -EnableSecureBoot On -SecureBootTemplate MicrosoftWindows -FirstBootDevice $dvd
    if(Get-VMSwitch -Name 'Default Switch' -ErrorAction SilentlyContinue){Connect-VMNetworkAdapter -VM $vm -SwitchName 'Default Switch'}
    return
}
$vm=Get-VM -Name $Name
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
