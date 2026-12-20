// LiveWall arayüzü: durum, çizim ve C# köprüsü.
import { createBackground } from './bg3d.js';

const wv = window.chrome && window.chrome.webview;
const $ = (sel, root = document) => root.querySelector(sel);
const $$ = (sel, root = document) => [...root.querySelectorAll(sel)];
/** Aramada Türkçe karakterleri katla: "agi" → "Ağı", "istanbul" → "İSTANBUL". */
const fold = t => String(t).toLocaleLowerCase('tr').replace(/ı/g, 'i')
  .normalize('NFD').replace(/[\u0300-\u036f]/g, '');

const S = {
  data: null,
  tab: 'installed',
  selected: null,
  kind: 'all',
  query: '',
  sort: 'name',
  target: null,          // null = tüm monitörler
  plSelected: null,
  ring: 0,
  tag: 'Tümü',
  colors: {},            // küçük resimlerden çıkarılan renkler
  booted: false
};

const bg = createBackground($('#bg'));
window.__lw = S; // hata ayıklama (CDP) için

// ---------------------------------------------------------------- köprü

function send(type, payload = {}) {
  if (wv) wv.postMessage({ type, ...payload });
}

if (wv) wv.addEventListener('message', e => onHost(e.data));

function onHost(m) {
  if (!m || !m.type) return;
  switch (m.type) {
    case 'state':
      S.data = m.data;
      document.body.classList.toggle('maximized', !!m.data.maximized);
      applyCalm();
      if (S.selected && !findItem(S.selected)) S.selected = null;
      if (S.plSelected && !S.data.playlists.some(p => p.id === S.plSelected)) S.plSelected = null;
      renderAll();
      renderUpdate();
      if (S.tab === 'online') syncWebView();
      if (!S.booted) boot();
      break;
    case 'status':
      if (!S.data) return;
      S.data.status = m.data;
      renderStatus();
      renderMusic();
      if (S.tab === 'settings') renderMusicSettings();
      refreshActiveBadges();
      renderMonitors();
      if (S.tab === 'playlists') renderPlaylistList();
      break;
    case 'added':
      S.selected = m.id;
      if (!m.quiet) {
        switchTab('installed');
        renderGrid();
        renderDetail(true);
        requestAnimationFrame(() => $(`.card[data-id="${m.id}"]`)?.scrollIntoView({ block: 'nearest', behavior: 'smooth' }));
      } else if (S.tab === 'installed') {
        renderDetail(true);
      }
      break;
    case 'appUpdate':
      if (!S.data) break;
      S.data.update = m.data;
      renderUpdate();
      break;
    case 'browseNav':
      onWebNav(m);
      break;
    case 'download':
      onDownload(m);
      break;
    case 'plCreated':
      S.plSelected = m.id;
      if (S.tab === 'playlists') renderPlaylists();
      break;
    case 'toast':
      toast(m.text, m.kind);
      break;
    case 'window':
      document.body.classList.toggle('maximized', !!m.maximized);
      break;
  }
}

function boot() {
  S.booted = true;
  document.body.classList.remove('booting');
  document.body.classList.add('ready');
  const grid = $('#grid');
  grid.classList.add('intro');
  setTimeout(() => grid.classList.remove('intro'), 2200);
  // İlk açılışta kütüphane boşsa vitrine götür: ilk izlenim boş bir ızgara olmasın.
  if (S.data.items.length === 0) switchTab('discover');
}

// ---------------------------------------------------------------- yardımcılar

