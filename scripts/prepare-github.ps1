param([string]$Git='git')
$ErrorActionPreference='Stop'
$source=[IO.Path]::GetFullPath((Split-Path -Parent $PSScriptRoot))
Push-Location $source
try {
  if(-not(Test-Path -LiteralPath '.git')) { & $Git init -b main; if($LASTEXITCODE -ne 0){throw 'Git initialization failed'} }
  # Only these reviewed public sources are staged. Never use git add -A here.
  $public=@('.gitignore','.gitattributes','.github','AGENTS.md','src','tests','extension','scripts','installer','licenses','docs','README.md','RELEASE-NOTES.md','LICENSE','THIRD-PARTY-NOTICES.md')
  & $Git -c "safe.directory=$source" add -- $public
  if($LASTEXITCODE -ne 0){throw 'Staging failed'}
  $files=@(& $Git -c "safe.directory=$source" -c core.quotepath=false ls-files)
  if($LASTEXITCODE -ne 0){throw 'Reading the Git index failed'}
  $unexpected=@($files | Where-Object {($_ -split '/')[0] -notin $public -or $_ -match '(?i)(^|/)(bin|obj|data|database|blobs|runtime|dist|backups|exports|node_modules|thumbnail-cache|workspace-fixture[^/]*|archive-ui-qa)/|(^|/)(owner-open\.url|settings(-portable)?\.json|workspace-ui\.json|instance\.json|viewer-browser\.json|llm-connections\.json|import-watch\.json(\.tmp)?|import-notice\.txt)$|\.(dump|zip|7z|exe|dll|msi|pfx|pem|key|log|ndjson|jsonl)$'})
  if($unexpected.Count){throw 'Private or generated paths in the Git index'}
  & $Git -c "safe.directory=$source" diff --cached --stat
  if($LASTEXITCODE -ne 0){throw 'Review failed'}
  Write-Host 'Public sources prepared locally. No remote repository, commit or upload was created.'
} finally { Pop-Location }
