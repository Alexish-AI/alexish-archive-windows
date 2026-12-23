param(
 [Parameter(Mandatory=$true)][string]$PostgresDirectory,
 [Parameter(Mandatory=$true)][string]$NsisCompiler,
 [string]$Dotnet='dotnet',
 [string]$OutputDirectory,
 [switch]$NoRestore
)
$ErrorActionPreference='Stop'
$project=Split-Path -Parent $PSScriptRoot
if(-not $OutputDirectory){$OutputDirectory=Join-Path $project 'dist'}
$output=[IO.Path]::GetFullPath($OutputDirectory)
$payload=Join-Path $output 'payload'
function Relative-Path([string]$root,[string]$path){
    $root=[IO.Path]::GetFullPath($root).TrimEnd([char[]]@('\','/'))
    $full=[IO.Path]::GetFullPath($path)
    if(!$full.StartsWith($root,[StringComparison]::OrdinalIgnoreCase)){throw 'Path is outside the payload'}
    return $full.Substring($root.Length).TrimStart([char[]]@('\','/')).Replace('/','\')
}
$version=([xml](Get-Content -LiteralPath (Join-Path $project 'src/Archive/Archive.csproj') -Raw)).SelectSingleNode('/Project/PropertyGroup/Version').InnerText
if($version -notmatch '^(\d+\.\d+\.\d+)(?:-[a-z0-9]+(?:[.-][a-z0-9]+)*)?$'){throw 'Invalid application version'}
$windowsVersion=$Matches[1]
$releaseName=$version
$installer=Join-Path $output "Alexish-Archive-$releaseName-setup.exe"
if((Test-Path -LiteralPath $payload) -and (Get-ChildItem -LiteralPath $payload -Force)){throw 'Use a new empty payload directory'}
if(Test-Path -LiteralPath $installer){throw 'Use a new output directory for each installer'}
New-Item -ItemType Directory -Force -Path $payload | Out-Null
$restoreArgs=@()
if($NoRestore){$restoreArgs+='--no-restore'}
& $Dotnet publish (Join-Path $project 'src/Archive/Archive.csproj') -c Release -r win-x64 --self-contained true -o $payload --nologo @restoreArgs
if($LASTEXITCODE -ne 0){throw 'Application build failed'}
$pg=[IO.Path]::GetFullPath($PostgresDirectory)
if(-not(Test-Path -LiteralPath (Join-Path $pg 'bin/pg_ctl.exe'))){throw 'Expected PostgreSQL binary directory'}
$target=Join-Path $payload 'runtime/postgres'
New-Item -ItemType Directory -Force -Path $target | Out-Null
foreach($folder in @('bin','lib','share')){Copy-Item -LiteralPath (Join-Path $pg $folder) -Destination $target -Recurse -Force}
foreach($file in @('server_license.txt','commandlinetools_3rd_party_licenses.txt')){Copy-Item -LiteralPath (Join-Path $pg $file) -Destination $target -Force}
Copy-Item -LiteralPath (Join-Path $project 'extension') -Destination $payload -Recurse -Force
Copy-Item -LiteralPath (Join-Path $project 'licenses') -Destination $payload -Recurse -Force
# Only public documentation belongs in the installed payload. Internal
# acceptance/integration reports and screenshots stay in Git and out of both
# the installer and source package (see EXCLUDED_TRACKED in package.py).
$docsSource=Join-Path $project 'docs'
$docsTarget=Join-Path $payload 'docs'
New-Item -ItemType Directory -Path $docsTarget -Force | Out-Null
Get-ChildItem -LiteralPath $docsSource -File | Where-Object {
  $_.Name -notlike 'ACCEPTANCE-*' -and $_.Name -notlike 'OPERATIONS-REPORT-*' -and
  $_.Name -notlike 'INTEGRATION-*' -and $_.Name -notlike 'LOCALE-*' -and
  $_.Name -notin @('OWNER-REQUIREMENTS-MATRIX.md','WORKSPACE-IMPLEMENTATION.md')
} | ForEach-Object { Copy-Item -LiteralPath $_.FullName -Destination $docsTarget -Force }
$specDocs=Join-Path $docsSource 'spec'
if(Test-Path -LiteralPath $specDocs){Copy-Item -LiteralPath $specDocs -Destination $docsTarget -Recurse -Force}
# Public release documents added in 1.0.0. Exactly the English README and the
# two README screenshots are published; internal docs/screenshots stay out.
$publicFiles=@('README.en.md','docs/showcase/chats-ru.png','docs/showcase/chats-en.png')
foreach($relativePublic in $publicFiles){
  $sourcePublic=Join-Path $project $relativePublic
  if(-not (Test-Path -LiteralPath $sourcePublic -PathType Leaf)){throw "Missing public release file: $relativePublic"}
}
$showcaseTarget=Join-Path $payload 'docs/showcase'
New-Item -ItemType Directory -Force -Path $showcaseTarget | Out-Null
Copy-Item -LiteralPath (Join-Path $project 'docs/showcase/chats-ru.png'),(Join-Path $project 'docs/showcase/chats-en.png') -Destination $showcaseTarget -Force
Copy-Item -LiteralPath (Join-Path $project 'scripts/windows-prerequisite.ps1') -Destination (Join-Path $payload 'runtime/windows-prerequisite.ps1') -Force
Copy-Item -LiteralPath (Join-Path $project 'LICENSE'),(Join-Path $project 'README.md'),(Join-Path $project 'README.en.md'),(Join-Path $project 'RELEASE-NOTES.md'),(Join-Path $project 'THIRD-PARTY-NOTICES.md') -Destination $payload -Force
$manifest=Get-ChildItem -LiteralPath $payload -File -Recurse | Where-Object { $_.FullName -ne (Join-Path $payload 'build-manifest.json') } | ForEach-Object { [PSCustomObject]@{file=Relative-Path $payload $_.FullName;size=$_.Length;sha256=(Get-FileHash -LiteralPath $_.FullName -Algorithm SHA256).Hash.ToLowerInvariant()} }
[System.IO.File]::WriteAllText((Join-Path $payload 'build-manifest.json'),[string]($manifest | ConvertTo-Json -Depth 4),[System.Text.UTF8Encoding]::new($false))
$remove=Join-Path $output 'owned-files.nsh'
$commands=@(
 foreach($entry in $manifest){
   if($entry.file -match '["$*?]' -or $entry.file.Contains('..')){throw 'Unsafe payload name'}
   'Delete "$INSTDIR\'+$entry.file+'"'
 }
 foreach($folder in Get-ChildItem -LiteralPath $payload -Directory -Recurse | Sort-Object { $_.FullName.Length } -Descending){
   'RMDir "$INSTDIR\'+(Relative-Path $payload $folder.FullName)+'"'
 }
)
[System.IO.File]::WriteAllLines($remove,[string[]]$commands,[System.Text.UTF8Encoding]::new($true))
Push-Location (Join-Path $project 'installer')
try { & $NsisCompiler '/V2' '/INPUTCHARSET' 'UTF8' "/DARCHIVE_VERSION=$windowsVersion" "/DARCHIVE_RELEASE=$releaseName" "/DPAYLOAD=$payload" "/DDESTINATION=$installer" "/DREMOVE_LIST=$remove" 'archive.nsi'; if($LASTEXITCODE -ne 0){throw 'Installer build failed'} }
finally { Pop-Location }
Get-FileHash -LiteralPath $installer -Algorithm SHA256
