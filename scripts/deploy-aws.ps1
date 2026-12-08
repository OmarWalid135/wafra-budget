<#
.SYNOPSIS
  Deploys the Wafra website (Blazor WebAssembly PWA, src/Wafra.Web) to a private S3 bucket behind CloudFront.

.DESCRIPTION
  Deploys ONLY the published output publish/web/wwwroot (never the legacy JS prototype in app/).

  0. Preflight: index.html, service-worker.js, service-worker-assets.js and _framework/ must exist, the
     blazor.webassembly.*.js referenced by index.html must exist, and every file listed in
     service-worker-assets.js must exist locally (otherwise installed PWAs would fail their SRI check).
  1. Keeps the previous release: copies the live entry points (index.html, service-worker*.js,
     manifest.webmanifest) to _releases/previous/ (and _releases/<timestamp>/) before anything changes.
  2. Uploads assets first (fingerprinted _framework files: 1 year immutable; other assets: 1 day),
     with explicit Content-Type for .wasm/.js/.dat/.blat. NO --delete: old fingerprinted files stay so
     clients still running the previous version keep working and a rollback is possible.
  3. Uploads the entry points LAST (no-cache), index.html very last, so a visitor never gets an
     index.html that points at files that are not uploaded yet.
  4. CloudFront invalidation of "/*" (1 path; 1,000 paths/month are free).
  Optional -PruneStale: deletes only objects that are neither in this release nor in the previous release's
  service-worker-assets.js (and never anything under _releases/). It lists them and asks for confirmation.

.EXAMPLE
  dotnet publish src/Wafra.Web -c Release -o publish/web
  .\scripts\deploy-aws.ps1 -Bucket wafra-budget-app-123456 -DistributionId E1ABCDEF2GHIJK

.EXAMPLE
  # Local checks only, no AWS calls:
  .\scripts\deploy-aws.ps1 -PreflightOnly

.EXAMPLE
  # Rollback to the previous release (its _framework files are still in the bucket):
  .\scripts\deploy-aws.ps1 -Bucket wafra-budget-app-123456 -DistributionId E1ABCDEF2GHIJK -Rollback
