# Deploy to AWS: S3 (private) + CloudFront (OAC) at $0

> Deploys the **Blazor WebAssembly site** (`src/Wafra.Web` → `publish/web/wwwroot`). The legacy JS prototype in `app/` is not deployed. For the owner's EC2 + nginx server see [DEPLOY-WEB.md](DEPLOY-WEB.md).

The result is `https://dxxxxxxxxxxxx.cloudfront.net`: free HTTPS on CloudFront's default domain, with no domain to buy. The bucket stays **private**, and only CloudFront can read it through Origin Access Control (OAC).

Commands are written for **PowerShell** on Windows and run from the repo root. JSON goes in small files (`file://`) to avoid quoting problems in PowerShell.

## 0. Prerequisites

- AWS CLI v2 is installed, and `aws configure` has been run with an IAM user or SSO profile (not the root user).
- The deployment uses the `us-east-1` region. CloudFront and Budgets are global, and the bucket can live in any region.

```powershell
$Region    = 'us-east-1'
$AccountId = aws sts get-caller-identity --query Account --output text
$Bucket    = "wafra-budget-app-$AccountId"          # must be globally unique
mkdir .deploy -Force | Out-Null                      # scratch JSON files (git-ignored)
```

## 1. Create a private S3 bucket

```powershell
aws s3api create-bucket --bucket $Bucket --region $Region
# Outside us-east-1, add: --create-bucket-configuration LocationConstraint=$Region

aws s3api put-public-access-block --bucket $Bucket `
  --public-access-block-configuration "BlockPublicAcls=true,IgnorePublicAcls=true,BlockPublicPolicy=true,RestrictPublicBuckets=true"
```

New buckets already default to "Bucket owner enforced" (ACLs disabled). Do **not** enable S3 static website hosting, because OAC works with the REST endpoint.

## 2. Create the Origin Access Control

```powershell
@'
{
  "Name": "wafra-oac",
  "Description": "Wafra CloudFront -> S3",
  "SigningProtocol": "sigv4",
  "SigningBehavior": "always",
  "OriginAccessControlOriginType": "s3"
}
'@ | Set-Content .deploy\oac.json -Encoding ascii

$OacId = aws cloudfront create-origin-access-control `
  --origin-access-control-config file://.deploy/oac.json `
  --query OriginAccessControl.Id --output text
```

## 3. Create the CloudFront distribution

This configuration uses the managed **CachingOptimized** policy (`658327ea-f89d-4fab-a63d-7e88639e58f6`). That policy honours the `Cache-Control` headers set by the deploy script and enables gzip and brotli compression. `PriceClass_200` includes Middle East edge locations, so users in Amman are served nearby, and the free tier still applies.

```powershell
$CallerRef = "wafra-$(Get-Date -Format yyyyMMddHHmmss)"
@"
{
  "CallerReference": "$CallerRef",
  "Comment": "Wafra PWA",
  "Enabled": true,
  "DefaultRootObject": "index.html",
  "HttpVersion": "http2and3",
  "IsIPV6Enabled": true,
  "PriceClass": "PriceClass_200",
  "Origins": {
    "Quantity": 1,
    "Items": [{
      "Id": "wafra-s3",
      "DomainName": "$Bucket.s3.$Region.amazonaws.com",
      "S3OriginConfig": { "OriginAccessIdentity": "" },
      "OriginAccessControlId": "$OacId"
    }]
  },
  "DefaultCacheBehavior": {
    "TargetOriginId": "wafra-s3",
    "ViewerProtocolPolicy": "redirect-to-https",
    "CachePolicyId": "658327ea-f89d-4fab-a63d-7e88639e58f6",
    "Compress": true,
    "AllowedMethods": { "Quantity": 2, "Items": ["GET", "HEAD"],
      "CachedMethods": { "Quantity": 2, "Items": ["GET", "HEAD"] } }
  },
  "ViewerCertificate": { "CloudFrontDefaultCertificate": true }
}
"@ | Set-Content .deploy\dist.json -Encoding ascii

$Dist = aws cloudfront create-distribution --distribution-config file://.deploy/dist.json `
  --query "Distribution.[Id,ARN,DomainName]" --output text
$DistributionId, $DistArn, $Domain = $Dist -split "\s+"
"Distribution: $DistributionId  https://$Domain"
```

Deployment to all edge locations takes about 5–10 minutes. To wait for it, run `aws cloudfront wait distribution-deployed --id $DistributionId`.

## 4. Let only this distribution read the bucket

```powershell
@"
{
  "Version": "2012-10-17",
  "Statement": [{
    "Sid": "AllowCloudFrontOAC",
    "Effect": "Allow",
    "Principal": { "Service": "cloudfront.amazonaws.com" },
    "Action": "s3:GetObject",
    "Resource": "arn:aws:s3:::$Bucket/*",
    "Condition": { "StringEquals": { "AWS:SourceArn": "$DistArn" } }
  }]
}
"@ | Set-Content .deploy\bucket-policy.json -Encoding ascii

