# Deploying the Wafra website (Blazor WebAssembly PWA) to the owner's AWS EC2 server (nginx)

The website is `src/Wafra.Web`: a Blazor WebAssembly PWA made of **static files only** (no .NET on the server,
no database, no API). nginx just serves files. User data stays in each browser's `localStorage`.

This guide hosts it under the subpath **`https://<your-domain>/wafra/`**. To host at the site root instead, skip
`-p:WafraBaseHref` and use `location /` in place of `location /wafra/`.

> No AWS keys, SSH keys or certificates go into the repo. The SSH key (`.pem`) stays on the owner's PC.

## 1. Build (Windows PC or CI)

```powershell
cd "C:\Users\Admin\Desktop\100$ To 1000$ in 10 days\wafra-budget"
dotnet publish src/Wafra.Web -c Release -o publish/web -p:WafraBaseHref=/wafra/
```

- `-p:WafraBaseHref=/wafra/` rewrites `<base href="/">` in the published `index.html` and updates the
  service-worker integrity hash for it (see the target in `Wafra.Web.csproj`). The service worker needs no
  change: it derives its base from its own scope.
- From **Git Bash** prefix the command with `MSYS_NO_PATHCONV=1`, otherwise Git Bash turns `/wafra/` into a
  Windows path (the build then stops with a clear error). PowerShell and CI need nothing extra.
- **Deploy only `publish/web/wwwroot`.** The other files in `publish/web` are not needed on the server.
- The CI artifact `wafra-web` (GitHub Actions → `dotnet` workflow) contains the same folder **built for `/`**;
  for `/wafra/` build locally with the command above (or add `-p:WafraBaseHref=/wafra/` to the workflow).

What is inside `wwwroot`:

| Path | Notes | Cache |
|---|---|---|
| `index.html`, `service-worker.js`, `service-worker-assets.js`, `manifest.webmanifest` | entry points, change every deploy, **not** fingerprinted | `no-cache` |
| `_framework/*` | .NET runtime + app assemblies (`.wasm`), `dotnet.*.js`, `blazor.webassembly.*.js`; every file name carries a content hash (no ICU `.dat` because the app uses invariant globalization) | 1 year, `immutable` |
| `_content/Wafra.UI/*`, `css/`, `js/`, icons | not fingerprinted | 1 day |
| `*.br`, `*.gz` next to each file | precompressed Brotli / gzip copies made by `dotnet publish` | served by `brotli_static` / `gzip_static` |

## 2. One-time server setup (Ubuntu 22.04/24.04 on EC2)

Security group: allow inbound **80** and **443** from anywhere, **22** only from your own IP.

```bash
sudo apt update
sudo apt install -y nginx
# Brotli (optional but recommended; Ubuntu 22.04+ / Debian 12 ship it as a dynamic module):
sudo apt install -y libnginx-mod-http-brotli-static libnginx-mod-http-brotli-filter || echo "no brotli module: gzip only"

sudo mkdir -p /var/www/wafra-releases
sudo chown -R $USER:www-data /var/www/wafra-releases
```

> Amazon Linux 2023: `sudo dnf install -y nginx`; it has no packaged Brotli module, so remove the two `brotli_*`
> lines below and rely on `gzip_static` (all browsers support gzip). Config files live in `/etc/nginx/conf.d/`.

## 3. nginx configuration

Create `/etc/nginx/sites-available/wafra` (Ubuntu) or `/etc/nginx/conf.d/wafra.conf` (Amazon Linux).
If the server already has a `server { }` for your domain, copy only the two `location` blocks into it.

```nginx
server {
    listen 80;
    listen [::]:80;
    server_name example.com www.example.com;   # <-- your domain

    # Files live in /var/www/wafra (a symlink to the current release), so the URL /wafra/x maps to /var/www/wafra/x.
    root /var/www;

    # Compression: serve the precompressed .br/.gz files made by dotnet publish; compress others on the fly.
    brotli_static on;          # needs libnginx-mod-http-brotli-static (remove this line if not installed)
    gzip_static   on;
    gzip          on;
    gzip_vary     on;
    gzip_types    text/css application/javascript text/javascript application/json
                  application/manifest+json application/wasm application/octet-stream image/svg+xml;

    location = /wafra {
        return 301 /wafra/;
    }

    location /wafra/ {
        # MIME types Blazor needs. A types{} block replaces the inherited map, so include the defaults first.
        include       mime.types;
        types {
            application/wasm            wasm;
            application/octet-stream    dat blat dll pdb;
            application/manifest+json   webmanifest;
            application/javascript      js mjs;
            application/json            json;
        }
        default_type  application/octet-stream;

        # Security headers (every add_header below repeats them because nginx does not inherit add_header
        # into a location that defines its own).
        add_header X-Content-Type-Options "nosniff" always;
        add_header Referrer-Policy "no-referrer" always;
        add_header Cache-Control "public, max-age=86400" always;

        # SPA fallback: unknown paths (deep links, ?add=1) get index.html.
        try_files $uri $uri/ /wafra/index.html;

        # Fingerprinted framework files: cache for a year.
        location /wafra/_framework/ {
            add_header X-Content-Type-Options "nosniff" always;
            add_header Cache-Control "public, max-age=31536000, immutable" always;
            try_files $uri =404;
        }

        # Entry points must always be revalidated, or users keep running an old version.
        location ~ ^/wafra/(index\.html|service-worker\.js|service-worker-assets\.js|manifest\.webmanifest)$ {
            add_header X-Content-Type-Options "nosniff" always;
            add_header Referrer-Policy "no-referrer" always;
            add_header Cache-Control "no-cache" always;
            try_files $uri =404;
        }
    }
}
```

