param(
 [Parameter(Mandatory)][string]$Installer,
 [Parameter(Mandatory)][string]$Base,
 [string]$Legacy,
 [ValidateSet('InstallOnly','Fresh','Upgrade','Rollback','Reinstall','Remove','Reconnect','Check','Tray','Crash')][string]$Mode='Fresh'
)
$ErrorActionPreference='Stop'
$root=[IO.Path]::GetFullPath($Base)
if((Split-Path $root -Leaf) -notmatch '^archive-setup-test-[a-zA-Z0-9-]+$'){throw 'Use a new archive-setup-test-* folder'}
$app=Join-Path $root $(if($Mode -eq "Upgrade" -or $Mode -eq "Rollback" -or (Test-Path -LiteralPath "$root\Legacy App") -or (Test-Path -LiteralPath "$root\Legacy App.alexish.json")){"Legacy App"}else{"Программа Archive Ω"})
$data=Join-Path $root 'База с пробелами'
$state="$app.alexish.json"
$env:CODEX_HOME=Join-Path $root 'unused'
$env:NO_PROXY='localhost,127.0.0.1'
$env:DOTNET_NOLOGO='1'
if(![IO.Path]::IsPathFullyQualified($Installer) -or !(Test-Path -LiteralPath $Installer)){throw 'Installer required'}
function Assert-Fixture {
 if([IO.File]::ReadAllText("$root\.fixture") -ne 'synthetic-only'){throw 'Not a fixture'}
 for($p=[IO.DirectoryInfo]::new($root);$p;$p=$p.Parent){
  if($p.Attributes -band [IO.FileAttributes]::ReparsePoint){throw 'Indirect test folder'}
 }
}
function Start-Installer([string]$Options) {
 Assert-Fixture
 $proc=Start-Process -FilePath $Installer -WindowStyle Hidden -ArgumentList "/S /PORTABLE $Options /D=$app" -Wait -PassThru
 "NSIS exit $($proc.ExitCode)"
 if($proc.ExitCode){throw 'Setup failed'}
 if(!(Test-Path -LiteralPath "$app\Alexish.Archive.exe")){throw 'Wrong target'}
}
function Test-App([string]$Folder,[bool]$Seed,[bool]$Automatic=$false,[bool]$Crash=$false){
 Assert-Fixture
 if(![IO.Path]::GetFullPath($Folder).StartsWith("$root\",[StringComparison]::OrdinalIgnoreCase)){throw 'External path'}
 $dataArg=if($Automatic){''}else{'--data "'+$Folder+'"'}
 $command="--headless --no-browser --no-collector $dataArg"
 if($Crash -and (Get-Content -LiteralPath "$app\.alexish-mode" -Raw) -ne 'portable'){throw 'Only portable tests'}
 $p=Start-Process -FilePath "$app\Alexish.Archive.exe" -WindowStyle Hidden -ArgumentList $command -PassThru
 $session=$null
 try{
  for($i=0;$i -lt 400;$i++){
   if($p.HasExited){throw "Early exit $($p.ExitCode)"}
   if(Test-Path -LiteralPath "$Folder\instance.json"){
    $info=Get-Content -LiteralPath "$Folder\instance.json" -Raw |ConvertFrom-Json
    if($info.pid -eq $p.Id){break}
   }
   Start-Sleep -Milliseconds 300
  }
  if($info.pid -ne $p.Id -or $info.url -notmatch '^http://127\.0\.0\.1:\d+$'){throw 'Not a local service'}
  $url=$info.url
  $boot=[Uri]((Get-Content -LiteralPath "$Folder\owner-open.url"|Where-Object { $_.StartsWith('URL=') }).Substring(4))
  if($boot.GetLeftPart([UriPartial]::Authority) -ne $url){throw 'Mismatched service'}
  $null=Invoke-RestMethod "$url/api/session" -NoProxy -Method Post -ContentType application/json -Body (@{token=$boot.Fragment.Substring(7)}|ConvertTo-Json) -SessionVariable session
  $h=@{'X-Archive-UI'='1'}
  if($Seed){
   $source='[{"id":"id1","title":"Synthetic archive","mapping":{"key":{"message":{"id":"m1","author":{"role":"user"},"content":{"parts":["SetupMarker"]}}}}}]'
   $null=Invoke-RestMethod "$url/api/import/ChatGPT?account=synthetic" -Method Post -WebSession $session -Headers $h -NoProxy -ContentType application/json -Body $source
  }
  $list=Invoke-RestMethod "$url/api/chats" -WebSession $session -NoProxy
  if(@($list).Count -ne 1 -or $list[0].title -ne 'Synthetic archive'){throw 'Lost chat'}
  $v=(Get-Item "$app\Alexish.Archive.dll").VersionInfo.ProductVersion
  "PASS $v · local archive, one synthetic chat"
  if($Crash){
   Assert-Fixture
   if($info.pid -ne $p.Id -or $p.Path -ne "$app\Alexish.Archive.exe" -or $p.HasExited){throw 'Not this test process'}
   $p.Kill()
   if(!$p.WaitForExit(30000)){throw 'Test still active'}
   return
  }
  if(!$Seed -and $v.StartsWith('0.4.0')){
   $other=Start-Process -FilePath "$app\Alexish.Archive.exe" -WindowStyle Hidden -ArgumentList $command -PassThru
   if(!$other.WaitForExit(30000) -or (Get-Content -LiteralPath "$Folder\instance.json" -Raw|ConvertFrom-Json).pid -ne $p.Id){throw 'Second instance'}
   'PASS duplicate service rejected'
  }
 }finally{
  if($null -ne $session -and !$p.HasExited -and $url){
   $null=Invoke-RestMethod "$url/api/shutdown" -Method Post -WebSession $session -Headers @{'X-Archive-UI'='1'} -NoProxy
   if(!$p.WaitForExit(90000)){throw 'Still active'}
   if(Test-Path "$Folder\database\postmaster.pid"){throw 'Active PostgreSQL'}
  }
 }
}
if($Mode -in 'InstallOnly','Fresh','Upgrade'){
 if(Test-Path -LiteralPath $root){throw 'Need a new folder'}
 [void][IO.Directory]::CreateDirectory($root)
 [IO.File]::WriteAllText("$root\.fixture","synthetic-only")
}
Assert-Fixture
switch($Mode){
 'InstallOnly'{
  Start-Installer '/LANG=1033'
  if((Get-Content -LiteralPath "$app\.alexish-mode" -Raw) -ne 'portable' -or
      (Get-Content -LiteralPath $state -Raw|ConvertFrom-Json).anchor -or
      !(Test-Path -LiteralPath "$app\Uninstall.exe") -or
      (Get-Item "$app\Alexish.Archive.dll").VersionInfo.ProductVersion -notlike '0.4.0-alpha.4*'){throw 'Not installed'}
  'PASS independent installation without launching a database'
 }
 'Fresh'{
  Start-Installer '/LANG=1033'
  if((Get-Content -LiteralPath $state -Raw|ConvertFrom-Json).anchor -or (Get-Content -LiteralPath $state -Raw|ConvertFrom-Json).language -ne 'en'){throw 'Unexpected selection'}
  Test-App $data $true
  'PASS independent program and data'
 }
 'Upgrade'{
  if((Get-Item -LiteralPath "$Legacy\Alexish.Archive.dll").VersionInfo.ProductVersion -ne '0.2.2'){throw 'Need the 0.2.2 application files'}
  if((Get-ChildItem -LiteralPath $Legacy -Recurse -Force|Where-Object {($_.Attributes -band [IO.FileAttributes]::ReparsePoint) -or $_.Name -in 'settings.json','blobs','database','owner-open.url','instance.json'})){throw 'Only plain program files allowed'}
  Copy-Item -LiteralPath $Legacy -Destination $app -Recurse
  Test-App $data $true
  Start-Installer ('/LANG=1049 /DATA="'+$data+'"')
  $route=Get-Content -LiteralPath $state -Raw|ConvertFrom-Json
  if($route.previousData -ne $data -or $route.anchor -eq $data -or !(Test-Path "$($route.recovery)\manifest.json")){throw 'Not migrated'}
  Test-App $route.anchor $false $true
  'PASS upgrade and verified backup'
 }
 'Reinstall'{
  $old=(Get-Content -LiteralPath $state -Raw|ConvertFrom-Json).anchor
  Start-Installer ''
  if((Get-Content -LiteralPath $state -Raw|ConvertFrom-Json).anchor -ne $old){throw 'Replaced data'}
  if($old){Test-App $old $false $true}else{Test-App $data $false}
 }
 'Rollback'{
  $new=(Get-Content -LiteralPath $state -Raw|ConvertFrom-Json).anchor
  Start-Installer '/ROLLBACK'
  if((Get-Item "$app\Alexish.Archive.dll").VersionInfo.ProductVersion -ne '0.2.2' -or !(Test-Path "$new\database\PG_VERSION")){throw 'Bad rollback'}
  Test-App $data $false
  'PASS previous software and database, new storage retained'
 }
 'Remove'{
  if((Get-Content -LiteralPath "$app\.alexish-mode" -Raw) -ne 'portable'){throw 'Not portable'}
  $p=Start-Process -FilePath "$app\Uninstall.exe" -WindowStyle Hidden -ArgumentList '/S' -PassThru -Wait
  for($i=0;$i -lt 240 -and (Test-Path -LiteralPath "$app\Alexish.Archive.exe");$i++){Start-Sleep -Milliseconds 250}
  if($p.ExitCode -or (Test-Path -LiteralPath "$app\Alexish.Archive.exe") -or !(Test-Path -LiteralPath "$data\database\PG_VERSION")){throw 'Uninstall failed'}
  'PASS archive retained'
 }
 'Reconnect'{
  $old=(Get-Content -LiteralPath $state -Raw|ConvertFrom-Json).anchor
  Start-Installer ''
  if($old){Test-App $old $false $true}else{Test-App $data $false}
  'PASS reinstall after removal'
 }
 'Tray'{
  if((Get-Content -LiteralPath "$app\.alexish-mode" -Raw) -ne 'portable'){throw 'Not portable'}
  $dir=(Get-Content -LiteralPath $state -Raw|ConvertFrom-Json).anchor
  if(!$dir -or !$dir.StartsWith("$root\",[StringComparison]::OrdinalIgnoreCase)){throw 'Outside fixture'}
  $proc=Start-Process -FilePath "$app\Alexish.Archive.exe" -WindowStyle Hidden -ArgumentList '--no-collector --no-browser' -PassThru
  $name=[Convert]::ToHexString([Security.Cryptography.SHA256]::HashData([Text.Encoding]::UTF8.GetBytes($dir.ToLowerInvariant()))).Substring(0,20).ToLowerInvariant()
  try{
   for($i=0;$i -lt 240;$i++){
    if($proc.HasExited){throw 'Tray closed early'}
    if(Test-Path -LiteralPath "$dir\instance.json"){
     $instance=Get-Content -LiteralPath "$dir\instance.json" -Raw|ConvertFrom-Json
     $service=Get-Process -Id $instance.pid -ErrorAction SilentlyContinue
     if($service.Path -eq "$app\Alexish.Archive.exe" -and $service.StartTime -ge $proc.StartTime -and $instance.url -match '^http://127\.0\.0\.1:\d+$' -and
       (Invoke-RestMethod "$($instance.url)/healthz" -NoProxy).color){break}
    }
    Start-Sleep -Milliseconds 400
   }
   if($i -ge 240){throw 'Service did not start'}
  }finally{
   $signal=[Threading.EventWaitHandle]::OpenExisting("Local\AlexishArchive-$name-exit")
   [void]$signal.Set();$signal.Dispose()
   if(!$proc.WaitForExit(90000) -or (Test-Path -LiteralPath "$dir\database\postmaster.pid")){throw 'Tray shutdown failed'}
  }
  'PASS tray, supervisor, service and PostgreSQL stopped'
 }
 'Crash'{
  $dir=(Get-Content -LiteralPath $state -Raw|ConvertFrom-Json).anchor
  if(!$dir){$dir=$data}
  Test-App $dir $false $false $true
  Test-App $dir $false
  'PASS service crash, restart, original chat and clean shutdown'
 }
 'Check'{Test-App $data $false}
}