aws s3api put-bucket-policy --bucket $Bucket --policy file://.deploy/bucket-policy.json
```

## 5. Deploy the app (every release)

What gets deployed is the **published Blazor WebAssembly site, `publish/web/wwwroot`** (from `src/Wafra.Web`).
The legacy JS prototype in `app/` is **never** deployed by this script (it refuses a folder that looks like it).

```powershell
dotnet publish src/Wafra.Web -c Release -o publish/web      # site root: no -p:WafraBaseHref
.\scripts\deploy-aws.ps1 -PreflightOnly                      # local checks only, no AWS calls
.\scripts\deploy-aws.ps1 -Bucket $Bucket -DistributionId $DistributionId
# optional: -AwsProfile myprofile
```

There is no cache version to bump by hand: every publish writes a new `service-worker-assets.js` version, and the
service worker swaps its cache when that changes.

What the script does, in order:

| Step | What | `Cache-Control` |
|---|---|---|
| 0. Preflight | `index.html`, `service-worker.js`, `service-worker-assets.js`, `manifest.webmanifest` and `_framework/*.wasm` exist; the `blazor.webassembly.<hash>.js` named in `index.html` exists; every file listed in `service-worker-assets.js` exists (an installed PWA would otherwise fail its integrity check). Warns if `<base href>` is not `/`. | |
| 1. Keep previous | Copies the live entry points to `_releases/previous/` and `_releases/<timestamp>/` | |
| 2. Assets first | `_framework/*` (file names carry a content hash; `.wasm` as `application/wasm`, `.js` as `text/javascript`, `.dat`/`.blat` as `application/octet-stream`), then `_content/`, `css/`, `js/`, icons. **No `--delete`.** Precompressed `.br`/`.gz` are skipped: S3 cannot negotiate them, CloudFront compresses at the edge (`Compress: true`). | `_framework`: `public, max-age=31536000, immutable`; others: `public, max-age=86400` |
| 3. Entry points last | `service-worker-assets.js`, `service-worker.js`, `manifest.webmanifest`, then `index.html` **last**, so no visitor gets an `index.html` that points at files not uploaded yet | `no-cache` |
| 4. Invalidate | `/*` (counts as one path; 1,000 paths/month free) | |

Because nothing is deleted, the previous release's `_framework` files stay in the bucket: clients still running the
previous version keep working, and a rollback is instant:

```powershell
.\scripts\deploy-aws.ps1 -Bucket $Bucket -DistributionId $DistributionId -Rollback   # restores _releases/previous/ entry points
```

Old fingerprinted files accumulate slowly (a few MB per release; S3 storage is fractions of a cent). To clean up, run
with `-PruneStale`: it deletes only objects that are in **neither** the current release **nor** the previous release's
`service-worker-assets.js`, never touches `_releases/`, lists every key first and asks you to type `DELETE`.

Turning on **S3 bucket versioning** gives a second safety net for accidental overwrites:
`aws s3api put-bucket-versioning --bucket $Bucket --versioning-configuration Status=Enabled`
(add a lifecycle rule that expires noncurrent versions after 30 days to keep it at pennies).

## 6. Verify

```powershell
$wasm = (Get-ChildItem publish/web/wwwroot/_framework -Filter 'dotnet.native.*.wasm')[0].Name
curl.exe -sI "https://$Domain/"                       | Select-String "cache-control|content-type"   # text/html, no-cache
curl.exe -sI "https://$Domain/service-worker.js"      | Select-String "cache-control"                # no-cache
curl.exe -sI "https://$Domain/_framework/$wasm"       | Select-String "cache-control|content-type"   # application/wasm, immutable
curl.exe -sI -H "Accept-Encoding: br,gzip" "https://$Domain/_framework/$wasm" | Select-String "content-encoding"
curl.exe -s -o NUL -w "%{http_code}`n" "https://$Bucket.s3.amazonaws.com/index.html"   # expect 403 (private)
```

If the `.wasm` request shows no `content-encoding`, CloudFront did not compress that type; the app still works, only
the first download is larger (about 6 MB instead of about 2 MB).

Then, in Chrome on Android, open `https://$Domain`, install the app, and long-press the icon to see the **Add expense**
shortcut. Turn on airplane mode and relaunch; the app must open.

## 7. $0 safety: budget alarm at $1

```powershell
@'
{ "BudgetName": "wafra-zero-spend", "BudgetLimit": { "Amount": "1", "Unit": "USD" },
  "TimeUnit": "MONTHLY", "BudgetType": "COST" }
'@ | Set-Content .deploy\budget.json -Encoding ascii

@'
[
  { "Notification": { "NotificationType": "ACTUAL", "ComparisonOperator": "GREATER_THAN",
                      "Threshold": 1, "ThresholdType": "PERCENTAGE" },
    "Subscribers": [ { "SubscriptionType": "EMAIL", "Address": "owner@example.com" } ] },
  { "Notification": { "NotificationType": "FORECASTED", "ComparisonOperator": "GREATER_THAN",
                      "Threshold": 100, "ThresholdType": "PERCENTAGE" },
    "Subscribers": [ { "SubscriptionType": "EMAIL", "Address": "owner@example.com" } ] }
]
'@ | Set-Content .deploy\budget-notify.json -Encoding ascii

aws budgets create-budget --account-id $AccountId `
  --budget file://.deploy/budget.json `
  --notifications-with-subscribers file://.deploy/budget-notify.json
```

Replace `owner@example.com` before you run this. The first alert fires as soon as any actual spend appears (above 1% of $1), and the second fires when the month is forecast to exceed $1. The first two budgets are free. **A budget only alerts; it does not stop spending.** If it fires, check Cost Explorer and disable the distribution if needed.

## 8. Free tier and cost notes

| Service | Free allowance | Wafra's usage | After the free tier |
|---|---|---|---|
| **CloudFront** | **Always free:** 1 TB data out and 10 M HTTP(S) requests per month | The first visit downloads about 2 MB (compressed); the service worker serves repeat visits from the device cache, so 1 TB is roughly 500,000 first-time visitors. | The always-free allowance doesn't expire. |
| **S3** | 5 GB storage, 20 K GET, and 2 K PUT per month for the **first 12 months** | About 10–20 MB stored (a few releases); GETs only on CloudFront cache misses | **About $0.01/month or less** (storage is about $0.000023, plus a few thousand GETs at $0.0004 per 1 K). S3 → CloudFront transfer is free. |
| Invalidations | 1,000 paths/month | 1 per deploy | $0.005 per path above that |
| Budgets | 2 budgets free | 1 | |

> **Check your account's free tier terms.** AWS changed its free tier for accounts created after mid-2025: new accounts get a credit-based Free plan instead of the classic 12-month offers. CloudFront's always-free allowance still applies, but confirm under **Billing → Free tier** for your account. The $1 budget alarm is the backstop either way.

**Optional retention proxy (PRD §7):** CloudFront standard (legacy) logging can be enabled into a separate private S3 bucket. Log delivery is free, and you pay only for S3 storage, which is pennies. Count unique daily requesters of `/service-worker.js`. Set a lifecycle rule to delete logs after 90 days.

## Sub-path hosting

This guide and `deploy-aws.ps1` host the site at the bucket/distribution **root** (publish without `-p:WafraBaseHref`).
For a subpath such as `/wafra/` (for example on the owner's EC2 + nginx server), follow [DEPLOY-WEB.md](DEPLOY-WEB.md).
On CloudFront a subpath would additionally need a CloudFront Function that rewrites `/wafra/` to `/wafra/index.html`,
because `DefaultRootObject` only applies at `/`.

## Teardown

```powershell
aws s3 rm s3://$Bucket --recursive; aws s3api delete-bucket --bucket $Bucket
# CloudFront: disable the distribution (get-distribution-config → set Enabled=false → update-distribution with --if-match ETag), wait, then delete-distribution.
```

## Least-privilege deploy user (instead of root)

`tools/aws/wafra-web-deployer-policy.json` allows only what a redeploy needs: upload, replace and delete
files in the `wafra-web-EXAMPLE` bucket, and invalidate distribution `E1234567890ABC`. It
can't touch any other bucket, distribution or service (Platinum included), and can't change IAM.

One-time setup, done by the owner in the AWS console (signed in as root this one time):

1. IAM → Policies → Create policy → JSON: paste the file → name it `WafraWebDeployer`.
2. IAM → Users → Create user `wafra-web-deploy`; tick **Provide user access to the AWS Management Console**
   (own password, MFA recommended). Do **not** create access keys.
3. Attach the `WafraWebDeployer` policy to that user.
4. `aws login --profile wafra` and sign in as `wafra-web-deploy` (account `123456789012`), not as root.
   If the CLI sign-in is refused, also attach the AWS managed policy `SignInLocalDevelopmentAccess`.
5. Check: `aws sts get-caller-identity --profile wafra` must end in `:user/wafra-web-deploy`, not `:root`.

Creating a new bucket or distribution (first-time setup) needs broader rights; do that as an admin, then go
back to this user for redeploys.
