param([Parameter(Mandatory=$true)][string]$DownloadDirectory,[string]$LocalInstaller)
$ErrorActionPreference='Stop'
# Download from Microsoft rather than redistributing Visual Studio-licensed binaries.
$target=Join-Path ([IO.Path]::GetFullPath($DownloadDirectory)) 'Alexish-Microsoft-vc_redist.x64.exe'
if($LocalInstaller -and (Test-Path -LiteralPath $LocalInstaller -PathType Leaf)){
 Copy-Item -LiteralPath $LocalInstaller -Destination $target -ErrorAction Stop
}else{
 Invoke-WebRequest -UseBasicParsing -Uri 'https://aka.ms/vs/17/release/vc_redist.x64.exe' -OutFile $target
}
$signature=Get-AuthenticodeSignature -LiteralPath $target
if($signature.Status -ne 'Valid' -or $signature.SignerCertificate.Subject -notmatch 'CN=Microsoft Corporation(?:,|$)'){throw 'Microsoft installer signature is invalid'}
# The official installer shows its own license and elevation prompt. No global install is silent.
$installed=Start-Process -FilePath $target -ArgumentList @('/install','/norestart') -WindowStyle Normal -Wait -PassThru
if($installed.ExitCode -notin @(0,3010,1638)){throw ('Microsoft prerequisite installation failed: '+$installed.ExitCode)}
