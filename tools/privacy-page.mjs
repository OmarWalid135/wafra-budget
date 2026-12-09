// Builds privacy.html (EN + AR) for the web host from the in-app policy resources and the publisher line in
// docs/PRIVACY.md, so the public URL shows exactly the text the app shows.  Usage: node tools/privacy-page.mjs <outDir>
import fs from 'node:fs'; import path from 'node:path'; import { fileURLToPath } from 'node:url';
const root = path.resolve(path.dirname(fileURLToPath(import.meta.url)), '..');
const out = process.argv[2]; if (!out) { console.error('usage: privacy-page.mjs <outDir>'); process.exit(1); }
const docs = fs.readFileSync(path.join(root, 'docs/PRIVACY.md'), 'utf8');
const eff = (docs.match(/^- Effective date: (.+)$/m) || [])[1];
const pub = (docs.match(/^- Publisher: (.+?), contact: (\S+)$/m) || []);
if (!eff || !pub[1] || pub[1].includes('<') || pub[2].includes('<')) { console.error('fill Effective date / Publisher / contact in docs/PRIVACY.md'); process.exit(1); }
const esc = s => s.replace(/&/g, '&amp;').replace(/</g, '&lt;').replace(/>/g, '&gt;');
const inline = s => esc(s).replace(/\*\*(.+?)\*\*/g, '<strong>$1</strong>');
function md(src) {
  const html = []; let list = false;
  for (const raw of src.split(/\r?\n/)) {
    const l = raw.trim();
    if (l.startsWith('- ')) { if (!list) { html.push('<ul>'); list = true; } html.push('<li>' + inline(l.slice(2)) + '</li>'); continue; }
    if (list) { html.push('</ul>'); list = false; }
    if (!l) continue;
    const h = l.match(/^(#{2,4})\s+(.*)$/);
    html.push(h ? `<h${h[1].length}>${inline(h[2])}</h${h[1].length}>` : '<p>' + inline(l) + '</p>');
  }
  if (list) html.push('</ul>');
  return html.join('\n');
}
const res = f => fs.readFileSync(path.join(root, 'src/Wafra.UI/Resources', f), 'utf8');
const page = `<!DOCTYPE html>
<html lang="en"><head><meta charset="utf-8"><meta name="viewport" content="width=device-width, initial-scale=1">
<title>Wafra privacy policy | سياسة خصوصية وفرة</title>
<style>body{font:16px/1.6 system-ui,-apple-system,"Segoe UI",Tahoma,sans-serif;max-width:760px;margin:0 auto;padding:24px;color:#1b2b28;background:#f6f8f7}
h1{color:#127a6e}section{background:#fff;border-radius:12px;padding:8px 24px 16px;margin:24px 0}.meta{color:#555}a{color:#127a6e}</style></head>
<body><h1>Wafra privacy policy | سياسة خصوصية وفرة</h1>
<p class="meta">Effective date: ${esc(eff)} · Publisher: ${esc(pub[1])} · Contact: <a href="mailto:${esc(pub[2])}">${esc(pub[2])}</a></p>
<p><a href="#en">English</a> · <a href="#ar">العربية</a></p>
<section id="en" lang="en" dir="ltr"><h2>English</h2>
${md(res('privacy-policy.en.md'))}
</section>
<section id="ar" lang="ar" dir="rtl"><h2>العربية</h2>
<p class="meta">الناشر: ${esc(pub[1])} · للتواصل: <a href="mailto:${esc(pub[2])}">${esc(pub[2])}</a></p>
${md(res('privacy-policy.ar.md'))}
</section></body></html>
`;
fs.writeFileSync(path.join(out, 'privacy.html'), page);
console.log('wrote ' + path.join(out, 'privacy.html'));
