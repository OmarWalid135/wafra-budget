// Wafra web ads (imported by WebAdHost). Loaded only when an ad banner is configured.
// Privacy: AdSense gets the empty slot element and the site's base URL only (no route, no query, no page data).
const ADSENSE_ORIGIN = 'https://pagead2.googlesyndication.com';
let scriptPromise = null;

function loadAdSense(client) {
  if (scriptPromise) return scriptPromise;
  scriptPromise = new Promise((resolve, reject) => {
    const s = document.createElement('script');
    s.async = true;
    s.crossOrigin = 'anonymous';
    s.src = `${ADSENSE_ORIGIN}/pagead/js/adsbygoogle.js?client=${encodeURIComponent(client)}`;
    s.onload = () => resolve();
    s.onerror = () => { scriptPromise = null; reject(new Error('adsense blocked')); };
    document.head.appendChild(s);
  });
  return scriptPromise;
}

export async function renderAdSense(slot, client, slotId, dotnet) {
  if (!slot) return;
  const report = filled => { try { dotnet.invokeMethodAsync('OnAdStatus', filled); } catch { /* disposed */ } };
  slot.replaceChildren();
  const ins = document.createElement('ins');
  ins.className = 'adsbygoogle';
  ins.style.display = 'block';
  ins.style.height = '50px';
  ins.setAttribute('data-ad-client', client);
  ins.setAttribute('data-ad-slot', slotId);
  ins.setAttribute('data-full-width-responsive', 'false');
  // the page URL AdSense sees = site base only (a deep link's query could carry SMS text or amounts)
  ins.setAttribute('data-page-url', new URL(document.baseURI).origin + new URL(document.baseURI).pathname);
  slot.appendChild(ins);
  // AdSense sets data-ad-status="filled" | "unfilled" on the <ins>
  new MutationObserver(() => {
    const st = ins.getAttribute('data-ad-status');
    if (st === 'filled') report(true);
    else if (st === 'unfilled') report(false);
  }).observe(ins, { attributes: true, attributeFilter: ['data-ad-status'] });
  try {
    await loadAdSense(client);
    (window.adsbygoogle = window.adsbygoogle || []).push({});
  } catch {
    report(false);
  }
}

// Local demo only (Ads:DemoPlaceholder=true): an outlined "Ad" box, no network.
export function renderPlaceholder(slot) {
  if (!slot) return;
  const box = document.createElement('div');
  box.className = 'ad-demo';
  box.textContent = 'Ad';
  box.setAttribute('aria-hidden', 'true');
  box.style.cssText = 'height:50px;display:grid;place-items:center;border:1px dashed currentColor;border-radius:8px;opacity:.55;font:600 .8rem system-ui;';
  slot.replaceChildren(box);
}
