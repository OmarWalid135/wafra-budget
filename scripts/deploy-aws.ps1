<#
.SYNOPSIS
  Deploys the Wafra static app (app/) to a private S3 bucket behind CloudFront.

.DESCRIPTION
  1. Syncs long-lived assets (css, js, svg) with a 7-day cache and --delete.
  2. Uploads sw.js, index.html and manifest.webmanifest with Cache-Control: no-cache
     and explicit content types (uploaded last so they never point at missing assets).
  3. Creates a CloudFront invalidation for "/*" (counts as 1 path; 1,000 paths/month are free).

  Before running: bump CACHE_VERSION in app/sw.js, or installed clients keep the old version.
  See docs/DEPLOY-AWS.md for the one-time bucket/distribution setup.

.EXAMPLE
  .\scripts\deploy-aws.ps1 -Bucket wafra-budget-app-123456 -DistributionId E1ABCDEF2GHIJK
#>
[CmdletBinding()]
param(
  [Parameter(Mandatory = $true)][string]$Bucket,
  [Parameter(Mandatory = $true)][string]$DistributionId,
  [string]$AwsProfile = ''
)

$ErrorActionPreference = 'Stop'

$root   = Split-Path -Parent $PSScriptRoot
$appDir = Join-Path $root 'app'

if (-not (Get-Command aws -ErrorAction SilentlyContinue)) {
  throw 'AWS CLI v2 not found. Install it and run "aws configure" first.'
}
if (-not (Test-Path (Join-Path $appDir 'index.html'))) {
  throw "app/index.html not found under $appDir"
}

$profileArgs = @()
if ($AwsProfile) { $profileArgs = @('--profile', $AwsProfile) }

function Invoke-Aws {
  param([string[]]$AwsArgs)
  & aws @AwsArgs @profileArgs
  if ($LASTEXITCODE -ne 0) { throw "aws $($AwsArgs -join ' ') failed with exit code $LASTEXITCODE" }
}

# Show the cache version being shipped, as a reminder to bump it.
$swText = Get-Content (Join-Path $appDir 'sw.js') -Raw
if ($swText -match "CACHE_VERSION\s*=\s*CACHE_PREFIX\s*\+\s*'([^']+)'") {
  Write-Host "Deploying service worker cache version: wafra-$($Matches[1])" -ForegroundColor Cyan
}

$noCache   = 'no-cache'
$longCache = 'public, max-age=604800'   # 7 days. File names are not hashed, so no year-long "immutable".

# Files that must always be revalidated, with explicit content types
# (the CLI does not reliably map .webmanifest).
$noCacheFiles = @(
  @{ Name = 'sw.js';                 Type = 'text/javascript; charset=utf-8' },
  @{ Name = 'manifest.webmanifest';  Type = 'application/manifest+json; charset=utf-8' },
  @{ Name = 'index.html';            Type = 'text/html; charset=utf-8' }
)

Write-Host "1/3 Syncing assets to s3://$Bucket ..." -ForegroundColor Cyan
$syncArgs = @('s3', 'sync', $appDir, "s3://$Bucket", '--delete', '--cache-control', $longCache)
foreach ($f in $noCacheFiles) { $syncArgs += @('--exclude', $f.Name) }
Invoke-Aws $syncArgs

Write-Host '2/3 Uploading no-cache files ...' -ForegroundColor Cyan
foreach ($f in $noCacheFiles) {
  Invoke-Aws @('s3', 'cp', (Join-Path $appDir $f.Name), "s3://$Bucket/$($f.Name)",
               '--cache-control', $noCache, '--content-type', $f.Type)
}

Write-Host '3/3 Creating CloudFront invalidation ...' -ForegroundColor Cyan
Invoke-Aws @('cloudfront', 'create-invalidation', '--distribution-id', $DistributionId,
             '--paths', '/*', '--query', 'Invalidation.[Id,Status]', '--output', 'text')

Write-Host 'Done. Check: https://<your-distribution>.cloudfront.net/' -ForegroundColor Green