#>
[CmdletBinding()]
param(
  [string]$Bucket = '',
  [string]$DistributionId = '',
  [string]$AwsProfile = '',
  # Folder produced by: dotnet publish src/Wafra.Web -c Release -o publish/web
  [string]$WwwRoot = '',
  [switch]$PruneStale,
  [switch]$Rollback,
  # Only run the local preflight checks (no AWS calls). Useful before a release and in CI.
  [switch]$PreflightOnly
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
if (-not $WwwRoot) { $WwwRoot = Join-Path $root 'publish\web\wwwroot' }

if (-not $PreflightOnly) {
  if (-not $Bucket -or -not $DistributionId) { throw '-Bucket and -DistributionId are required (or use -PreflightOnly).' }
  if (-not (Get-Command aws -ErrorAction SilentlyContinue)) {
    throw 'AWS CLI v2 not found. Install it and run "aws configure" first.'
  }
}

$profileArgs = @()
if ($AwsProfile) { $profileArgs = @('--profile', $AwsProfile) }

function Invoke-Aws {
  param([string[]]$AwsArgs, [switch]$AllowFail)
  $out = & aws @AwsArgs @profileArgs
  if ($LASTEXITCODE -ne 0 -and -not $AllowFail) { throw "aws $($AwsArgs -join ' ') failed with exit code $LASTEXITCODE" }
  return $out
}

$noCache   = 'no-cache'
$immutable = 'public, max-age=31536000, immutable'   # _framework/* file names carry a content hash
$dayCache  = 'public, max-age=86400'                 # _content/, css/, js/, icons: not fingerprinted

# Entry points, uploaded last in THIS order (index.html very last).
$entryPoints = @(
  @{ Name = 'service-worker-assets.js'; Type = 'text/javascript; charset=utf-8' },
  @{ Name = 'service-worker.js';        Type = 'text/javascript; charset=utf-8' },
  @{ Name = 'manifest.webmanifest';     Type = 'application/manifest+json; charset=utf-8' },
  @{ Name = 'index.html';               Type = 'text/html; charset=utf-8' }
)
$entryNames = $entryPoints | ForEach-Object { $_.Name }

function Copy-EntryPoints {
  param([string]$FromPrefix, [string]$ToPrefix)
  foreach ($e in $entryPoints) {
    $null = Invoke-Aws -AllowFail @('s3', 'cp', "s3://$Bucket/$FromPrefix$($e.Name)", "s3://$Bucket/$ToPrefix$($e.Name)",
      '--cache-control', $noCache, '--content-type', $e.Type, '--metadata-directive', 'REPLACE', '--only-show-errors')
  }
}

function New-Invalidation {
  Write-Host 'Creating CloudFront invalidation /* ...' -ForegroundColor Cyan
  Invoke-Aws @('cloudfront', 'create-invalidation', '--distribution-id', $DistributionId,
               '--paths', '/*', '--query', 'Invalidation.[Id,Status]', '--output', 'text')
}

# ---------------------------------------------------------------- rollback
if ($Rollback) {
  Write-Host "Rolling back entry points from s3://$Bucket/_releases/previous/ ..." -ForegroundColor Yellow
  $probe = Invoke-Aws -AllowFail @('s3', 'ls', "s3://$Bucket/_releases/previous/index.html")
  if (-not $probe) { throw 'No previous release found at _releases/previous/.' }
  Copy-EntryPoints -FromPrefix '_releases/previous/' -ToPrefix ''
  New-Invalidation
  Write-Host 'Rollback done.' -ForegroundColor Green
  return
}

# ---------------------------------------------------------------- 0. preflight
Write-Host "0/4 Preflight: $WwwRoot" -ForegroundColor Cyan
if ((Split-Path -Leaf $WwwRoot.TrimEnd('\', '/')) -eq 'app' -or (Test-Path (Join-Path $WwwRoot 'sw.js'))) {
  throw 'This looks like the legacy JS prototype (app/). Deploy publish/web/wwwroot from Wafra.Web instead.'
}
foreach ($required in @('index.html', 'service-worker.js', 'service-worker-assets.js', 'manifest.webmanifest')) {
  if (-not (Test-Path (Join-Path $WwwRoot $required) -PathType Leaf)) {
    throw "Missing $required in $WwwRoot. Run: dotnet publish src/Wafra.Web -c Release -o publish/web"
  }
}
$framework = Join-Path $WwwRoot '_framework'
if (-not (Test-Path $framework -PathType Container) -or -not (Get-ChildItem $framework -Filter '*.wasm')) {
  throw "Missing or empty _framework/ in $WwwRoot."
}
$indexHtml = Get-Content (Join-Path $WwwRoot 'index.html') -Raw
if ($indexHtml -notmatch '_framework/(blazor\.webassembly\.[a-z0-9]+\.js)') { throw 'index.html does not reference a fingerprinted blazor.webassembly.*.js (was it published?).' }
if (-not (Test-Path (Join-Path $framework $Matches[1]))) { throw "index.html references _framework/$($Matches[1]) which is missing." }
if ($indexHtml -match '<base href="([^"]+)"' -and $Matches[1] -ne '/') {
  Write-Warning "index.html has <base href=""$($Matches[1])"">. This script deploys to the bucket root; publish without -p:WafraBaseHref."
}
$swAssets = Get-Content (Join-Path $WwwRoot 'service-worker-assets.js') -Raw
$assetUrls = [regex]::Matches($swAssets, '"url":\s*"([^"]+)"') | ForEach-Object { $_.Groups[1].Value }
$missing = $assetUrls | Where-Object { -not (Test-Path (Join-Path $WwwRoot ($_ -replace '/', '\')) -PathType Leaf) }
if ($missing) { throw "service-worker-assets.js lists files that do not exist: $($missing -join ', ')" }
Write-Host "    OK: $($assetUrls.Count) assets listed in the service-worker manifest, all present." -ForegroundColor DarkGray
if ($PreflightOnly) { Write-Host 'Preflight passed.' -ForegroundColor Green; return }

# ---------------------------------------------------------------- 1. keep the previous release
$stamp = Get-Date -Format 'yyyyMMdd-HHmmss'
Write-Host "1/4 Keeping the previous release (_releases/previous/ and _releases/$stamp/) ..." -ForegroundColor Cyan
$live = Invoke-Aws -AllowFail @('s3', 'ls', "s3://$Bucket/index.html")
if ($live) {
  Copy-EntryPoints -FromPrefix '' -ToPrefix '_releases/previous/'
  Copy-EntryPoints -FromPrefix '' -ToPrefix "_releases/$stamp/"
} else {
  Write-Host '    (first deploy: nothing live yet)' -ForegroundColor DarkGray
}

# ---------------------------------------------------------------- 2. assets first
Write-Host '2/4 Uploading assets (no --delete) ...' -ForegroundColor Cyan
$fw = "s3://$Bucket/_framework"
# Precompressed .br/.gz copies are skipped: S3 cannot negotiate them; CloudFront compresses at the edge.
Invoke-Aws @('s3', 'sync', $framework, $fw, '--exclude', '*', '--include', '*.wasm',
             '--content-type', 'application/wasm', '--cache-control', $immutable, '--only-show-errors')
Invoke-Aws @('s3', 'sync', $framework, $fw, '--exclude', '*', '--include', '*.js',
             '--content-type', 'text/javascript; charset=utf-8', '--cache-control', $immutable, '--only-show-errors')
Invoke-Aws @('s3', 'sync', $framework, $fw, '--exclude', '*', '--include', '*.dat', '--include', '*.blat',
             '--content-type', 'application/octet-stream', '--cache-control', $immutable, '--only-show-errors')
Invoke-Aws @('s3', 'sync', $framework, $fw, '--exclude', '*.wasm', '--exclude', '*.js', '--exclude', '*.dat',
             '--exclude', '*.blat', '--exclude', '*.br', '--exclude', '*.gz', '--cache-control', $immutable, '--only-show-errors')
$otherArgs = @('s3', 'sync', $WwwRoot, "s3://$Bucket", '--exclude', '_framework/*', '--exclude', '*.br', '--exclude', '*.gz',
               '--cache-control', $dayCache, '--only-show-errors')
foreach ($n in $entryNames) { $otherArgs += @('--exclude', $n) }
Invoke-Aws $otherArgs

# ---------------------------------------------------------------- 3. entry points last
Write-Host '3/4 Uploading entry points last (index.html very last) ...' -ForegroundColor Cyan
foreach ($e in $entryPoints) {
  Invoke-Aws @('s3', 'cp', (Join-Path $WwwRoot $e.Name), "s3://$Bucket/$($e.Name)",
               '--cache-control', $noCache, '--content-type', $e.Type, '--only-show-errors')
}

# ---------------------------------------------------------------- optional prune (never blind)
if ($PruneStale) {
  Write-Host 'Prune: finding objects that belong to neither this release nor the previous one ...' -ForegroundColor Cyan
  $keep = New-Object 'System.Collections.Generic.HashSet[string]'
  Get-ChildItem $WwwRoot -Recurse -File | Where-Object { $_.Extension -notin '.br', '.gz' } | ForEach-Object {
    $null = $keep.Add(($_.FullName.Substring($WwwRoot.TrimEnd('\').Length + 1)) -replace '\\', '/')
  }
  $tmp = Join-Path ([IO.Path]::GetTempPath()) "wafra-prev-assets-$stamp.js"
  $null = Invoke-Aws -AllowFail @('s3', 'cp', "s3://$Bucket/_releases/previous/service-worker-assets.js", $tmp, '--only-show-errors')
  if (Test-Path $tmp) {
    [regex]::Matches((Get-Content $tmp -Raw), '"url":\s*"([^"]+)"') | ForEach-Object { $null = $keep.Add($_.Groups[1].Value) }
    Remove-Item $tmp
  } else {
    Write-Warning 'No previous release manifest found; prune keeps everything listed by this release only.'
  }
  $keys = Invoke-Aws @('s3api', 'list-objects-v2', '--bucket', $Bucket, '--query', 'Contents[].Key', '--output', 'text')
  $stale = ($keys -split '\s+') | Where-Object { $_ -and $_ -ne 'None' -and -not $_.StartsWith('_releases/') -and -not $keep.Contains($_) }
  if (-not $stale) {
    Write-Host '    Nothing to prune.' -ForegroundColor DarkGray
  } else {
    $stale | ForEach-Object { Write-Host "    stale: $_" }
    $answer = Read-Host "Delete these $(@($stale).Count) objects? Type DELETE to confirm"
    if ($answer -ceq 'DELETE') {
      foreach ($k in $stale) { Invoke-Aws @('s3', 'rm', "s3://$Bucket/$k", '--only-show-errors') }
    } else {
      Write-Host '    Prune skipped.' -ForegroundColor Yellow
    }
  }
}

# ---------------------------------------------------------------- 4. invalidate
Write-Host '4/4' -NoNewline -ForegroundColor Cyan; Write-Host ' ' -NoNewline
New-Invalidation
Write-Host "Done. Release $stamp is live. Rollback: .\scripts\deploy-aws.ps1 -Bucket $Bucket -DistributionId $DistributionId -Rollback" -ForegroundColor Green
