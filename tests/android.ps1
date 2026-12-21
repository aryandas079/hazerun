param([string]$Sdk="$env:LOCALAPPDATA\Android\Sdk",[switch]$WithApk,[switch]$CreateDevice)
$ErrorActionPreference="Stop"
$folder=Join-Path (Resolve-Path .) ("out\android-"+[guid]::NewGuid().ToString('N'))
$env:ANDROID_AVD_HOME=Join-Path $folder 'avd'
$env:ANDROID_USER_HOME=$folder
$env:ANDROID_HOME=$Sdk
$env:HAZERUN_SMOKE='1'
$env:ANDROID_EMULATOR_HOME=$folder
$listener=[Net.Sockets.TcpListener]::new([Net.IPAddress]::Loopback,0)
$listener.Start()
$env:ANDROID_ADB_SERVER_PORT=[string]$listener.LocalEndpoint.Port
$listener.Stop()
$env:ADB_SERVER_SOCKET="tcp:localhost:$env:ANDROID_ADB_SERVER_PORT"
$image=Get-ChildItem "$Sdk\system-images" -Recurse -Filter system.img |
 Where-Object {$_.Directory.Name -eq 'x86_64'} | Select-Object -First 1
if(!$image){throw 'Need installed Android x86_64 SDK image'}
$relative=$image.Directory.FullName.Substring($Sdk.Length+1)
$api=$image.Directory.Parent.Parent.Name
$name="HazeRunTest_"+[guid]::NewGuid().ToString('N')
if(Get-Process -Name emulator,qemu-system-x86_64 -ErrorAction SilentlyContinue){throw 'Wait for other lab tests to finish.'}
$env:HAZERUN_HOME=$folder
$avd=Join-Path $env:ANDROID_AVD_HOME "$name.avd"
if ($CreateDevice) {
    New-Item -ItemType Directory -Path $env:ANDROID_AVD_HOME | Out-Null
    $env:HAZERUN_TEST_IMAGE=$relative.Replace('\',';')
} else {
New-Item -ItemType Directory -Path $avd | Out-Null
@"
avd.ini.encoding=UTF-8
path=$avd
target=$api
"@ | Set-Content "$env:ANDROID_AVD_HOME\$name.ini" -Encoding ascii
@"
AvdId=$name
avd.ini.displayname=$name
abi.type=x86_64
hw.cpu.arch=x86_64
hw.cpu.ncore=2
hw.ramSize=2048
hw.lcd.width=720
hw.lcd.height=1280
hw.lcd.density=320
hw.gpu.enabled=yes
hw.gpu.mode=software
disk.dataPartition.size=6G
image.sysdir.1=$relative\
tag.id=$($image.Directory.Parent.Name)
"@ | Set-Content "$avd\config.ini" -Encoding ascii
    $env:HAZERUN_TEST_IMAGE=$null
}
Write-Output $folder
$env:HAZERUN_TEST_APK=$null
if($WithApk){
    $tools=Get-ChildItem "$Sdk\build-tools" -Directory | Sort-Object Name -Descending | Select-Object -First 1 -ExpandProperty FullName
    $java="$env:ProgramFiles\Android\Android Studio\jbr\bin"
    $jar=Get-ChildItem "$Sdk\platforms\*\android.jar" | Sort-Object FullName -Descending | Select-Object -First 1 -ExpandProperty FullName
    @'
<manifest xmlns:android="http://schemas.android.com/apk/res/android" package="org.hazerun.smoke" android:versionCode="1" android:versionName="1.0">
    <uses-sdk android:minSdkVersion="28" android:targetSdkVersion="36"/>
    <application android:hasCode="false" android:label="HazeRun Smoke">
        <activity android:name="android.app.Activity" android:exported="true">
            <intent-filter>
                <action android:name="android.intent.action.MAIN"/>
                <category android:name="android.intent.category.LAUNCHER"/>
            </intent-filter>
        </activity>
    </application>
</manifest>
'@ | Set-Content "$folder\AndroidManifest.xml" -Encoding ascii
    & "$tools\aapt2.exe" link -I $jar --manifest "$folder\AndroidManifest.xml" -o "$folder\unsigned.apk"
    if($LASTEXITCODE){throw 'APK packaging failed'}
    & "$java\keytool.exe" -genkeypair -alias test -keystore "$folder\test.p12" -storepass android -keyalg RSA -validity 2 -dname 'CN=HazeRun Smoke'
    if($LASTEXITCODE){throw 'Test signer unavailable'}
    $env:HAZERUN_TEST_APK="$folder\test.apk"
    & "$java\java.exe" -jar "$tools\lib\apksigner.jar" sign --ks "$folder\test.p12" --ks-pass pass:android --out $env:HAZERUN_TEST_APK "$folder\unsigned.apk"
    if($LASTEXITCODE){throw 'Signing test fixture failed'}
}
try {
    dotnet run --project tests/HazeRun.Checks -c Release -- android $Sdk $name
    $result=$LASTEXITCODE
} finally {
    & "$Sdk\platform-tools\adb.exe" -P $env:ANDROID_ADB_SERVER_PORT kill-server
}
exit $result
