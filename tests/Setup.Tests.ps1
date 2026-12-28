# Run on the matching native Windows machine. No vendor agreement is accepted.
param([Parameter(Mandatory=$true)][string]$Installer,[switch]$CheckDownloads)
$ErrorActionPreference='Stop'
$exe=(Resolve-Path -LiteralPath $Installer).Path
$assembly=[Reflection.Assembly]::LoadFile($exe)
$type=$assembly.GetType('Setup',$true)
$plan=$type.GetMethod('Load',[Reflection.BindingFlags]'Static,NonPublic').Invoke($null,$null)
$window=$assembly.GetType('Window',$true)
$dialog=[Activator]::CreateInstance($window,[Reflection.BindingFlags]'NonPublic,Instance',$null,@($plan),$null)
try{
    $button=$window.GetField('install',[Reflection.BindingFlags]'Instance,NonPublic').GetValue($dialog)
    $box=$window.GetField('accept',[Reflection.BindingFlags]'Instance,NonPublic').GetValue($dialog)
    if($button.Enabled -or $box.Checked){throw 'Setup must default to no consent'}
    $dialog.CreateControl()
    if($dialog.Text -notlike "*$($plan.arch)*"){throw 'Setup title does not identify architecture'}
}finally{$dialog.Dispose()}

$id='OWY-Test-'+[Guid]::NewGuid().ToString('N')
$root=Join-Path ([IO.Path]::GetTempPath()) $id
$key="Software\$id"
$test=[Microsoft.Win32.Registry]::CurrentUser.CreateSubKey($key)
try{
    $stage="$root\app\stage"
    $menu="$root\Programs"
    New-Item -ItemType Directory -Path $stage,$menu -Force|Out-Null
    $fixture="$stage\OWY.exe"
    [IO.File]::WriteAllText($fixture,'synthetic file')
    $verify=$type.GetMethod('Verify',[Reflection.BindingFlags]'Static,NonPublic')
    $rejected=$false
    try{[void]$verify.Invoke($null,[string[]]@($fixture,('0'*64)))}
    catch{if($_.Exception.GetBaseException().Message -notmatch 'Checksum mismatch'){throw};$rejected=$true}
    if(!$rejected){throw 'Bad checksum accepted'}
    $activate=$type.GetMethod('Activate',[Reflection.BindingFlags]'Instance,NonPublic')
    $settings='{"launch_at_sign_in":true}'
    [IO.File]::WriteAllText("$root\settings.json",$settings)
    [IO.File]::WriteAllText("$root\app\current.txt",'previous')
    $target=$activate.Invoke($plan,@([string]$stage,[string]$root,[string]$menu,$test))
    if(!(Test-Path "$menu\OWY.lnk") -or !(Test-Path $target)){throw 'Activation failed'}
    $shortcut=(New-Object -ComObject WScript.Shell).CreateShortcut("$menu\OWY.lnk")
    if($shortcut.TargetPath -ne $target -or $shortcut.Arguments){throw 'Invalid shortcut'}
    $gpu=$test.OpenSubKey('Software\Microsoft\DirectX\UserGpuPreferences')
    $run=$test.OpenSubKey('Software\Microsoft\Windows\CurrentVersion\Run')
    if($gpu.GetValue($target) -ne 'GpuPreference=1;' -or $run.GetValue('OWY') -ne ('"'+$target+'" --background')){throw 'Preferences did not follow update'}
    if([IO.File]::ReadAllText("$root\settings.json") -ne $settings){throw 'Replaced settings'}
    $gpu.Dispose();$run.Dispose()
    $prior=[IO.File]::ReadAllText("$root\app\current.txt")
    $plan.version='0.0.0'
    New-Item -ItemType Directory $stage|Out-Null
    $failed=$false
    try{[void]$activate.Invoke($plan,@([string]$stage,[string]$root,[string]"$root\missing\menu",$test))}
    catch{$failed=$true}
    if(!$failed -or !(Test-Path $stage) -or !(Test-Path $target) -or [IO.File]::ReadAllText("$root\app\current.txt") -ne $prior){throw 'Rollback failed'}
    if($CheckDownloads){
        $process=Start-Process $exe -ArgumentList '--verify' -RedirectStandardOutput "$root\out.txt" -RedirectStandardError "$root\err.txt" -PassThru -Wait
        Get-Content "$root\out.txt"
        if($process.ExitCode){throw (Get-Content "$root\err.txt" -Raw)}
    }
    Write-Output "OWY $($plan.arch) setup checks passed."
}finally{
    $test.Dispose()
    [Microsoft.Win32.Registry]::CurrentUser.DeleteSubKeyTree($key)
    if(Test-Path $root){Remove-Item -LiteralPath $root -Recurse -Force}
}