const esc = s => String(s ?? '').replace(/[&<>"']/g, c => ({ '&': '&amp;', '<': '&lt;', '>': '&gt;', '"': '&quot;', "'": '&#39;' }[c]));
const findItem = id => S.data?.items.find(i => i.id === id);
const sceneOf = id => S.data?.scenes.find(s => s.id === id);
const fileName = p => String(p).split(/[\\/]/).pop();
const KIND = { video: 'Video', image: 'Resim', web: 'Web', scene: 'Sahne' };

const I = { // Lucide ikonları (github.com/lucide-icons/lucide, ISC lisansı: vendor/LUCIDE-LICENSE.txt)
  play: '<svg viewBox="0 0 24 24" aria-hidden="true"><path d="M5 5a2 2 0 0 1 3.008-1.728l11.997 6.998a2 2 0 0 1 .003 3.458l-12 7A2 2 0 0 1 5 19z"/></svg>',
  pause: '<svg viewBox="0 0 24 24" aria-hidden="true"><rect x="14" y="3" width="5" height="18" rx="1"/> <rect x="5" y="3" width="5" height="18" rx="1"/></svg>',
  plus: '<svg viewBox="0 0 24 24" aria-hidden="true"><path d="M5 12h14"/> <path d="M12 5v14"/></svg>',
  list: '<svg viewBox="0 0 24 24" aria-hidden="true"><path d="M16 5H3"/> <path d="M11 12H3"/> <path d="M16 19H3"/> <path d="M18 9v6"/> <path d="M21 12h-6"/></svg>',
  folder: '<svg viewBox="0 0 24 24" aria-hidden="true"><path d="m6 14 1.5-2.9A2 2 0 0 1 9.24 10H20a2 2 0 0 1 1.94 2.5l-1.54 6a2 2 0 0 1-1.95 1.5H4a2 2 0 0 1-2-2V5a2 2 0 0 1 2-2h3.9a2 2 0 0 1 1.69.9l.81 1.2a2 2 0 0 0 1.67.9H18a2 2 0 0 1 2 2v2"/></svg>',
  trash: '<svg viewBox="0 0 24 24" aria-hidden="true"><path d="M10 11v6"/> <path d="M14 11v6"/> <path d="M19 6v14a2 2 0 0 1-2 2H7a2 2 0 0 1-2-2V6"/> <path d="M3 6h18"/> <path d="M8 6V4a2 2 0 0 1 2-2h4a2 2 0 0 1 2 2v2"/></svg>',
  monitor: '<svg viewBox="0 0 24 24" aria-hidden="true"><rect width="20" height="14" x="2" y="3" rx="2"/> <line x1="8" x2="16" y1="21" y2="21"/> <line x1="12" x2="12" y1="17" y2="21"/></svg>',
  video: '<svg viewBox="0 0 24 24" aria-hidden="true"><path d="m16 13 5.223 3.482a.5.5 0 0 0 .777-.416V7.87a.5.5 0 0 0-.752-.432L16 10.5"/> <rect x="2" y="6" width="14" height="12" rx="2"/></svg>',
  image: '<svg viewBox="0 0 24 24" aria-hidden="true"><rect width="18" height="18" x="3" y="3" rx="2" ry="2"/> <circle cx="9" cy="9" r="2"/> <path d="m21 15-3.086-3.086a2 2 0 0 0-2.828 0L6 21"/></svg>',
  globe: '<svg viewBox="0 0 24 24" aria-hidden="true"><circle cx="12" cy="12" r="10"/> <path d="M12 2a14.5 14.5 0 0 0 0 20 14.5 14.5 0 0 0 0-20"/> <path d="M2 12h20"/></svg>',
  cube: '<svg viewBox="0 0 24 24" aria-hidden="true"><path d="M21 8a2 2 0 0 0-1-1.73l-7-4a2 2 0 0 0-2 0l-7 4A2 2 0 0 0 3 8v8a2 2 0 0 0 1 1.73l7 4a2 2 0 0 0 2 0l7-4A2 2 0 0 0 21 16Z"/> <path d="m3.3 7 8.7 5 8.7-5"/> <path d="M12 22V12"/></svg>',
  grip: '<svg viewBox="0 0 24 24" aria-hidden="true"><circle cx="9" cy="12" r="1"/> <circle cx="9" cy="5" r="1"/> <circle cx="9" cy="19" r="1"/> <circle cx="15" cy="12" r="1"/> <circle cx="15" cy="5" r="1"/> <circle cx="15" cy="19" r="1"/></svg>',
  x: '<svg viewBox="0 0 24 24" aria-hidden="true"><path d="M18 6 6 18"/> <path d="m6 6 12 12"/></svg>',
  edit: '<svg viewBox="0 0 24 24" aria-hidden="true"><path d="M21.174 6.812a1 1 0 0 0-3.986-3.987L3.842 16.174a2 2 0 0 0-.5.83l-1.321 4.352a.5.5 0 0 0 .623.622l4.353-1.32a2 2 0 0 0 .83-.497z"/> <path d="m15 5 4 4"/></svg>',
  library: '<svg viewBox="0 0 24 24" aria-hidden="true"><rect width="7" height="7" x="3" y="3" rx="1"/> <rect width="7" height="7" x="14" y="3" rx="1"/> <rect width="7" height="7" x="14" y="14" rx="1"/> <rect width="7" height="7" x="3" y="14" rx="1"/></svg>',
  next: '<svg viewBox="0 0 24 24" aria-hidden="true"><path d="M21 4v16"/> <path d="M6.029 4.285A2 2 0 0 0 3 6v12a2 2 0 0 0 3.029 1.715l9.997-5.998a2 2 0 0 0 .003-3.432z"/></svg>',
  prev: '<svg viewBox="0 0 24 24" aria-hidden="true"><path d="M17.971 4.285A2 2 0 0 1 21 6v12a2 2 0 0 1-3.029 1.715l-9.997-5.998a2 2 0 0 1-.003-3.432z"/> <path d="M3 20V4"/></svg>',
  wave: '<svg viewBox="0 0 24 24" aria-hidden="true"><path d="M2 10v3"/> <path d="M6 6v11"/> <path d="M10 3v18"/> <path d="M14 8v7"/> <path d="M18 5v13"/> <path d="M22 10v3"/></svg>',
  download: '<svg viewBox="0 0 24 24" aria-hidden="true"><path d="M12 15V3"/> <path d="M21 15v4a2 2 0 0 1-2 2H5a2 2 0 0 1-2-2v-4"/> <path d="m7 10 5 5 5-5"/></svg>',
  ext: '<svg viewBox="0 0 24 24" aria-hidden="true"><path d="M15 3h6v6"/> <path d="M10 14 21 3"/> <path d="M18 13v6a2 2 0 0 1-2 2H5a2 2 0 0 1-2-2V8a2 2 0 0 1 2-2h6"/></svg>',
  refresh: '<svg viewBox="0 0 24 24" aria-hidden="true"><path d="M3 12a9 9 0 0 1 9-9 9.75 9.75 0 0 1 6.74 2.74L21 8"/> <path d="M21 3v5h-5"/> <path d="M21 12a9 9 0 0 1-9 9 9.75 9.75 0 0 1-6.74-2.74L3 16"/> <path d="M8 16H3v5"/></svg>',
  empty: '<svg viewBox="0 0 48 48"><rect x="6" y="9" width="36" height="24" rx="4"/><path d="M17 40h14M24 33v7M12 27l8-8 5 5 4-4 7 7"/></svg>'
};
const kindIcon = k => ({ video: I.video, image: I.image, web: I.globe, scene: I.cube }[k] || I.image);

// ---- renk

const _cv = document.createElement('canvas').getContext('2d', { willReadFrequently: true });
function toRgb(c) {
  _cv.fillStyle = '#000';
  _cv.fillStyle = c;
  const h = _cv.fillStyle;
  if (h.startsWith('#')) return [1, 3, 5].map(i => parseInt(h.slice(i, i + 2), 16));
  const m = h.match(/[\d.]+/g) || [0, 0, 0];
  return m.slice(0, 3).map(Number);
}
const rgbHex = ([r, g, b]) => '#' + [r, g, b].map(v => Math.round(Math.max(0, Math.min(255, v))).toString(16).padStart(2, '0')).join('');

function rgbToHsl([r, g, b]) {
  r /= 255; g /= 255; b /= 255;
  const max = Math.max(r, g, b), min = Math.min(r, g, b);
  let h = 0, s = 0; const l = (max + min) / 2;
  if (max !== min) {
    const d = max - min;
    s = l > 0.5 ? d / (2 - max - min) : d / (max + min);
    h = max === r ? (g - b) / d + (g < b ? 6 : 0) : max === g ? (b - r) / d + 2 : (r - g) / d + 4;
    h /= 6;
  }
  return [h * 360, s, l];
}
const hsl = (h, s, l) => `hsl(${Math.round(h)}, ${Math.round(s * 100)}%, ${Math.round(l * 100)}%)`;

/** Arayüz vurgusu olarak kullanılabilecek kadar canlı ve açık bir renk. */
function vivid(c) {
  const [h, s, l] = rgbToHsl(toRgb(c));
  return rgbHex(toRgb(hsl(h, Math.max(s, 0.55), Math.min(0.74, Math.max(0.6, l)))));
}

function hashHue(str) {
  let h = 0;
  for (const ch of String(str)) h = (h * 31 + ch.charCodeAt(0)) >>> 0;
  return h % 360;
}

function itemColors(it) {
  if (!it) return ['#8b7cff', '#4fd6ff'];
  if (it.kind === 'scene') {
    const g = sceneOf(it.sceneId)?.gradient || ['#1b1e33', '#8b7cff'];
    return [vivid(it.props?.color || g[1]), vivid(it.props?.color2 || g[0])];
  }
  if (S.colors[it.id]) return S.colors[it.id];
  const h = hashHue(it.id);
  return [vivid(hsl(h, 0.7, 0.66)), vivid(hsl((h + 55) % 360, 0.7, 0.6))];
}

function itemGradient(it) {
  if (it.kind === 'scene') {
    const g = sceneOf(it.sceneId)?.gradient || ['#121528', '#8b7cff'];
    const c = it.props?.color || g[1];
    return `radial-gradient(120% 90% at 70% 110%, ${c}cc, transparent 60%), linear-gradient(140deg, ${g[0]}, #05060c)`;
  }
  const h = hashHue(it.id);
  return `radial-gradient(120% 90% at 80% 100%, ${hsl(h, 0.6, 0.45)}, transparent 60%), linear-gradient(140deg, ${hsl((h + 200) % 360, 0.45, 0.16)}, #05060c)`;
}

function setAccent(a, b) {
  const root = document.documentElement.style;
  root.setProperty('--accent', a);
  root.setProperty('--accent-2', b);
  root.setProperty('--accent-rgb', toRgb(a).join(', '));
  // Açık vurgu renginde düğme yazısı koyu olsun (okunabilirlik)
  const lum = c => { const [r, g, b] = toRgb(c).map(v => { v /= 255; return v <= 0.03928 ? v / 12.92 : ((v + 0.055) / 1.055) ** 2.4; }); return 0.2126 * r + 0.7152 * g + 0.0722 * b; };
  const light = (lum(a) + lum(b)) / 2 > 0.33;
  root.setProperty('--on-accent', light ? '#0a0b12' : '#ffffff');
  root.setProperty('--on-accent-shadow', light ? 'none' : '0 1px 2px rgba(0, 0, 0, .3)');
  bg.setAccent(a, b);
}

/** Küçük resmin ortalama rengini çıkarır (vurgu rengi için). */
function sampleColor(img, id) {
  if (S.colors[id]) return;
  try {
    const c = document.createElement('canvas');
    c.width = 24; c.height = 14;
    const g = c.getContext('2d', { willReadFrequently: true });
    g.drawImage(img, 0, 0, 24, 14);
    const d = g.getImageData(0, 0, 24, 14).data;
    let r = 0, gg = 0, b = 0, w = 0;
    let best = null, bestS = -1;
    for (let i = 0; i < d.length; i += 4) {
      const px = [d[i], d[i + 1], d[i + 2]];
      const [, s, l] = rgbToHsl(px);
      const wt = 0.2 + s * (1 - Math.abs(l - 0.5) * 2);
      r += px[0] * wt; gg += px[1] * wt; b += px[2] * wt; w += wt;
      if (s * (l > 0.15 && l < 0.9 ? 1 : 0.2) > bestS) { bestS = s; best = px; }
    }
    const avg = [r / w, gg / w, b / w];
    S.colors[id] = [vivid(rgbHex(best || avg)), vivid(rgbHex(avg))];
    if (S.selected === id) applySelectionAccent();
  } catch { /* farklı kaynak: renk çıkarılamaz */ }
}

function applySelectionAccent() {
  const it = findItem(S.selected);
  const [a, b] = itemColors(it);
  setAccent(a, b);
  if (S.tab === 'installed' || !S.booted) bg.setImage(it ? imageUrl(it) : null);
}

/** Arka plana bulanık konacak görüntü. */
function imageUrl(it) {
  if (it.kind === 'scene') return previewUrl(it.sceneId);
  if ((it.kind === 'video' || it.kind === 'image') && it.exists) return thumbUrl(it);
  return null;
}

// ---- adresler

const thumbUrl = it => `https://thumb.livewall/${it.id}`;
const previewUrl = sceneId => `../scenes/${encodeURIComponent(sceneId)}/preview.jpg`;
/** Küçük resim katmanı (CSS background için), yoksa boş. */
function itemImage(it) {
  if (it.kind === 'scene') return `url(${previewUrl(it.sceneId)}), `;
  if ((it.kind === 'video' || it.kind === 'image') && it.exists) return `url(${thumbUrl(it)}), `;
  return '';
}
function mediaUrl(it) {
  return it.kind === 'web' ? `https://media.livewall/${it.id}/${encodeURIComponent(fileName(it.path))}` : `https://media.livewall/${it.id}`;
}
function sceneUrl(sceneId, props, preview) {
  const p = { ...(props || {}), _preview: !!preview, _fps: preview ? 30 : 60, _mouse: true };
  return `../scenes/${encodeURIComponent(sceneId)}/index.html#${encodeURIComponent(JSON.stringify({ props: p }))}`;
}

function activeOn(id) { return S.data?.status?.active?.[id] || []; }
function activeLabel(id) {
  const mons = activeOn(id);
  if (!mons.length) return '';
  if ((S.data.screens || []).length < 2) return 'Masaüstünde';
  return 'Monitör ' + mons.join(', ');
}

// ---------------------------------------------------------------- çizim

function renderAll() {
  renderMonitors();
  renderKindCounts();
  renderGrid();
  renderDetail(false);
  renderDiscover();
  renderPlaylists();
  renderSettings();
  renderStatus();
  renderMusic();
  placeInk();
}

function placeInk() {
  const btn = $(`.tabs button[data-tab="${S.tab}"]`);
  const ink = $('.tab-ink');
  if (!btn || !ink) return;
  ink.style.width = btn.offsetWidth + 'px';
  ink.style.transform = `translateX(${btn.offsetLeft}px)`;
}

function switchTab(tab, then) {
  if (S.tab === tab) { then?.(); return; }
  S.tab = tab;
  $$('.tabs button').forEach(b => {
    b.setAttribute('aria-selected', String(b.dataset.tab === tab));
    b.tabIndex = b.dataset.tab === tab ? 0 : -1;
  });
  $$('.page').forEach(p => { p.hidden = p.dataset.page !== tab; });
  placeInk();
  closeMenu();
  if (tab === 'discover') { renderDiscover(); startRing(); } else stopRing();
  if (tab === 'online') openOnline();
  else { document.body.classList.remove('web-on'); send('browseView', { show: false }); }
  if (tab === 'playlists') renderPlaylists();
  if (tab === 'installed') applySelectionAccent();
  if (tab !== 'installed') pauseDetailMedia(); else resumeDetailMedia();
  if (then) requestAnimationFrame(then);
}

// ---- monitörler

function renderMonitors() {
  const box = $('#monitors');
  const screens = S.data?.screens || [];
  if (screens.length < 2) { box.innerHTML = ''; S.target = null; return; }
  if (S.target && !screens.some(s => s.device === S.target)) S.target = null;
  const chips = [{ device: null, label: 'Tüm monitörler', short: 'Tümü' },
    ...screens.map(s => ({ device: s.device, label: s.label, short: String(s.index) }))];
  box.innerHTML = chips.map(c => `
    <button role="radio" aria-checked="${S.target === c.device}" data-device="${esc(c.device ?? '')}" title="Uygula düğmesinin hedefi: ${esc(c.label)}">
      ${I.monitor}<span>${esc(c.short)}</span>
    </button>`).join('');
}

$('#monitors').addEventListener('click', e => {
  const b = e.target.closest('button');
  if (!b) return;
  S.target = b.dataset.device || null;
  renderMonitors();
  renderDetail(false);
});

// ---- ızgara

function renderKindCounts() {
  const items = S.data?.items || [];
  $$('#kind-filter button').forEach(b => {
    const k = b.dataset.kind;
    const n = k === 'all' ? items.length : items.filter(i => i.kind === k).length;
    b.innerHTML = `${{ all: 'Tümü', scene: 'Sahne', video: 'Video', image: 'Resim', web: 'Web' }[k]}<span class="count">${n}</span>`;
    b.setAttribute('aria-checked', String(S.kind === k));
  });
}

function visibleItems() {
  const q = fold(S.query.trim());
  let list = (S.data?.items || []).filter(it =>
    (S.kind === 'all' || it.kind === S.kind) &&
    (!q || fold(it.title).includes(q)));
  const byName = (a, b) => a.title.localeCompare(b.title, 'tr');
  if (S.sort === 'added') list.sort((a, b) => b.added - a.added);
  else if (S.sort === 'kind') list.sort((a, b) => a.kind.localeCompare(b.kind) || byName(a, b));
  else list.sort(byName);
  return list;
}

function cardInner(it) {
  let media = '';
  if ((it.kind === 'video' || it.kind === 'image') && it.exists) {
    media = `<img src="${thumbUrl(it)}" crossorigin="anonymous" alt="" draggable="false">`;
  } else if (it.kind === 'web') {
    media = `<div class="glyph">${I.globe}<small>${esc(it.isUrl ? it.path.replace(/^https?:\/\//, '') : fileName(it.path))}</small></div>`;
  } else if (it.kind === 'scene') {
    media = `<img src="${previewUrl(it.sceneId)}" alt="" draggable="false">`;
  }
  const on = activeLabel(it.id);
  return `
    <span class="thumb" style="--g:${itemGradient(it)}">
      ${media}
      ${it.exists ? '' : '<span class="missing">Dosya bulunamadı.<br>Taşındı ya da silindi.</span>'}
      <span class="glare"></span>
      ${on ? `<span class="on">${esc(on)}</span>` : ''}
      <span class="kind">${KIND[it.kind]}</span>
    </span>
    <span class="title">${esc(it.title)}</span>`;
}

function renderGrid() {
  const grid = $('#grid');
  const items = visibleItems();
  const all = S.data?.items || [];

  const empty = $('#empty');
  if (all.length === 0) {
    empty.hidden = false;
    empty.innerHTML = `
      <div>
        <div class="art">${I.empty}</div>
        <h3>Kütüphanen boş</h3>
        <p>Keşfet'teki hazır sahnelerden birini ekle ya da video, resim ve HTML dosyalarını bu pencereye sürükle.</p>
        <div class="row">
          <button class="btn primary" data-go="discover" style="height:40px;font-size:var(--fs-sm);padding:0 20px">Keşfet'e git</button>
          <button class="btn" data-go="file">Dosya ekle</button>
        </div>
      </div>`;
  } else if (items.length === 0) {
    empty.hidden = false;
    empty.innerHTML = `<div><h3>Sonuç yok</h3><p>Aramayı ya da tür filtresini değiştir.</p></div>`;
  } else {
    empty.hidden = true;
  }

  grid.innerHTML = items.map((it, i) => `
    <button class="card" data-id="${it.id}" style="--i:${Math.min(i, 24)};--c:${itemColors(it)[0]}" aria-selected="${S.selected === it.id}" title="${esc(it.title)}">
      ${cardInner(it)}
    </button>`).join('');

  $$('.card', grid).forEach(card => {
    const it = findItem(card.dataset.id);
    const img = $('img', card);
    if (img) {
      img.addEventListener('load', () => sampleColor(img, it.id), { once: true });
      img.addEventListener('error', () => img.remove(), { once: true });
    }
    bindCardMotion(card, it);
  });
}

function refreshActiveBadges() {
  $$('#grid .card').forEach(card => {
    const it = findItem(card.dataset.id);
    if (!it) return;
    const th = $('.thumb', card);
    const label = activeLabel(it.id);
    let on = $('.on', th);
    if (label && !on) { on = document.createElement('span'); on.className = 'on'; th.appendChild(on); }
    if (on) { if (label) on.textContent = label; else on.remove(); }
  });
  const it = findItem(S.selected);
  const d = $('#detail .d-active');
  if (it && d) {
    const l = activeLabel(it.id);
    d.hidden = !l;
    d.textContent = l ? l + ' oynuyor' : '';
  }
}

/**
 * Kart: üzerine gelince büyüyüp öne çıkar, fareyi yaylı bir hareketle takip ederek eğilir (görüntü tersine
 * kayar: paralaks), komşu kartlar geri çekilip ondan uzağa itilir. Bekleyince canlı önizleme oynar.
 */
function bindCardMotion(card, it) {
  const st = { x: 0.5, y: 0.5, cx: 0.5, cy: 0.5, raf: 0, on: false };
  const calm = () => document.body.classList.contains('calm');

  const frame = () => {
    // Kritik sönümlü yay yerine basit üstel yaklaşım: kare hızından bağımsız olmasa da 60/30 FPS'te yumuşak.
    st.cx += (st.x - st.cx) * 0.16;
    st.cy += (st.y - st.cy) * 0.16;
    const dx = st.cx - 0.5, dy = st.cy - 0.5;
    card.style.setProperty('--ry', (dx * 22).toFixed(2) + 'deg');
    card.style.setProperty('--rx', (-dy * 16).toFixed(2) + 'deg');
    card.style.setProperty('--px', (-dx * 14).toFixed(1) + 'px');
    card.style.setProperty('--py', (-dy * 10).toFixed(1) + 'px');
    card.style.setProperty('--mx', (st.cx * 100).toFixed(1) + '%');
    card.style.setProperty('--my', (st.cy * 100).toFixed(1) + '%');
    const settled = Math.abs(st.x - st.cx) < 0.002 && Math.abs(st.y - st.cy) < 0.002;
    if (st.on || !settled) st.raf = requestAnimationFrame(frame);
    else { st.raf = 0; card.classList.remove('tilting'); }
  };
  const kick = () => { if (!st.raf) st.raf = requestAnimationFrame(frame); };

  card.addEventListener('pointermove', e => {
    if (calm()) return;
    const r = card.getBoundingClientRect();
    st.x = Math.min(1, Math.max(0, (e.clientX - r.left) / r.width));
    st.y = Math.min(1, Math.max(0, (e.clientY - r.top) / r.height));
    card.classList.add('tilting');
    kick();
  });
  card.addEventListener('pointerenter', () => {
    startPreview(card, it);
    if (calm()) return;
    st.on = true;
    pushNeighbors(card);
  });
  card.addEventListener('pointerleave', () => {
    st.on = false;
    st.x = st.y = 0.5; // yay merkeze geri döner
    kick();
    stopPreview(card);
    releaseNeighbors(card);
  });
}

/** Üzerine gelinen kartın komşularını ondan uzağa iter; etki uzaklıkla azalır. */
function pushNeighbors(card) {
  const grid = card.parentElement;
  if (!grid) return;
  grid._hot = card;
  grid.classList.add('focusing');
  clearTimeout(grid._release);
  const a = card.getBoundingClientRect();
  const ax = a.left + a.width / 2, ay = a.top + a.height / 2;
  for (const c of grid.children) {
    if (c === card) { c.style.setProperty('--dx', '0px'); c.style.setProperty('--dy', '0px'); continue; }
    const b = c.getBoundingClientRect();
    const vx = b.left + b.width / 2 - ax, vy = b.top + b.height / 2 - ay;
    const d = Math.hypot(vx, vy) || 1;
    const f = 22 * Math.max(0, 1 - d / (a.width * 2.6)); // yakındakiler ~20px, uzaktakiler hiç
    c.style.setProperty('--dx', (vx / d * f).toFixed(1) + 'px');
    c.style.setProperty('--dy', (vy / d * f).toFixed(1) + 'px');
  }
}
function releaseNeighbors(card) {
  const grid = card.parentElement;
  if (!grid) return;
  if (grid._hot === card) grid._hot = null;
  // Kartlar arasında geçerken titremesin: kısa bekle, bu arada başka karta girildiyse bırakma.
  clearTimeout(grid._release);
  grid._release = setTimeout(() => {
    if (grid._hot) return;
    grid.classList.remove('focusing');
    for (const c of grid.children) { c.style.setProperty('--dx', '0px'); c.style.setProperty('--dy', '0px'); }
  }, 60);
}

function makeFrame(src, sandboxed) {
  const f = document.createElement('iframe');
  f.src = src;
  f.tabIndex = -1;
  f.setAttribute('aria-hidden', 'true');
  if (sandboxed) f.setAttribute('sandbox', 'allow-scripts');
  f.addEventListener('load', () => setTimeout(() => f.classList.add('live'), 120), { once: true });
  return f;
}

function makeVideo(src) {
  const v = document.createElement('video');
  v.muted = true; v.loop = true; v.playsInline = true; v.preload = 'auto';
  v.src = src;
  v.addEventListener('playing', () => v.classList.add('live'), { once: true });
  v.play().catch(() => {});
  return v;
}

function disposeMedia(el) {
  if (!el) return;
  if (el.tagName === 'VIDEO') { el.pause(); el.removeAttribute('src'); el.load(); }
  else if (el.tagName === 'IFRAME') el.src = 'about:blank';
  el.remove();
}

function previewElement(it, small) {
  if (!it || !it.exists) return null;
  if (it.kind === 'video') return makeVideo(mediaUrl(it));
  if (it.kind === 'scene') return makeFrame(sceneUrl(it.sceneId, it.props, small), false);
  if (it.kind === 'web' && !it.isUrl) return makeFrame(mediaUrl(it), true);
  return null;
}

function startPreview(card, it) {
  clearTimeout(card._t);
  card._t = setTimeout(() => {
    if (card._prev || !card.isConnected) return;
    const el = previewElement(it, true);
    if (!el) return;
    $('.thumb', card).insertBefore(el, $('.glare', card));
    card._prev = el;
  }, 320);
}

function stopPreview(card) {
  clearTimeout(card._t);
  const el = card._prev;
  if (!el) return;
  card._prev = null;
  el.classList.remove('live');
  setTimeout(() => disposeMedia(el), 400);
}

$('#grid').addEventListener('click', e => {
  const card = e.target.closest('.card');
  if (!card) return;
  select(card.dataset.id);
});
$('#grid').addEventListener('dblclick', e => {
  const card = e.target.closest('.card');
  if (card) applyItem(card.dataset.id);
});
$('#grid').addEventListener('keydown', e => {
  const card = e.target.closest('.card');
  if (card && e.key === 'Enter' && S.selected === card.dataset.id) { e.preventDefault(); applyItem(card.dataset.id); }
});
$('#grid').addEventListener('contextmenu', e => {
  const card = e.target.closest('.card');
  if (!card) return;
  e.preventDefault();
  select(card.dataset.id);
  openItemMenu(findItem(card.dataset.id), e.clientX, e.clientY);
});
$('#empty').addEventListener('click', e => {
  const b = e.target.closest('[data-go]');
  if (!b) return;
  if (b.dataset.go === 'discover') switchTab('discover');
  else send('addFiles');
});

function select(id) {
  if (S.selected === id) return;
  S.selected = id;
  $$('#grid .card').forEach(c => c.setAttribute('aria-selected', String(c.dataset.id === id)));
  renderDetail(true);
}

function applyItem(id) {
  const it = findItem(id);
  if (!it) return;
  send('apply', { target: 'i:' + id, device: S.target });
  bg.pulse();
  const scr = $('#detail .screen');
  if (scr && S.selected === id) { scr.classList.remove('sweep'); void scr.offsetWidth; scr.classList.add('sweep'); }
}

function openItemMenu(it, x, y) {
  if (!it) return;
  const target = S.target ? (S.data.screens.find(s => s.device === S.target)?.label || 'seçili monitör') : null;
  const items = [
    { icon: I.play, label: target ? target + ' için uygula' : 'Masaüstüne uygula', action: () => applyItem(it.id) }
  ];
  if ((S.data.screens || []).length > 1) {
    for (const s of S.data.screens) {
      if (s.device === S.target) continue;
      items.push({ icon: I.monitor, label: s.label + ' için uygula', action: () => { send('apply', { target: 'i:' + it.id, device: s.device }); bg.pulse(); } });
    }
  }
  items.push({ icon: I.list, label: 'Oynatma listesine ekle', action: () => openPlaylistMenu(it, x, y) });
  items.push({ icon: I.edit, label: 'Yeniden adlandır', action: () => { select(it.id); startRename(); } });
  if (it.kind !== 'scene' && !it.isUrl) items.push({ icon: I.folder, label: 'Klasörde göster', action: () => send('reveal', { id: it.id }) });
  items.push('sep');
  items.push({ icon: I.trash, label: 'Kütüphaneden kaldır', danger: true, action: () => confirmRemove(it) });
  openMenu(x, y, items);
}

function openPlaylistMenu(it, x, y) {
  const pls = S.data.playlists;
  const items = [{ head: 'Hangi listeye?' }];
  for (const p of pls) {
    const has = p.itemIds.includes(it.id);
    items.push({ icon: I.list, label: p.name + (has ? ' (zaten içinde)' : ''), disabled: has, action: () => send('plUpdate', { id: p.id, addItem: it.id }) });
  }
  if (pls.length) items.push('sep');
  items.push({ icon: I.plus, label: 'Yeni liste oluştur', action: () => { send('plCreate', { name: it.title + ' listesi', itemId: it.id }); toast('Yeni liste oluşturuldu', 'ok'); } });
  openMenu(x, y, items);
}

function confirmRemove(it) {
  modal({
    title: '“' + it.title + '” kaldırılsın mı?',
    text: it.kind === 'scene' ? 'Sahne kütüphaneden çıkar; Keşfet\'ten yeniden ekleyebilirsin.' : 'Dosyan diskte kalır, sadece kütüphaneden ve oynatma listelerinden çıkar.',
    ok: 'Kaldır',
    danger: true,
    onOk: () => send('remove', { id: it.id })
  });
}

// ---- sağ panel

let detailMedia = null;

function pauseDetailMedia() { if (detailMedia?.tagName === 'VIDEO') detailMedia.pause(); }
function resumeDetailMedia() { if (detailMedia?.tagName === 'VIDEO') detailMedia.play().catch(() => {}); }

function renderDetail(changed) {
  const box = $('#detail');
  const it = findItem(S.selected);
  applySelectionAccent();

  if (!changed && box.dataset.id === (it?.id || '') && box.dataset.v === stamp(it)) {
    refreshActiveBadges();
    return;
  }
  disposeMedia(detailMedia);
  detailMedia = null;
  box.dataset.id = it?.id || '';
  box.dataset.v = stamp(it);

  if (!it) {
    box.innerHTML = `<div class="detail-empty"><div>${I.library.replace('<svg', '<svg style="width:40px;height:40px;stroke-width:1.2"')}<p>Önizlemek ve ayarlamak için<br>bir duvar kağıdı seç</p></div></div>`;
    return;
  }

  const scene = it.kind === 'scene' ? sceneOf(it.sceneId) : null;
  const on = activeLabel(it.id);
  const targetLabel = S.target ? S.data.screens.find(s => s.device === S.target)?.label : null;
  const meta = it.kind === 'scene'
    ? (scene?.tags || []).map(t => `<span class="tag">${esc(t)}</span>`).join('')
    : `<span class="tag">${KIND[it.kind]}</span><span class="path" title="${esc(it.path)}">${esc(it.path)}</span>`;
  // Çevrimiçi kütüphaneden gelenler: atıf (CC lisansları ister)
  const credit = it.credit
    ? `<p class="credit">${esc(it.credit)}${it.source ? ` <button class="linkish" data-act="source">Kaynağı aç</button>` : ''}</p>`
    : '';

  let controls = '';
  if (it.kind === 'video' || it.kind === 'image') {
    controls += `
      <div class="d-section">
        <h3>Ekrana yerleşim</h3>
        <div class="segmented" data-prop="stretch" role="radiogroup">
          ${[['fill', 'Doldur'], ['fit', 'Sığdır'], ['stretch', 'Uzat']].map(([v, l]) =>
            `<button role="radio" data-v="${v}" aria-checked="${it.stretch === v}">${l}</button>`).join('')}
        </div>
      </div>`;
  }
  if (it.kind === 'video') {
    controls += `
      <div class="d-section">
        <h3>Oynatma</h3>
        ${slider('volume', 'Ses', it.volume, 0, 100, 1, v => v + '%')}
        ${slider('speed', 'Hız', it.speed, 0.25, 2, 0.05, v => (+v).toFixed(2).replace(/\.?0+$/, '') + '×')}
      </div>`;
  }
  if (scene) {
    controls += `<div class="d-section"><h3>Sahne ayarları</h3>${(scene.props || []).map(p => propControl(p, it.props?.[p.key] ?? p.default)).join('')}</div>`;
  }

  box.innerHTML = `
    <div class="stage enter">
      <div class="screen" style="--g:${itemGradient(it)}">
        ${(it.kind === 'image' || it.kind === 'video') && it.exists ? `<img src="${thumbUrl(it)}" alt="">` : ''}
        ${it.kind === 'scene' ? `<img src="${previewUrl(it.sceneId)}" alt="">` : ''}
      </div>
    </div>
    <div class="d-title"><h2 title="Yeniden adlandırmak için çift tıkla">${esc(it.title)}</h2></div>
    <div class="d-meta">${meta}</div>
    ${credit}
    ${scene?.description ? `<p class="d-desc">${esc(scene.description)}</p>` : ''}
    <div class="d-active" ${on ? '' : 'hidden'}>${esc(on ? on + ' oynuyor' : '')}</div>
    ${it.exists ? '' : '<p class="d-desc" style="color:var(--warn)">Dosya bulunamadı. Yeniden eklemek için dosyayı bu pencereye sürükle.</p>'}
    ${controls}
    <div class="d-actions">
      <button class="btn primary block" data-act="apply" ${it.exists ? '' : 'disabled'}>${I.play}${targetLabel ? esc(targetLabel) + ' için uygula' : 'Masaüstüne uygula'}</button>
      <div class="row">
        <button class="btn" data-act="playlist">${I.list}Listeye ekle</button>
        <button class="btn" data-act="reveal" ${it.kind === 'scene' || it.isUrl ? 'disabled' : ''}>${I.folder}Klasörü aç</button>
        <button class="btn icon danger" data-act="remove" title="Kütüphaneden kaldır" aria-label="Kütüphaneden kaldır">${I.trash}</button>
      </div>
    </div>`;

  // Önizleme: sahne ve video canlı oynar
  const scr = $('.screen', box);
  const live = previewElement(it, false);
  if (live) {
    scr.appendChild(live);
    detailMedia = live;
    if (live.tagName === 'VIDEO') live.playbackRate = it.speed || 1;
  }
  setTimeout(() => $('.stage', box)?.classList.remove('enter'), 1000);
}

/** Paneli yeniden çizmeyi gerektiren alanların özeti. */
function stamp(it) {
  if (!it) return '';
  return [it.title, it.kind, it.exists, it.path, it.credit, S.target, (S.data.screens || []).length].join('|');
}

function slider(key, label, value, min, max, step, fmt) {
  const p = ((value - min) / (max - min)) * 100;
  return `<label class="field"><span class="lab">${esc(label)}<output>${fmt(value)}</output></span>
    <input type="range" data-key="${key}" min="${min}" max="${max}" step="${step}" value="${value}" style="--p:${p}%"></label>`;
}

function propControl(p, value) {
  if (p.type === 'color') {
    return `<div class="color-row"><span class="lab">${esc(p.label)}</span>
      <label class="swatch" style="--v:${esc(value)}"><i></i><span>${esc(String(value).toUpperCase())}</span>
        <input type="color" data-prop-key="${esc(p.key)}" value="${esc(value)}" aria-label="${esc(p.label)}"></label></div>`;
  }
  if (p.type === 'bool') {
    return `<div class="switch-row"><span class="lab">${esc(p.label)}</span>
      <button class="switch" role="switch" data-prop-key="${esc(p.key)}" aria-checked="${value !== false}" aria-label="${esc(p.label)}"></button></div>`;
  }
  const min = p.min ?? 0, max = p.max ?? 1, step = p.step ?? 0.01;
  const pct = ((value - min) / (max - min)) * 100;
  const fmt = v => (step >= 1 ? Math.round(v) : (+v).toFixed(2).replace(/\.?0+$/, ''));
  return `<label class="field"><span class="lab">${esc(p.label)}<output>${fmt(value)}</output></span>
    <input type="range" data-prop-key="${esc(p.key)}" data-step="${step}" min="${min}" max="${max}" step="${step}" value="${value}" style="--p:${pct}%"></label>`;
}

// Özellik değişikliklerini kare başına bir mesaja indir
const pending = new Map();
let flushQueued = false;
function queueUpdate(id, patch) {
  const cur = pending.get(id) || {};
  if (patch.props) cur.props = { ...(cur.props || {}), ...patch.props };
  for (const k of Object.keys(patch)) if (k !== 'props') cur[k] = patch[k];
  pending.set(id, cur);
  if (flushQueued) return;
  flushQueued = true;
  setTimeout(() => {
    flushQueued = false;
    for (const [pid, p] of pending) send('update', { id: pid, ...p });
    pending.clear();
  }, 60);
}

function onSceneProp(it, key, value) {
  it.props = { ...(it.props || {}), [key]: value };
  queueUpdate(it.id, { props: { [key]: value } });
  // Önizleme iframe'ine canlı ilet
  if (detailMedia?.tagName === 'IFRAME') detailMedia.contentWindow?.postMessage({ type: 'props', props: { [key]: value } }, '*');
  if (key === 'color' || key === 'color2') {
    applySelectionAccent();
    const card = $(`#grid .card[data-id="${it.id}"]`);
    if (card) {
      card.style.setProperty('--c', itemColors(it)[0]);
      $('.thumb', card).style.setProperty('--g', itemGradient(it));
    }
  }
}

const detailEl = $('#detail');
detailEl.addEventListener('input', e => {
  const it = findItem(S.selected);
  if (!it) return;
  const t = e.target;
  if (t.type === 'range') {
    const min = +t.min, max = +t.max, v = +t.value;
    t.style.setProperty('--p', ((v - min) / (max - min)) * 100 + '%');
    const out = t.closest('.field')?.querySelector('output');
    if (t.dataset.key === 'volume') { it.volume = v; out.textContent = v + '%'; queueUpdate(it.id, { volume: v }); }
    else if (t.dataset.key === 'speed') {
      it.speed = v; out.textContent = v.toFixed(2).replace(/\.?0+$/, '') + '×';
      if (detailMedia?.tagName === 'VIDEO') detailMedia.playbackRate = v;
      queueUpdate(it.id, { speed: v });
    } else if (t.dataset.propKey) {
      const step = +t.dataset.step;
      out.textContent = step >= 1 ? Math.round(v) : v.toFixed(2).replace(/\.?0+$/, '');
      onSceneProp(it, t.dataset.propKey, v);
    }
  } else if (t.type === 'color') {
    const sw = t.closest('.swatch');
    sw.style.setProperty('--v', t.value);
    sw.querySelector('span').textContent = t.value.toUpperCase();
    onSceneProp(it, t.dataset.propKey, t.value);
  }
});

detailEl.addEventListener('click', e => {
  const it = findItem(S.selected);
  if (!it) return;
  const seg = e.target.closest('.segmented[data-prop] button');
  if (seg) {
    $$('button', seg.parentElement).forEach(b => b.setAttribute('aria-checked', String(b === seg)));
    it.stretch = seg.dataset.v;
    queueUpdate(it.id, { stretch: it.stretch });
    return;
  }
  const sw = e.target.closest('.switch[data-prop-key]');
  if (sw) {
    const v = sw.getAttribute('aria-checked') !== 'true';
    sw.setAttribute('aria-checked', String(v));
    onSceneProp(it, sw.dataset.propKey, v);
    return;
  }
  const act = e.target.closest('[data-act]');
  if (!act) return;
  switch (act.dataset.act) {
    case 'apply': applyItem(it.id); break;
    case 'playlist': { const r = act.getBoundingClientRect(); openPlaylistMenu(it, r.left, r.bottom + 6); break; }
    case 'reveal': send('reveal', { id: it.id }); break;
    case 'source': send('openSource', { id: it.id }); break;
    case 'remove': confirmRemove(it); break;
  }
});

detailEl.addEventListener('dblclick', e => { if (e.target.closest('.d-title h2')) startRename(); });

function startRename() {
  const it = findItem(S.selected);
  const h = $('#detail .d-title h2');
  if (!it || !h) return;
  const input = document.createElement('input');
  input.value = it.title;
  input.setAttribute('aria-label', 'Duvar kağıdının adı');
  h.replaceWith(input);
  input.focus();
  input.select();
  const done = save => {
    const v = input.value.trim();
    if (save && v && v !== it.title) {
      it.title = v;
      send('update', { id: it.id, title: v });
      const card = $(`#grid .card[data-id="${it.id}"] .title`);
      if (card) card.textContent = v;
    }
    renderDetail(true);
  };
  input.addEventListener('keydown', e => { if (e.key === 'Enter') done(true); if (e.key === 'Escape') done(false); });
  input.addEventListener('blur', () => done(true), { once: true });
}

// Önizleme ekranı imleçle hafifçe döner
detailEl.addEventListener('pointermove', e => {
  const stage = $('.stage', detailEl);
  if (!stage || document.body.classList.contains('calm')) return;
  const r = detailEl.getBoundingClientRect();
  stage.style.setProperty('--sx', ((e.clientX - r.left) / r.width - 0.5).toFixed(3));
  stage.style.setProperty('--sy', ((e.clientY - r.top) / r.height - 0.3).toFixed(3));
});
detailEl.addEventListener('pointerleave', () => {
  const stage = $('.stage', detailEl);
  stage?.style.setProperty('--sx', 0);
  stage?.style.setProperty('--sy', 0);
});

// ---- araç çubuğu

$('#search').addEventListener('input', e => { S.query = e.target.value; renderGrid(); });
$('#sort').addEventListener('change', e => { S.sort = e.target.value; renderGrid(); });
$('#kind-filter').addEventListener('click', e => {
  const b = e.target.closest('button');
  if (!b) return;
  S.kind = b.dataset.kind;
  renderKindCounts();
  renderGrid();
});

// ---------------------------------------------------------------- Keşfet

let ringTimer = null;
let ringHover = false;
let ringFrame = null;

function ringRadius(n) { return Math.round(170 / Math.tan(Math.PI / Math.max(n, 3))) + 60; }

function renderDiscover() {
  const scenes = S.data?.scenes || [];
  const box = $('#showcase');
  if (!scenes.length) { box.innerHTML = '<div class="empty"><h3>Hazır sahne bulunamadı</h3></div>'; return; }
  const n = scenes.length;
  const front = ((S.ring % n) + n) % n;
  const sc = scenes[front];
  const owned = S.data.items.find(i => i.kind === 'scene' && i.sceneId === sc.id);

  if (!$('.ring', box) || box.dataset.n !== String(n)) {
    box.dataset.n = n;
    const R = ringRadius(n);
    box.innerHTML = `
      <div class="show-info"></div>
      <div class="ring-wrap" tabindex="0" role="listbox" aria-label="Öne çıkan sahneler: sol ve sağ ok ile gez, Enter ile uygula"><div class="ring">
        ${scenes.map((s, i) => `
          <div class="ring-item" data-i="${i}" style="--g:url(${previewUrl(s.id)}) center / cover, linear-gradient(140deg, ${s.gradient?.[0] || '#111'}, ${s.gradient?.[1] || '#555'});--c:${s.gradient?.[1] || '#8b7cff'};transform:rotateY(${i * 360 / n}deg) translateZ(${R}px)">
            <span class="label">${esc(s.title)}</span>
          </div>`).join('')}
      </div></div>`;
    bindRingDrag($('.ring-wrap', box), n);
  }

  const R = ringRadius(n);
  $('.ring', box).style.transform = `translateZ(${-R}px) rotateY(${-S.ring * 360 / n}deg)`;
  $$('.ring-item', box).forEach((el, i) => el.classList.toggle('front', i === front));

  const info = $('.show-info', box);
  if (info.dataset.id !== sc.id || info.dataset.owned !== String(!!owned)) {
    const swapped = info.dataset.id && info.dataset.id !== sc.id;
    info.dataset.id = sc.id;
    info.dataset.owned = String(!!owned);
    info.innerHTML = `
      <h1>${esc(sc.title)}</h1>
      <p>${esc(sc.description || '')}</p>
      <div class="tags">${(sc.tags || []).map(t => `<span class="tag">${esc(t)}</span>`).join('')}</div>
      <div class="row">
        <button class="btn primary" data-scene-apply="${sc.id}">${I.play}Masaüstüne uygula</button>
        ${owned ? `<button class="btn" data-scene-open="${owned.id}">${I.edit}Ayarla</button>`
                : `<button class="btn" data-scene-add="${sc.id}">${I.plus}Kütüphaneye ekle</button>`}
      </div>
      <div class="dots">${scenes.map((s, i) => `<button aria-label="${esc(s.title)}" aria-current="${i === front}" data-dot="${i}"></button>`).join('')}</div>`;
    if (swapped) { info.classList.remove('swap'); void info.offsetWidth; info.classList.add('swap'); }
  }
  if (S.tab === 'discover') {
    bg.setImage(previewUrl(sc.id));
    setAccent(vivid(sc.gradient?.[1] || '#8b7cff'), vivid(sc.props?.find(p => p.key === 'color2')?.default || sc.gradient?.[0] || '#4fd6ff'));
  }

  // Öndeki kartta canlı önizleme (dönüş bitince)
  clearTimeout(ringFrame);
  $$('.ring-item iframe', box).forEach(f => { if (f.parentElement.dataset.i !== String(front)) { f.classList.remove('live'); setTimeout(() => disposeMedia(f), 600); } });
  if (S.tab === 'discover') {
    ringFrame = setTimeout(() => {
      const el = $(`.ring-item[data-i="${front}"]`, box);
      if (!el || $('iframe', el)) return;
      el.insertBefore(makeFrame(sceneUrl(sc.id, owned?.props || null, true), false), $('.label', el));
    }, 900);
  }

  renderSceneGrid();
}

/** Halkayı fareyle sağa sola sürükle, tekerlekle çevir; bırakınca en yakın karta oturur. */
function bindRingDrag(wrap, n) {
  const ring = $('.ring', wrap);
  const step = 360 / n;
  const degPerPx = 0.28;
  let drag = null;

  const frontNow = () => ((S.ring % n) + n) % n;
  const baseTransform = extra =>
    `translateZ(${-ringRadius(n)}px) rotateY(${-S.ring * step + extra}deg)`;

  wrap.addEventListener('pointerenter', () => { ringHover = true; });
  wrap.addEventListener('pointerleave', () => { ringHover = false; });

  wrap.addEventListener('pointerdown', e => {
    if (e.button !== 0) return;
    drag = { x: e.clientX, dx: 0, moved: false, id: e.pointerId, t: performance.now(), v: 0, lastX: e.clientX };
    wrap.setPointerCapture(e.pointerId);
  });
  wrap.addEventListener('pointermove', e => {
    if (!drag) return;
    const now = performance.now();
    drag.v = (e.clientX - drag.lastX) / Math.max(1, now - drag.t);
    drag.t = now;
    drag.lastX = e.clientX;
    drag.dx = e.clientX - drag.x;
    if (Math.abs(drag.dx) > 6 && !drag.moved) {
      drag.moved = true;
      wrap.classList.add('dragging');
    }
    if (drag.moved) ring.style.transform = baseTransform(drag.dx * degPerPx);
  });
  const end = e => {
    if (!drag) return;
    const d = drag;
    drag = null;
    wrap.classList.remove('dragging');
    if (wrap.hasPointerCapture(e.pointerId)) wrap.releasePointerCapture(e.pointerId);
    if (d.moved) {
      // Fırlatma hızı da hesaba katılır: hızlı kaydırma birkaç kart geçer
      const angle = d.dx * degPerPx + d.v * 180;
      const steps = -Math.round(angle / step);
      if (steps) rotateRing(steps);
      else ring.style.transform = baseTransform(0);
      return;
    }
    // Tıklama: yan karta tıklanırsa ona dön, öndekine tıklanırsa uygula
    const item = document.elementFromPoint(e.clientX, e.clientY)?.closest('.ring-item');
    if (!item) return;
    let diff = +item.dataset.i - frontNow();
    if (diff > n / 2) diff -= n;
    if (diff < -n / 2) diff += n;
    if (diff === 0) addScene(S.data.scenes[+item.dataset.i].id, true);
    else rotateRing(diff);
  };
  wrap.addEventListener('pointerup', end);
  wrap.addEventListener('pointercancel', end);

  // Klavye: oklarla dön, Enter ile öndekini uygula
  wrap.addEventListener('keydown', e => {
    if (e.key === 'ArrowLeft') { e.preventDefault(); rotateRing(-1); }
    else if (e.key === 'ArrowRight') { e.preventDefault(); rotateRing(1); }
    else if (e.key === 'Enter') { e.preventDefault(); addScene(S.data.scenes[frontNow()].id, true); }
  });

  let wheelLock = 0;
  wrap.addEventListener('wheel', e => {
    e.preventDefault();
    const now = performance.now();
    if (now - wheelLock < 320) return;
    wheelLock = now;
    rotateRing(Math.sign(e.deltaY || e.deltaX));
  }, { passive: false });
}

function rotateRing(d) {
  S.ring += d;
  renderDiscover();
}

function startRing() {
  clearInterval(ringTimer);
  ringTimer = setInterval(() => {
    if (ringHover || document.hidden || document.body.classList.contains('calm') || S.tab !== 'discover') return;
    rotateRing(1);
  }, 7000);
}
function stopRing() {
  clearInterval(ringTimer);
  ringTimer = null;
  clearTimeout(ringFrame);
  $$('#showcase iframe').forEach(disposeMedia);
}

function addScene(sceneId, apply) {
  send('addScene', { sceneId, apply, device: S.target });
  if (apply) bg.pulse();
}

$('#showcase').addEventListener('click', e => {
  const a = e.target.closest('[data-scene-apply]');
  if (a) return addScene(a.dataset.sceneApply, true);
  const b = e.target.closest('[data-scene-add]');
  if (b) return addScene(b.dataset.sceneAdd, false);
  const o = e.target.closest('[data-scene-open]');
  if (o) { S.selected = o.dataset.sceneOpen; switchTab('installed'); renderGrid(); renderDetail(true); return; }
  const dot = e.target.closest('[data-dot]');
  if (dot) {
    const n = S.data.scenes.length;
    const front = ((S.ring % n) + n) % n;
    rotateRing(+dot.dataset.dot - front);
  }
});

function renderSceneGrid() {
  const scenes = S.data?.scenes || [];
  const tags = ['Tümü', ...new Set(scenes.flatMap(s => s.tags || []))];
  if (!tags.includes(S.tag)) S.tag = 'Tümü';
  $('#tag-filter').innerHTML = tags.map(t => `<button role="radio" aria-checked="${t === S.tag}" data-tag="${esc(t)}">${esc(t)}</button>`).join('');

  const list = scenes.filter(s => S.tag === 'Tümü' || (s.tags || []).includes(S.tag));
  const grid = $('#scene-grid');
  grid.innerHTML = list.map((s, i) => {
    const owned = S.data.items.find(it => it.kind === 'scene' && it.sceneId === s.id);
    return `
      <div class="card scene-card" data-scene="${s.id}" style="--i:${i};--c:${s.gradient?.[1] || '#8b7cff'}" tabindex="0">
        <span class="thumb" style="--g:radial-gradient(120% 90% at 70% 110%, ${s.gradient?.[1]}cc, transparent 60%), linear-gradient(140deg, ${s.gradient?.[0]}, #05060c)">
          <img src="${previewUrl(s.id)}" alt="" draggable="false">
          <span class="glare"></span>
          ${owned ? '<span class="owned">Kütüphanede</span>' : ''}
          <span class="actions">
            ${owned ? '' : `<button class="btn" data-scene-add="${s.id}">${I.plus}Ekle</button>`}
            <button class="btn go" data-scene-apply="${s.id}">${I.play}Uygula</button>
          </span>
        </span>
        <span class="title">${esc(s.title)}</span>
        <span class="sub">${esc((s.tags || []).join(', '))}</span>
      </div>`;
  }).join('');
  $$('.card', grid).forEach(card => {
    const s = sceneOf(card.dataset.scene);
    const owned = S.data.items.find(it => it.kind === 'scene' && it.sceneId === s.id);
    bindCardMotion(card, { id: 'scene:' + s.id, kind: 'scene', sceneId: s.id, props: owned?.props || null, exists: true });
  });
}

$('#tag-filter').addEventListener('click', e => {
  const b = e.target.closest('button');
  if (!b) return;
  S.tag = b.dataset.tag;
  renderSceneGrid();
});
$('#scene-grid').addEventListener('click', e => {
  const a = e.target.closest('[data-scene-apply]');
  if (a) return addScene(a.dataset.sceneApply, true);
  const b = e.target.closest('[data-scene-add]');
  if (b) return addScene(b.dataset.sceneAdd, false);
  const card = e.target.closest('.card');
  if (card) {
    const n = S.data.scenes.length;
    const idx = S.data.scenes.findIndex(s => s.id === card.dataset.scene);
    const front = ((S.ring % n) + n) % n;
    let d = idx - front;
    if (d > n / 2) d -= n;
    if (d < -n / 2) d += n;
    rotateRing(d);
    $('.discover-scroll').scrollTo({ top: 0, behavior: 'smooth' });
  }
});

// ---------------------------------------------------------------- Oynatma listeleri

function playlistPlaying(id) {
  return Object.values(S.data?.status?.assignments || {}).includes('p:' + id);
}

function renderPlaylists() {
  if (!S.data) return;
  if (!S.plSelected && S.data.playlists.length) S.plSelected = S.data.playlists[0].id;
  renderPlaylistList();
  renderPlaylistEditor();
}

function mosaic(p) {
  const its = p.itemIds.map(findItem).filter(Boolean).slice(0, 4);
  const cells = [0, 1, 2, 3].map(i => {
    const it = its[i];
    if (!it) return '<span></span>';
    return `<span style="--g:${itemImage(it)}${itemGradient(it)}"></span>`;
  });
  return `<div class="mosaic">${cells.join('')}</div>`;
}

function renderPlaylistList() {
  const box = $('#pl-list');
  const pls = S.data.playlists;
  box.innerHTML = pls.length ? pls.map(p => `
    <button class="pl-item" data-id="${p.id}" aria-selected="${p.id === S.plSelected}">
      ${mosaic(p)}
      <span><strong>${esc(p.name)}</strong>
      <small>${p.itemIds.length} duvar kağıdı${playlistPlaying(p.id) ? '<span class="playing">Oynuyor</span>' : ''}</small></span>
    </button>`).join('') : '<p style="color:var(--faint);font-size:var(--fs-sm);padding:8px">Henüz liste yok.</p>';
}

$('#pl-list').addEventListener('click', e => {
  const b = e.target.closest('.pl-item');
  if (!b) return;
  S.plSelected = b.dataset.id;
  renderPlaylists();
});
$('#pl-new').addEventListener('click', () => send('plCreate', { name: 'Liste ' + (S.data.playlists.length + 1) }));

function renderPlaylistEditor() {
  const box = $('#pl-editor');
  const p = S.data.playlists.find(x => x.id === S.plSelected);
  if (!p) {
    box.innerHTML = `<div class="empty"><div>
      <div class="art">${I.list.replace('<svg', '<svg style="width:34px;height:34px"')}</div>
      <h3>Duvar kağıtlarını sırayla oynat</h3>
      <p>Bir liste oluştur, duvar kağıtlarını ekle; LiveWall belirlediğin aralıkla sıradakine geçsin.</p>
      <div class="row"><button class="btn primary" id="pl-new-2" style="height:40px;font-size:var(--fs-sm);padding:0 20px">${I.plus}Yeni liste</button></div>
    </div></div>`;
    $('#pl-new-2').addEventListener('click', () => send('plCreate', { name: 'Liste ' + (S.data.playlists.length + 1) }));
    return;
  }
  const active = document.activeElement;
  if (box.dataset.id === p.id && active && box.contains(active) && active.matches('input')) {
    // Yazarken kutuyu yeniden çizme; sadece satırları tazele
    renderPlaylistRows(p);
    return;
  }
  box.dataset.id = p.id;
  box.innerHTML = `
    <input class="pl-name" value="${esc(p.name)}" aria-label="Liste adı" spellcheck="false">
    <div class="pl-opts">
      <span class="opt">Her
        <span class="stepper"><button data-step="-1" aria-label="Azalt">−</button><input type="number" min="1" max="1440" value="${p.interval}" aria-label="Dakika"><button data-step="1" aria-label="Artır">+</button></span>
        dakikada bir değiştir</span>
      <span class="opt"><button class="switch" role="switch" id="pl-shuffle" aria-checked="${p.shuffle}" aria-label="Karışık sıra"></button>Karışık sıra</span>
    </div>
    <div class="pl-items" id="pl-items"></div>
    <button class="pl-add" id="pl-add">${I.plus}Duvar kağıdı ekle</button>
    <div class="pl-foot">
      <button class="btn primary" id="pl-apply">${I.play}${playlistPlaying(p.id) ? 'Baştan oynat' : 'Bu listeyi oynat'}</button>
      <span class="spacer"></span>
      <button class="btn danger" id="pl-delete">${I.trash}Listeyi sil</button>
    </div>`;
  renderPlaylistRows(p);

  let nameTimer;
  $('.pl-name', box).addEventListener('input', e => {
    clearTimeout(nameTimer);
    const v = e.target.value.trim();
    if (!v) return;                       // boş ad kaydedilmez; çıkınca eski ad geri gelir
    nameTimer = setTimeout(() => { p.name = v; send('plUpdate', { id: p.id, name: v }); renderPlaylistList(); }, 400);
  });
  $('.pl-name', box).addEventListener('blur', e => { if (!e.target.value.trim()) e.target.value = p.name; });
  const num = $('.stepper input', box);
  const setInterval_ = v => {
    v = Math.max(1, Math.min(1440, Math.round(v) || 1));
    num.value = v; p.interval = v;
    send('plUpdate', { id: p.id, interval: v });
  };
  $$('.stepper button', box).forEach(b => b.addEventListener('click', () => setInterval_(+num.value + +b.dataset.step)));
  num.addEventListener('change', () => setInterval_(+num.value));
  $('#pl-shuffle').addEventListener('click', e => {
    const v = e.currentTarget.getAttribute('aria-checked') !== 'true';
    e.currentTarget.setAttribute('aria-checked', String(v));
    send('plUpdate', { id: p.id, shuffle: v });
  });
  $('#pl-add').addEventListener('click', e => {
    const r = e.currentTarget.getBoundingClientRect();
    const candidates = S.data.items.filter(it => !p.itemIds.includes(it.id));
    if (!candidates.length) { toast('Kütüphanedeki tüm duvar kağıtları zaten bu listede.', 'info'); return; }
    openMenu(r.left, r.bottom + 6, [{ head: 'Kütüphaneden seç' }, ...candidates.map(it => ({
      thumb: it, label: it.title, action: () => send('plUpdate', { id: p.id, addItem: it.id })
    }))]);
  });
  $('#pl-apply').addEventListener('click', () => { send('apply', { target: 'p:' + p.id, device: S.target }); bg.pulse(); });
  $('#pl-delete').addEventListener('click', () => modal({
    title: '“' + p.name + '” silinsin mi?',
    text: 'Liste silinir; içindeki duvar kağıtları kütüphanede kalır.',
    ok: 'Listeyi sil', danger: true,
    onOk: () => { S.plSelected = null; send('plDelete', { id: p.id }); }
  }));
}

function renderPlaylistRows(p) {
  const box = $('#pl-items');
  if (!box) return;
  const its = p.itemIds.map(findItem).filter(Boolean);
  box.innerHTML = its.length ? its.map((it, i) => {
    const img = itemImage(it);
    return `
      <div class="pl-row" draggable="true" data-id="${it.id}">
        <span class="handle" title="Sürükleyerek sırala">${I.grip}</span>
        <span class="num">${i + 1}</span>
        <span class="mini" style="--g:${img}${itemGradient(it)}"></span>
        <span><strong>${esc(it.title)}</strong><small>${KIND[it.kind]}</small></span>
        <button class="x" data-remove="${it.id}" title="Listeden çıkar" aria-label="Listeden çıkar">${I.x}</button>
      </div>`;
  }).join('') : '<p style="color:var(--faint);font-size:var(--fs-sm);margin:0">Liste boş. Aşağıdan ya da Yüklü sekmesinde sağ tıklayarak duvar kağıdı ekle.</p>';

  let dragId = null;
  $$('.pl-row', box).forEach(row => {
    row.addEventListener('dragstart', e => { dragId = row.dataset.id; row.classList.add('dragging'); e.dataTransfer.effectAllowed = 'move'; e.dataTransfer.setData('text/x-livewall', dragId); });
    row.addEventListener('dragend', () => { row.classList.remove('dragging'); $$('.pl-row.over', box).forEach(r => r.classList.remove('over')); });
    row.addEventListener('dragover', e => { if (!dragId) return; e.preventDefault(); e.stopPropagation(); row.classList.add('over'); });
    row.addEventListener('dragleave', () => row.classList.remove('over'));
    row.addEventListener('drop', e => {
      if (!dragId) return;
      e.preventDefault(); e.stopPropagation();
      const ids = p.itemIds.filter(x => x !== dragId);
      ids.splice(ids.indexOf(row.dataset.id) + (dragId && p.itemIds.indexOf(dragId) < p.itemIds.indexOf(row.dataset.id) ? 1 : 0), 0, dragId);
      p.itemIds = ids;
      dragId = null;
      renderPlaylistRows(p);
      send('plUpdate', { id: p.id, itemIds: ids });
    });
  });
  box.onclick = e => {
    const x = e.target.closest('[data-remove]');
    if (!x) return;
    p.itemIds = p.itemIds.filter(id => id !== x.dataset.remove);
    renderPlaylistRows(p);
    send('plUpdate', { id: p.id, itemIds: p.itemIds });
  };
}

// ---------------------------------------------------------------- Ayarlar

function renderSettings() {
  const c = S.data.settings;
  const perf = (key, title, hint) => `
    <div class="set-row">
      <div class="txt"><strong>${title}</strong><small>${hint}</small></div>
      <div class="segmented" data-setting="${key}" role="radiogroup" aria-label="${title}">
        ${[['keep', 'Devam et'], ['pause', 'Duraklat'], ['stop', 'Durdur']].map(([v, l]) =>
          `<button role="radio" data-v="${v}" aria-checked="${c[key] === v}">${l}</button>`).join('')}
      </div>
    </div>`;
  const sw = (key, title, hint, val) => `
    <div class="set-row">
      <div class="txt"><strong>${title}</strong>${hint ? `<small>${hint}</small>` : ''}</div>
      <button class="switch" role="switch" data-setting="${key}" aria-checked="${!!val}" aria-label="${title}"></button>
    </div>`;

  $('#settings').innerHTML = `
    <div class="settings-inner">
      <h1>Ayarlar</h1>
      <p class="lead">Duvar kağıtları oyun oynarken ya da pil ile çalışırken bilgisayarını yavaşlatmasın diye ne yapacaklarını buradan seç.</p>

      <section class="set-group">
        <h2>Performans</h2>
        ${perf('onFullscreen', 'Başka bir uygulama tam ekranken', 'Oyunlar ve tam ekran videolar. Kural sadece o monitörde uygulanır.')}
        ${perf('onMaximized', 'Bir pencere ekranı kapladığında', 'Duvar kağıdı zaten görünmüyorken.')}
        ${perf('onFocused', 'Başka bir uygulama odaktayken', 'Masaüstü dışında herhangi bir pencere öndeyken.')}
        ${perf('onBattery', 'Pille çalışırken', 'Dizüstü bilgisayarlarda pil ömrünü korur.')}
        <div class="set-row">
          <div class="txt"><strong>Sahne kare hızı</strong><small>Hazır sahneler ve web duvar kağıtları için üst sınır. Düşük değer daha az GPU kullanır.</small></div>
          <div class="segmented" data-setting="fps" role="radiogroup" aria-label="Kare hızı">
            ${[30, 60, 120].map(v => `<button role="radio" data-v="${v}" aria-checked="${c.fps === v}">${v} FPS</button>`).join('')}
          </div>
        </div>
      </section>

      <section class="set-group">
        <h2>Etkileşim ve ses</h2>
        ${sw('mouse', 'Fare etkileşimi', 'Sahneler ve web duvar kağıtları masaüstündeki imleci takip eder, tıklamaları alır.', c.mouse)}
        ${sw('muted', 'Tüm duvar kağıtlarını sustur', '', c.muted)}
        <div class="set-row">
          <div class="txt"><strong>Ana ses düzeyi</strong><small>Her videonun kendi ses ayarıyla çarpılır.</small></div>
          <div class="ctl"><input type="range" data-setting="volume" aria-label="Ana ses düzeyi" min="0" max="100" step="1" value="${Math.round(c.volume * 100)}" style="--p:${c.volume * 100}%"><output>${Math.round(c.volume * 100)}%</output></div>
        </div>
      </section>

      <section class="set-group" id="music-settings"></section>

      <section class="set-group">
        <h2>Uygulama</h2>
        ${sw('autostart', 'Windows ile başlat', 'Oturum açınca pencere açmadan, tepside başlar.', c.autostart)}
        ${sw('reducedMotion', 'Hareketi azalt', 'Arayüzdeki 3D arka planı ve geçiş animasyonlarını durdurur.', c.reducedMotion)}
        <div class="set-row">
          <div class="txt"><strong>Dosyalar</strong><small>Kütüphane, ayarlar ve günlük %AppData%\\LiveWall klasöründe. Sorun olursa önce günlüğe bak.</small></div>
          <div class="ctl"><button class="btn" data-cmd="openFolder">${I.folder}Klasörü aç</button><button class="btn" data-cmd="openLog">Günlüğü aç</button></div>
        </div>
        <div class="set-row">
          <div class="txt"><strong>LiveWall'dan çık</strong><small>Pencereyi kapatmak uygulamayı tepside bırakır; bu düğme duvar kağıtlarını da kapatır.</small></div>
          <button class="btn danger" data-cmd="exit">Çık</button>
        </div>
      </section>
      <p class="about">LiveWall ${esc(S.data.version)}</p>
    </div>`;
  renderMusicSettings();
}

// ---------------------------------------------------------------- müzik

const music = () => S.data?.status?.music;

function renderMusic() {
  const mu = music();
  const box = $('#music');
  if (!mu) { box.hidden = true; return; }
  box.hidden = false;
  const t = mu.tracks[mu.index];
  const playing = mu.on && !mu.paused;
  box.classList.toggle('on', mu.on);
  box.classList.toggle('playing', mu.on && mu.playing);
  const tg = $('#music-toggle');
  // Ana düğme: çal/duraklat. Müzik kapalıysa açar; tamamen kapatmak Ayarlar > Müzik'te.
  tg.innerHTML = playing ? I.pause : I.play;
  tg.title = !mu.on ? 'Klasik müzik çal' : playing ? 'Müziği duraklat' : 'Müziği sürdür';
  tg.setAttribute('aria-label', tg.title);
  $('#music-title').innerHTML = mu.on
    ? `<span class="wave">${I.wave}</span><strong>${esc(t.title)}</strong><span>${esc(t.composer.split(' ').pop())}</span>`
    : `<span>Müzik kapalı</span>`;
  $('#music-next').hidden = !mu.on;
  $('#music-prev').hidden = !mu.on;
}

function renderMusicSettings() {
  const box = $('#music-settings');
  const mu = music();
  if (!box || !mu) return;
  // Kaydırıcı sürüklenirken yeniden çizme (tutamaç elden kaçmasın)
  if (box.contains(document.activeElement) && document.activeElement.type === 'range') return;
  const sw = (key, title, hint, val) => `
    <div class="set-row">
      <div class="txt"><strong>${title}</strong>${hint ? `<small>${hint}</small>` : ''}</div>
      <button class="switch" role="switch" data-music="${key}" aria-checked="${!!val}" aria-label="${title}"></button>
    </div>`;
  const vol = Math.round(mu.volume * 100);
  box.innerHTML = `
    <h2>Müzik</h2>
    ${sw('toggle', 'Arka planda klasik müzik çal', 'Pencere kapalıyken de tepside çalmaya devam eder.', mu.on)}
    <ol class="tracks">
      ${mu.tracks.map((t, i) => `
        <li><button data-track="${i}" class="${i === mu.index ? 'cur' : ''}${i === mu.index && mu.on && mu.playing ? ' playing' : ''}">
          <span class="n">${i === mu.index && mu.on && mu.playing ? `<span class="wave">${I.wave}</span>` : i + 1}</span>
          <span class="tt"><strong>${esc(t.title)}</strong><small>${esc(t.composer)}, seslendiren ${esc(t.performer)}</small></span>
        </button></li>`).join('')}
    </ol>
    <div class="set-row">
      <div class="txt"><strong>Müzik ses düzeyi</strong></div>
      <div class="ctl"><input type="range" data-music="volume" aria-label="Müzik ses düzeyi" min="0" max="100" step="1" value="${vol}" style="--p:${vol}%"><output>${vol}%</output></div>
    </div>
    ${sw('shuffle', 'Karışık çal', '', mu.shuffle)}
    ${sw('pauseFullscreen', 'Tam ekranda sustur', 'Oyun ya da film tam ekrandayken müzik kısılarak durur.', mu.pauseFullscreen)}`;
}

$('#settings').addEventListener('click', e => {
  const tr = e.target.closest('[data-track]');
  if (tr) { send('music', { action: 'play', index: +tr.dataset.track }); return; }
  const sw = e.target.closest('.switch[data-music]');
  if (!sw) return;
  const key = sw.dataset.music;
  const v = sw.getAttribute('aria-checked') !== 'true';
  sw.setAttribute('aria-checked', String(v));
  send('music', key === 'toggle' ? { action: 'toggle' } : { action: key, value: v });
});
$('#settings').addEventListener('input', e => {
  const t = e.target;
  if (t.dataset.music !== 'volume') return;
  t.style.setProperty('--p', t.value + '%');
  t.nextElementSibling.textContent = t.value + '%';
  music().volume = t.value / 100;
  send('music', { action: 'volume', value: t.value / 100 });
});
$('#music-toggle').addEventListener('click', () => send('music', { action: 'playpause' }));
$('#music-next').addEventListener('click', () => send('music', { action: 'next' }));
$('#music-prev').addEventListener('click', () => send('music', { action: 'prev' }));
$('#music-title').addEventListener('click', () => switchTab('settings', () => $('#music-settings')?.scrollIntoView({ behavior: 'smooth', block: 'center' })));

$('#settings').addEventListener('click', e => {
  const seg = e.target.closest('.segmented[data-setting] button');
  if (seg) {
    const key = seg.parentElement.dataset.setting;
    $$('button', seg.parentElement).forEach(b => b.setAttribute('aria-checked', String(b === seg)));
    const v = key === 'fps' ? +seg.dataset.v : seg.dataset.v;
    S.data.settings[key] = v;
    send('setting', { key, value: v });
    return;
  }
  const sw = e.target.closest('.switch[data-setting]');
  if (sw) {
    const key = sw.dataset.setting;
    const v = sw.getAttribute('aria-checked') !== 'true';
    sw.setAttribute('aria-checked', String(v));
    S.data.settings[key] = v;
    send('setting', { key, value: v });
    if (key === 'reducedMotion') applyCalm();
    return;
  }
  const cmd = e.target.closest('[data-cmd]');
  if (cmd) send(cmd.dataset.cmd);
});
$('#settings').addEventListener('input', e => {
  const t = e.target;
  if (t.dataset.setting !== 'volume') return;
  t.style.setProperty('--p', t.value + '%');
  t.nextElementSibling.textContent = t.value + '%';
  S.data.settings.volume = t.value / 100;
  send('setting', { key: 'volume', value: t.value / 100 });
});

function applyCalm() {
  const calm = !!S.data?.settings?.reducedMotion || matchMedia('(prefers-reduced-motion: reduce)').matches;
  document.body.classList.toggle('calm', calm);
  bg.setCalm(calm);
}

// ---------------------------------------------------------------- durum çubuğu

function renderStatus() {
  const st = S.data?.status;
  if (!st) return;
  const box = $('#status');
  const [mons, state] = String(st.summary || '').split('•').map(s => s.trim());
  const anything = Object.keys(st.active || {}).length > 0;
  box.className = 'status ' + (st.paused ? 'paused' : anything && state === 'Çalışıyor' ? 'playing' : anything ? 'paused' : '');
  const what = !anything ? 'Masaüstünde duvar kağıdı yok' : state || '';
  $('.text', box).innerHTML = `<strong style="color:var(--text)">${esc(what)}</strong>&nbsp;&nbsp;<span style="color:var(--faint)">${esc(mons || '')}</span>`;
  const pb = $('#pause');
  pb.setAttribute('aria-pressed', String(!!st.paused));
  pb.innerHTML = (st.paused ? I.play : I.pause) + `<span>${st.paused ? 'Devam ettir' : 'Duraklat'}</span>`;
}

$('#pause').addEventListener('click', () => send('pause'));
$('#next').addEventListener('click', () => send('next'));
$('#add-file').addEventListener('click', () => send('addFiles'));
$('#add-url').addEventListener('click', () => {
  modal({
    title: 'Web adresi ekle',
    text: 'Duvar kağıdı olacak sayfanın adresi. Web duvar kağıtları videodan daha fazla bellek kullanabilir.',
    input: { type: 'url', placeholder: 'https://', value: 'https://' },
    ok: 'Ekle',
    validate: v => /^https?:\/\/\S+\.\S+/i.test(v.trim()) ? '' : 'Adres http:// ya da https:// ile başlamalı.',
    onOk: v => send('addUrl', { url: v.trim() })
  });
});

// ---------------------------------------------------------------- menü, modal, bildirim

const menuEl = $('#menu');
function openMenu(x, y, items) {
  menuEl.innerHTML = '';
  for (const it of items) {
    if (it === 'sep') { menuEl.appendChild(document.createElement('hr')); continue; }
    if (it.head) { const h = document.createElement('div'); h.className = 'head'; h.textContent = it.head; menuEl.appendChild(h); continue; }
    const b = document.createElement('button');
    b.setAttribute('role', 'menuitem');
    if (it.danger) b.className = 'danger';
    if (it.disabled) { b.disabled = true; b.style.opacity = .45; }
    b.innerHTML = (it.thumb ? `<span class="mini" style="--g:${itemImage(it.thumb)}${itemGradient(it.thumb)}"></span>` : it.icon || '') + `<span>${esc(it.label)}</span>`;
    b.addEventListener('click', ev => { ev.stopPropagation(); closeMenu(); it.action?.(); });
    menuEl.appendChild(b);
  }
  menuEl.hidden = false;
  const r = menuEl.getBoundingClientRect();
  const left = Math.min(x, innerWidth - r.width - 10);
  const top = y + r.height > innerHeight - 10 ? Math.max(10, y - r.height) : y;
  menuEl.style.left = left + 'px';
  menuEl.style.top = top + 'px';
  menuEl.style.setProperty('--ox', `${x - left}px ${y - top}px`);
  $('button:not([disabled])', menuEl)?.focus();
}
function closeMenu() { menuEl.hidden = true; }
document.addEventListener('pointerdown', e => { if (!menuEl.hidden && !menuEl.contains(e.target)) closeMenu(); });
addEventListener('blur', closeMenu);
addEventListener('resize', () => { closeMenu(); placeInk(); });

function modal({ title, text, input, ok = 'Tamam', danger, validate, onOk }) {
  const back = $('#modal');
  back.innerHTML = `
    <div class="modal" role="dialog" aria-modal="true" aria-labelledby="mt">
      <h2 id="mt">${esc(title)}</h2>
      ${text ? `<p>${esc(text)}</p>` : ''}
      ${input ? `<input type="${input.type || 'text'}" placeholder="${esc(input.placeholder || '')}" value="${esc(input.value || '')}" spellcheck="false"><div class="err"></div>` : ''}
      <div class="row">
        <button class="btn ghost" data-m="cancel">Vazgeç</button>
        <button class="btn ${danger ? 'confirm' : 'primary'}" data-m="ok">${esc(ok)}</button>
      </div>
    </div>`;
  const opener = document.activeElement;
  back.hidden = false;
  syncWebView(); // Pixabay görünümü modalın üstünü örtmesin
  const inp = $('input', back);
  const close = () => {
    back.hidden = true;
    syncWebView();
    back.innerHTML = '';
    if (opener?.isConnected) opener.focus();   // odağı açan öğeye geri ver
  };
  const submit = () => {
    const v = inp ? inp.value : undefined;
    const err = validate ? validate(v) : '';
    if (err) { $('.err', back).textContent = err; inp?.focus(); return; }
    close();
    onOk?.(v);
  };
  back.onclick = e => {
    if (e.target === back || e.target.closest('[data-m="cancel"]')) close();
    else if (e.target.closest('[data-m="ok"]')) submit();
  };
  back.onkeydown = e => {
    if (e.key === 'Escape') { e.preventDefault(); close(); return; }
    // Enter sadece metin kutusundan gönderir; düğmelerde Enter zaten o düğmeye tıklar
    // (odak "Vazgeç"teyken Enter silme işlemini çalıştırmamalı).
    if (e.key === 'Enter' && e.target === inp) { e.preventDefault(); submit(); return; }
    if (e.key === 'Tab') {                     // odak penceresinin içinde kalsın
      const f = $$('input, button', back);
      const i = f.indexOf(document.activeElement);
      const n = (i + (e.shiftKey ? -1 : 1) + f.length) % f.length;
      e.preventDefault();
      f[n].focus();
    }
  };
  if (inp) { inp.focus(); inp.setSelectionRange(inp.value.length, inp.value.length); }
  else $(danger ? '[data-m="cancel"]' : '[data-m="ok"]', back).focus();   // silmede güvenli olan seçili
}

function toast(text, kind = 'info') {
  const box = $('#toasts');
  const t = document.createElement('div');
  t.className = 'toast ' + kind;
  t.innerHTML = `<i></i><span>${esc(text)}</span>`;
  box.appendChild(t);
  while (box.children.length > 4) box.firstChild.remove();
  setTimeout(() => { t.classList.add('out'); setTimeout(() => t.remove(), 320); }, kind === 'error' || kind === 'warn' ? 5200 : 3000);
}

// ---------------------------------------------------------------- pencere

$$('.tabs button').forEach(b => b.addEventListener('click', () => switchTab(b.dataset.tab)));
// Sekmeler: ok tuşlarıyla gezinme (ARIA tab deseni), sadece seçili sekme Tab sırasında
$('.tabs').addEventListener('keydown', e => {
  const tabs = $$('.tabs button');
  const i = tabs.indexOf(document.activeElement);
  if (i < 0 || !['ArrowLeft', 'ArrowRight', 'Home', 'End'].includes(e.key)) return;
  e.preventDefault();
  const n = e.key === 'Home' ? 0 : e.key === 'End' ? tabs.length - 1
    : (i + (e.key === 'ArrowRight' ? 1 : -1) + tabs.length) % tabs.length;
  tabs[n].focus();
  switchTab(tabs[n].dataset.tab);
});
$$('.winbtns button').forEach(b => b.addEventListener('click', () => send('win', { action: b.dataset.win })));
$$('.grip').forEach(g => g.addEventListener('pointerdown', e => { if (e.button === 0) send('resize', { dir: +g.dataset.dir }); }));

document.addEventListener('keydown', e => {
  if (e.key === 'Escape') { closeMenu(); }
  if (e.ctrlKey && e.key.toLowerCase() === 'f') { e.preventDefault(); switchTab('installed'); $('#search').focus(); }
});
document.addEventListener('contextmenu', e => { if (!e.target.closest('input')) e.preventDefault(); });

// Dosya sürükle-bırak: yollar C#'a dosya nesnesi olarak gider
const drop = $('#drop');
let dragDepth = 0;
const hasFiles = e => [...(e.dataTransfer?.types || [])].includes('Files');
document.addEventListener('dragenter', e => { if (!hasFiles(e)) return; e.preventDefault(); dragDepth++; drop.hidden = false; });
document.addEventListener('dragover', e => { if (!hasFiles(e)) return; e.preventDefault(); e.dataTransfer.dropEffect = 'copy'; });
document.addEventListener('dragleave', e => { if (!hasFiles(e)) return; dragDepth = Math.max(0, dragDepth - 1); if (!dragDepth) drop.hidden = true; });
document.addEventListener('drop', e => {
  if (!hasFiles(e)) return;
  e.preventDefault();
  dragDepth = 0;
  drop.hidden = true;
  if (wv && e.dataTransfer.files.length) wv.postMessageWithAdditionalObjects({ type: 'drop' }, e.dataTransfer.files);
});

// Başla
send('ready');
if (!wv) {
  // Tarayıcıda açıldıysa (geliştirme): bağlantı yok uyarısı
  document.body.classList.remove('booting');
  $('#status .text').textContent = 'LiveWall uygulamasına bağlı değil';
}

// ---------------------------------------------------------------- Pixabay
// Pixabay'in video sayfası C# tarafında ayrı bir WebView2'de açılır ve #web-host alanının üstüne yerleştirilir.
// Bu sayfa alanın konumunu bildirir, gezinme düğmelerini ve indirme ilerlemesini yönetir.

function webVisible() {
  return S.tab === 'online' && !document.hidden && $('#modal').hidden;
}
function syncWebView() {
  if (!webVisible()) { send('browseView', { show: false }); return; }
  const r = $('#web-host').getBoundingClientRect();
  send('browseView', { show: true, x: Math.round(r.left), y: Math.round(r.top), w: Math.round(r.width), h: Math.round(r.height) });
}
function openOnline() {
  document.body.classList.add('web-on');
  syncWebView();
  setTimeout(syncWebView, 400); // sayfa geçiş animasyonu bitince kesin konum
}
new ResizeObserver(() => { if (S.tab === 'online') syncWebView(); }).observe($('#web-host'));
document.addEventListener('visibilitychange', syncWebView);

function onWebNav(m) {
  $('#st-back').disabled = !m.canBack;
  $('#st-forward').disabled = !m.canForward;
  $('#st-progress').classList.toggle('on', !!m.loading);
  if (m.title) $('#st-title').textContent = m.title.split(/\s[-|–·]\s/)[0].trim() || 'Pixabay videoları';
}
function onDownload(m) {
  const box = $('#web-dl');
  if (!m.name) { if (!m.active) box.hidden = true; return; }
  box.hidden = false;
  const pct = m.total > 0 ? Math.min(100, Math.round(m.got / m.total * 100)) : null;
  $('.bar i', box).style.width = (pct ?? 30) + '%';
  const mb = x => (x / 1048576).toFixed(1);
  $('.txt', box).textContent = `İndiriliyor: ${m.name} · ${pct != null ? pct + '%' : mb(m.got) + ' MB'}${m.active > 1 ? ` (+${m.active - 1})` : ''}`;
}

for (const [id, action] of [['#st-back', 'back'], ['#st-forward', 'forward'], ['#st-reload', 'reload'], ['#st-home', 'home'], ['#st-ext', 'external']])
  $(id).addEventListener('click', () => send('browseNav', { action }));

// ---------------------------------------------------------------- Güncelleme
// C# tarafı GitHub'daki son sürüme bakar; yeni sürüm varsa alt çubukta "Güncelle" düğmesi görünür.
function renderUpdate() {
  const u = S.data && S.data.update, b = $('#update');
  b.hidden = !u;
  if (!u) return;
  const busy = u.pct >= 0;
  b.disabled = busy;
  $('span', b).textContent = busy ? (u.pct >= 100 ? 'Kuruluyor…' : `İndiriliyor %${u.pct}`) : `Güncelle (${u.version})`;
  b.title = u.installable
    ? `LiveWall ${u.version} hazır. Basınca indirilir, uygulama kapanıp güncellenir ve yeniden açılır.`
    : `LiveWall ${u.version} çıktı. Basınca indirme sayfası açılır.`;
}
$('#update').addEventListener('click', () => send('appUpdate'));