Notes on the config:
- `location /wafra/` is a prefix location, so the nested locations inherit its `types`, `root` and compression.
- The SPA fallback serves `index.html` for the bare `/wafra/` too; `index.html` lands in the regex location
  via the internal redirect, so it still gets `no-cache`.
- `.wasm` **must** be `application/wasm`, otherwise browsers fall back to slower instantiation and print a warning.
  `.dat` (ICU data) and `.blat` are binary: `application/octet-stream`.
- `gzip_static`/`brotli_static` send `Content-Encoding` with the right `Content-Type` of the original file.

Enable and test:

```bash
sudo ln -sf /etc/nginx/sites-available/wafra /etc/nginx/sites-enabled/wafra   # Ubuntu only
sudo nginx -t && sudo systemctl reload nginx
```

## 4. HTTPS (required)

Service workers, "Install app" and `navigator.share` only work on **HTTPS** (or `localhost`). Point a domain's
A record at the instance's **Elastic IP**, then use Let's Encrypt (free, auto-renewing):

```bash
sudo apt install -y certbot python3-certbot-nginx
sudo certbot --nginx -d example.com -d www.example.com --redirect -m you@example.com --agree-tos
sudo systemctl list-timers | grep certbot      # renewal timer is installed automatically
```

Certbot adds the `listen 443 ssl` lines and the HTTP→HTTPS redirect to the same `server` block. Optional once HTTPS
works: add `add_header Strict-Transport-Security "max-age=31536000" always;` to the server block.

## 5. Deploy a new version (from the Windows PC)

Each deploy goes to a new release folder and then the `wafra` symlink is switched in one step, so visitors never
see a half-uploaded mix of old and new files. Keep the key outside the repo.

```powershell
$Key  = "$env:USERPROFILE\.ssh\wafra-ec2.pem"     # your EC2 key, NOT in the repo
$Server = "ubuntu@example.com"   # ($Host is reserved in PowerShell)
$Rel  = Get-Date -Format yyyyMMddHHmmss

dotnet publish src/Wafra.Web -c Release -o publish/web -p:WafraBaseHref=/wafra/
ssh -i $Key $Server "mkdir -p /var/www/wafra-releases/$Rel"
scp -i $Key -r publish/web/wwwroot/* "${Server}:/var/www/wafra-releases/$Rel/"
ssh -i $Key $Server "ln -sfn /var/www/wafra-releases/$Rel /var/www/wafra && ls -1dt /var/www/wafra-releases/* | tail -n +4 | xargs -r rm -rf"
```

The last command switches the symlink atomically and keeps the 3 newest releases (roll back by pointing the
symlink at an older folder). No nginx reload is needed.

How users get the update: the browser re-fetches `service-worker.js` (no-cache); the new
`service-worker-assets.js` has a new version, so the service worker downloads the new files in the background and
the next launch of the app uses them. Old caches are deleted on activation.

## 6. Verify

```bash
# On the server: pick one real framework file name
F=$(ls /var/www/wafra/_framework | grep -m1 '^dotnet\.native.*\.wasm$'); echo $F
curl -sI https://example.com/wafra/ | grep -i -E "content-type|cache-control"                  # text/html, no-cache
curl -sI https://example.com/wafra/_framework/$F | grep -i -E "content-type|cache-control"     # application/wasm, immutable
curl -sI -H "Accept-Encoding: br, gzip" https://example.com/wafra/_framework/$F | grep -i content-encoding   # br (or gzip)
```

In Chrome DevTools → Application: the manifest shows "Wafra | وفرة" with the icons, the service worker is
"activated", and with Network → Offline the app still opens.

## 7. Cost

Static files on an existing EC2 instance add no AWS cost beyond the instance itself (data transfer out is free up to
100 GB/month). The first visit downloads about 2 MB with Brotli (6 MB uncompressed; the folder is 11 MB on disk because it holds
the raw, `.br` and `.gz` copies of each file). Repeat visits are served from the service-worker cache.
