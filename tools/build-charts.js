#!/usr/bin/env node
// Builds docs/charts/*.svg (static, light/dark aware) and docs/index.html (interactive page)
// from data/benchmark.json.  No dependencies:  node tools/build-charts.js
'use strict';
const fs = require('fs');
const path = require('path');
const ROOT = path.join(__dirname, '..');
const D = JSON.parse(fs.readFileSync(path.join(ROOT, 'data', 'benchmark.json'), 'utf8'));
const A = D.runA, B = D.runB, C = D.runC;

// ---------- palette (validated with the dataviz validator, both modes pass) ----------
const THEME = `
:root{--surface:#ffffff;--t1:#191919;--t2:#666666;--grid:#ececec;--axis:#c9c9c9;--before:#f47230;--after:#257de0}
@media (prefers-color-scheme:dark){:root:where(:not([data-theme="light"])){--surface:#191919;--t1:#efefef;--t2:#9c9c9c;--grid:#2c2c2c;--axis:#444444;--before:#e76624;--after:#338ced}}
:root[data-theme="dark"]{--surface:#191919;--t1:#efefef;--t2:#9c9c9c;--grid:#2c2c2c;--axis:#444444;--before:#e76624;--after:#338ced}`;
const MARKS = `
.bg{fill:var(--surface)} .t1{fill:var(--t1)} .t2{fill:var(--t2)}
.grid{stroke:var(--grid);stroke-width:1} .axis{stroke:var(--axis);stroke-width:1}
.fb{fill:var(--before)} .fa{fill:var(--after)} .sb{stroke:var(--before)} .sa{stroke:var(--after)}
.line{fill:none;stroke-width:2;stroke-linecap:round;stroke-linejoin:round}
.ref{stroke:var(--t2);stroke-width:1.5;stroke-dasharray:6 4;fill:none}
.ring{stroke:var(--surface);stroke-width:2}
.hit{fill:transparent} .hit:hover{fill:var(--t1);fill-opacity:.06}
text{font-family:var(--font-sans,"IBM Plex Sans Thai","Leelawadee UI","Noto Sans Thai",system-ui,sans-serif)}`;

const W = 860;
let BARE = false; // bare = no title/subtitle/background/legend inside the SVG (the web page draws those in HTML)
const dy = () => (BARE ? 68 : 0);
const esc = s => String(s).replace(/&/g, '&amp;').replace(/</g, '&lt;').replace(/>/g, '&gt;').replace(/"/g, '&quot;');
const num = (x, d = 1) => Number(x).toLocaleString('en-US', { maximumFractionDigits: d, minimumFractionDigits: 0 });
const LBL = { before: 'ก่อน (PL1 65 W)', after: 'หลัง (PL1 125 W)' };

function open(id, title, sub, h, standalone) {
  if (BARE) return `<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 ${W} ${h}" role="img" aria-labelledby="${id}-t ${id}-d" font-size="12"><title id="${id}-t">${esc(title)}</title><desc id="${id}-d">${esc(sub)}</desc>`;
  return `<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 ${W} ${h}" width="${W}" height="${h}" role="img" aria-labelledby="${id}-t ${id}-d" font-size="12">
<title id="${id}-t">${esc(title)}</title><desc id="${id}-d">${esc(sub)}</desc>
${standalone ? `<style>${THEME}${MARKS}</style>` : ''}<rect class="bg" width="${W}" height="${h}" rx="8"/>
<text class="t1" x="24" y="30" font-size="16" font-weight="600">${esc(title)}</text>
<text class="t2" x="24" y="50" font-size="12">${esc(sub)}</text>`;
}
function head(id, title, sub, h, standalone) { return open(id, title, sub, h, standalone) + (BARE ? '' : legend(W - 24 - 270, 62)); }
function legend(x, y) {
  return `<g transform="translate(${x},${y})"><rect class="fb" width="12" height="12" rx="3"/><text class="t1" x="18" y="10.5">${LBL.before}</text>` +
    `<rect class="fa" x="140" width="12" height="12" rx="3"/><text class="t1" x="158" y="10.5">${LBL.after}</text></g>`;
}
function niceTicks(max, n = 5) {
  const raw = max / n, mag = Math.pow(10, Math.floor(Math.log10(raw)));
  const step = [1, 2, 2.5, 5, 10].map(m => m * mag).find(s => s >= raw);
  const top = Math.ceil(max / step) * step; const t = [];
  for (let v = 0; v <= top + 1e-9; v += step) t.push(+v.toFixed(6));
  return t;
}
// rounded-top bar (4px data end, square baseline)
function bar(x, y, w, h, cls, tip) {
  const r = Math.min(4, w / 2, h);
  const d = `M${x},${y + h}V${y + r}Q${x},${y} ${x + r},${y}H${x + w - r}Q${x + w},${y} ${x + w},${y + r}V${y + h}Z`;
  return `<path class="${cls}" d="${d}" data-tip="${esc(tip)}"/>`;
}

// ---------- grouped vertical bar chart ----------
function groupedBars({ id, title, sub, groups, unit = '', yMax, fmt = v => num(v), standalone, tipFn, labelAll = true }) {
  const D0 = dy(), h = 400 - D0, L = 64, R = 24, T = 96 - D0, Bm = 64, pw = W - L - R, ph = h - T - Bm;
  const ticks = niceTicks(yMax || Math.max(...groups.flatMap(g => [g.a, g.c])) * 1.15);
  const top = ticks[ticks.length - 1], y = v => T + ph - (v / top) * ph;
  let s = head(id, title, sub, h, standalone);
  ticks.forEach(t => { s += `<line class="grid" x1="${L}" x2="${W - R}" y1="${y(t)}" y2="${y(t)}"/><text class="t2" x="${L - 8}" y="${y(t) + 4}" text-anchor="end">${num(t)}</text>`; });
  s += `<line class="axis" x1="${L}" x2="${W - R}" y1="${y(0)}" y2="${y(0)}"/>`;
  const gw = pw / groups.length, bw = Math.min(24, gw / 4);
  groups.forEach((g, i) => {
    const cx = L + gw * (i + .5), xa = cx - bw - 1, xc = cx + 1;
    const ta = tipFn ? tipFn(g, 'a') : `${g.label}: ${LBL.before} ${fmt(g.a)}${unit}`;
    const tc = tipFn ? tipFn(g, 'c') : `${g.label}: ${LBL.after} ${fmt(g.c)}${unit}`;
    s += bar(xa, y(g.a), bw, y(0) - y(g.a), 'fb', ta) + bar(xc, y(g.c), bw, y(0) - y(g.c), 'fa', tc);
    if (labelAll) s += `<text class="t1" x="${xa + bw / 2}" y="${y(g.a) - 6}" text-anchor="middle" font-weight="600">${fmt(g.a)}</text><text class="t1" x="${xc + bw / 2}" y="${y(g.c) - 6}" text-anchor="middle" font-weight="600">${fmt(g.c)}</text>`;
    const lines = String(g.label).split('\n');
    lines.forEach((ln, k) => { s += `<text class="t2" x="${cx}" y="${y(0) + 20 + k * 15}" text-anchor="middle">${esc(ln)}</text>`; });
  });
  if (unit) s += `<text class="t2" x="${L}" y="${T - 12}" font-size="11">${esc(unit)}</text>`;
  return s + '</svg>';
}

// ---------- two-series line chart ----------
function lines({ id, title, sub, sa, sc, yMax, yUnit, xLabel, standalone, fmt = v => num(v) }) {
  const D0 = dy(), h = 380 - D0, L = 64, R = 70, T = 96 - D0, Bm = 56, pw = W - L - R, ph = h - T - Bm;
  const n = Math.max(sa.length, sc.length);
  const ticks = niceTicks(yMax), top = ticks[ticks.length - 1];
  const x = i => L + (n === 1 ? 0 : (i / (n - 1)) * pw), y = v => T + ph - (v / top) * ph;
  let s = head(id, title, sub, h, standalone);
  ticks.forEach(t => { s += `<line class="grid" x1="${L}" x2="${W - R}" y1="${y(t)}" y2="${y(t)}"/><text class="t2" x="${L - 8}" y="${y(t) + 4}" text-anchor="end">${num(t)}</text>`; });
  s += `<line class="axis" x1="${L}" x2="${W - R}" y1="${y(0)}" y2="${y(0)}"/>`;
  const step = n > 20 ? 5 : 2;
  for (let i = 0; i < n; i += step) s += `<text class="t2" x="${x(i)}" y="${y(0) + 18}" text-anchor="middle">${i}</text>`;
  s += `<text class="t2" x="${L + pw / 2}" y="${y(0) + 38}" text-anchor="middle">${esc(xLabel)}</text><text class="t2" x="${L}" y="${T - 12}" font-size="11">${esc(yUnit)}</text>`;
  const path = (arr) => arr.map((v, i) => `${i ? 'L' : 'M'}${x(i).toFixed(1)},${y(v).toFixed(1)}`).join('');
  s += `<path class="line sb" d="${path(sa)}"/><path class="line sa" d="${path(sc)}"/>`;
  const end = (arr, cls, dy) => { const i = arr.length - 1; return `<circle class="${cls} ring" cx="${x(i)}" cy="${y(arr[i])}" r="4.5"/><text class="t1" x="${x(i) + 10}" y="${y(arr[i]) + 4 + dy}" font-weight="600">${fmt(arr[i])}</text>`; };
  s += end(sa, 'fb', 0) + end(sc, 'fa', 0);
  for (let i = 0; i < n; i++) {
    const tip = `นาทีที่ ${i}` + (sa[i] != null ? ` · ก่อน ${fmt(sa[i])}` : '') + (sc[i] != null ? ` · หลัง ${fmt(sc[i])}` : '') + ` ${yUnit}`;
    s += `<rect class="hit" x="${x(i) - pw / n / 2}" y="${T}" width="${pw / n}" height="${ph}" data-tip="${esc(tip)}"/>`;
  }
  return s + '</svg>';
}

// ---------- histogram (frame share per frame-time bin) ----------
function hist({ id, title, sub, standalone }) {
  const D0 = dy(), h = 400 - D0, L = 64, R = 24, T = 96 - D0, Bm = 70, pw = W - L - R, ph = h - T - Bm;
  const labs = A.histLabels, a = A.histShare, c = C.histShare;
  const ticks = niceTicks(Math.max(...a, ...c) * 1.1), top = ticks[ticks.length - 1], y = v => T + ph - (v / top) * ph;
  let s = head(id, title, sub, h, standalone);
  ticks.forEach(t => { s += `<line class="grid" x1="${L}" x2="${W - R}" y1="${y(t)}" y2="${y(t)}"/><text class="t2" x="${L - 8}" y="${y(t) + 4}" text-anchor="end">${num(t)}%</text>`; });
  s += `<line class="axis" x1="${L}" x2="${W - R}" y1="${y(0)}" y2="${y(0)}"/>`;
  const gw = pw / labs.length, bw = Math.min(14, gw / 2.4);
  labs.forEach((lb, i) => {
    const cx = L + gw * (i + .5);
    s += bar(cx - bw - 1, y(a[i]), bw, Math.max(0, y(0) - y(a[i])), 'fb', `${lb} ms · ก่อน ${num(a[i], 2)}% ของเฟรม`) + bar(cx + 1, y(c[i]), bw, Math.max(0, y(0) - y(c[i])), 'fa', `${lb} ms · หลัง ${num(c[i], 2)}% ของเฟรม`);
    s += `<text class="t2" x="${cx}" y="${y(0) + 18}" text-anchor="middle" font-size="11">${lb}</text>`;
  });
  s += `<text class="t2" x="${L + pw / 2}" y="${y(0) + 40}" text-anchor="middle">frame time (ms) — ยิ่งไปทางซ้ายยิ่งลื่น</text><text class="t2" x="${L}" y="${T - 12}" font-size="11">สัดส่วนเฟรม (%)</text>`;
  return s + '</svg>';
}

// ---------- 3 stacked small multiples for the 30-minute CPU log ----------
function cpuPanels({ id, title, sub, standalone }) {
  const D0 = dy(), m = D.hwC_perMinute, n = m.length, L = 64, R = 150, pw = W - L - R, ph = 96, gap = 52, T0 = 100 - D0;
  const h = T0 + 3 * (ph + gap) + 10;
  const panels = [
    { name: 'อุณหภูมิ CPU Package (°C)', a: m.map(r => r.cpuTempAvg), b: m.map(r => r.cpuTempMax), max: 100, ref: [85, 'แนะนำไม่เกิน 85 °C'], names: ['เฉลี่ย', 'สูงสุด'], fmt: v => num(v, 0) },
    { name: 'ไฟ CPU Package (W)', a: m.map(r => r.cpuW), max: 160, ref: [63, 'ก่อนปรับ ~63 W'], names: ['เฉลี่ย'], fmt: v => num(v, 0), ref2: [125, 'PL1 = 125 W'] },
    { name: 'ความเร็ว P-core (GHz)', a: m.map(r => r.pClkMHz / 1000), max: 5, ref: [3.53, 'ก่อนปรับ ~3.5 GHz'], names: ['เฉลี่ย'], fmt: v => num(v, 2) },
  ];
  let s = open(id, title, sub, h, standalone);
  panels.forEach((p, k) => {
    const T = T0 + k * (ph + gap), ticks = niceTicks(p.max, 4).filter(t => t <= p.max * 1.001), top = ticks[ticks.length - 1];
    const x = i => L + (n === 1 ? 0 : (i / (n - 1)) * pw), y = v => T + ph - (Math.min(v, top) / top) * ph;
    s += `<text class="t1" x="${L}" y="${T - 12}" font-weight="600">${esc(p.name)}</text>`;
    ticks.forEach(t => { s += `<line class="grid" x1="${L}" x2="${L + pw}" y1="${y(t)}" y2="${y(t)}"/><text class="t2" x="${L - 8}" y="${y(t) + 4}" text-anchor="end">${num(t, p.max < 10 ? 1 : 0)}</text>`; });
    s += `<line class="axis" x1="${L}" x2="${L + pw}" y1="${y(0)}" y2="${y(0)}"/>`;
    [p.ref, p.ref2].filter(Boolean).forEach(rf => { s += `<line class="ref" x1="${L}" x2="${L + pw}" y1="${y(rf[0])}" y2="${y(rf[0])}"/><text class="t2" x="${L + pw + 8}" y="${y(rf[0]) + 4}" font-size="11">${esc(rf[1])}</text>`; });
    if (p.b) s += `<path class="line sa" style="opacity:.45" d="${p.b.map((v, i) => `${i ? 'L' : 'M'}${x(i).toFixed(1)},${y(v).toFixed(1)}`).join('')}"/>`;
    s += `<path class="line sa" d="${p.a.map((v, i) => `${i ? 'L' : 'M'}${x(i).toFixed(1)},${y(v).toFixed(1)}`).join('')}"/>`;
    const li = n - 1; s += `<circle class="fa ring" cx="${x(li)}" cy="${y(p.a[li])}" r="4.5"/>`;
    const ldy = k === 2 ? -10 : 22;
    if (p.b) s += `<text class="t2" x="${L + pw + 8}" y="${y(p.a[li]) + ldy}" font-size="11">เฉลี่ย ${p.fmt(p.a[li])} · สูงสุด ${p.fmt(p.b[li])}</text>`;
    else s += `<text class="t2" x="${L + pw + 8}" y="${y(p.a[li]) + ldy}" font-size="11">เฉลี่ย ${p.fmt(p.a[li])}</text>`;
    if (k === 2) { for (let i = 0; i < n; i += 5) s += `<text class="t2" x="${x(i)}" y="${y(0) + 18}" text-anchor="middle">${i}</text>`; s += `<text class="t2" x="${L + pw / 2}" y="${y(0) + 38}" text-anchor="middle">นาทีที่เล่น</text>`; }
    for (let i = 0; i < n; i++) s += `<rect class="hit" x="${x(i) - pw / n / 2}" y="${T}" width="${pw / n}" height="${ph}" data-tip="${esc(`นาทีที่ ${i} · ${p.name.split(' (')[0]} เฉลี่ย ${p.fmt(p.a[i])}` + (p.b ? ` · สูงสุด ${p.fmt(p.b[i])}` : ''))}"/>`;
  });
  return s + '</svg>';
}

// ---------- single-series bars (VRAM) ----------
function vramChart({ id, title, sub, standalone }) {
  const items = [['ตอนเริ่ม\n(ตั้งค่าเดิม)', 7048 / 1024, 'เช็คครั้งแรก ตอนเกมเปิด (7,048 MiB)'], ['หลังลดกราฟิก\n+ ReShade เบา (28 นาที)', D.systemA_stats.vramMB.avg / 1024, `เฉลี่ย ${num(D.systemA_stats.vramMB.avg / 1024, 2)} GB สูงสุด ${num(D.systemA_stats.vramMB.max / 1024, 2)} GB`], ['หลังอัป BIOS\n(3 นาที)', D.systemB_stats.vramMB.avg / 1024, `เฉลี่ย ${num(D.systemB_stats.vramMB.avg / 1024, 2)} GB`]];
  const D0 = dy(), h = 380 - D0, L = 64, R = 150, T = 100 - D0, Bm = 70, pw = W - L - R, ph = h - T - Bm, top = 8, y = v => T + ph - (v / top) * ph;
  let s = open(id, title, sub, h, standalone);
  [0, 2, 4, 6, 8].forEach(t => { s += `<line class="grid" x1="${L}" x2="${L + pw}" y1="${y(t)}" y2="${y(t)}"/><text class="t2" x="${L - 8}" y="${y(t) + 4}" text-anchor="end">${t}</text>`; });
  s += `<line class="axis" x1="${L}" x2="${L + pw}" y1="${y(0)}" y2="${y(0)}"/><line class="ref" x1="${L}" x2="${L + pw}" y1="${y(7.96)}" y2="${y(7.96)}"/><text class="t2" x="${L + pw + 8}" y="${y(7.96) + 4}" font-size="11">VRAM ทั้งหมด 7.96 GB</text><text class="t2" x="${L}" y="${T - 12}" font-size="11">GB ที่ใช้ทั้งการ์ด</text>`;
  const gw = pw / items.length;
  items.forEach((it, i) => {
    const cx = L + gw * (i + .5), bw = 24;
    s += bar(cx - bw / 2, y(it[1]), bw, y(0) - y(it[1]), 'fa', `${it[0].replace('\n', ' ')} · ${it[2]}`) + `<text class="t1" x="${cx}" y="${y(it[1]) - 6}" text-anchor="middle" font-weight="600">${num(it[1], 2)}</text>`;
    it[0].split('\n').forEach((ln, k) => { s += `<text class="t2" x="${cx}" y="${y(0) + 20 + k * 15}" text-anchor="middle">${esc(ln)}</text>`; });
  });
  return s + '</svg>';
}

// ---------- chart definitions ----------
const perMin = r => r.minutes.map(m => m);
const A_fps = A.minutes.map(m => m.fps), C_fps = C.minutes.map(m => m.fps);
const A_low = A.minutes.map(m => m.low1), C_low = C.minutes.map(m => m.low1);
const hitchRate = (r, k) => +(r[k] / r.durationMin).toFixed(2);
const CHARTS = [
  { id: 'fps-summary', title: 'FPS เฉลี่ย / 1% low / 0.1% low', caption: 'สูงกว่าดีกว่า. 1% low คือ FPS ของ 1% เฟรมที่แย่ที่สุด ใช้บอกว่าภาพ "สะดุด" แค่ไหน',
    svg: s => groupedBars({ id: 'fps-summary', standalone: s, title: 'FPS เฉลี่ย / 1% low / 0.1% low', sub: 'สูงกว่าดีกว่า · วัดด้วย PresentMon ทุกเฟรม (ก่อน 28 นาที, หลัง 30 นาที)', unit: 'FPS', yMax: 200,
      groups: [{ label: 'FPS เฉลี่ย', a: A.avgFps, c: C.avgFps }, { label: '1% low', a: A.low1, c: C.low1 }, { label: '0.1% low', a: A.low01, c: C.low01 }], fmt: v => num(v, 0) }),
    table: { head: ['ค่า', 'ก่อน', 'หลัง'], rows: [['FPS เฉลี่ย', A.avgFps, C.avgFps], ['1% low', A.low1, C.low1], ['0.1% low', A.low01, C.low01]] } },
  { id: 'fps-timeline', title: 'FPS เฉลี่ยรายนาที', caption: 'แต่ละจุดคือ FPS เฉลี่ยใน 1 นาที. หลังปรับ นาทีแรก ๆ ต่ำเพราะกำลังโหลด asset หลังลบ cache',
    svg: s => lines({ id: 'fps-timeline', standalone: s, title: 'FPS เฉลี่ยรายนาที', sub: 'คนละโซนและคนละช่วงเวลา จึงดูแนวโน้มได้ แต่ไม่ใช่การทดสอบเส้นทางเดียวกัน', sa: A_fps, sc: C_fps, yMax: 250, yUnit: 'FPS', xLabel: 'นาทีที่เล่น', fmt: v => num(v, 0) }),
    table: { head: ['นาที', 'ก่อน (FPS)', 'หลัง (FPS)'], rows: Array.from({ length: Math.max(A_fps.length, C_fps.length) }, (_, i) => [i, A_fps[i] ?? '', C_fps[i] ?? '']) } },
  { id: 'low-timeline', title: '1% low รายนาที', caption: 'เส้นนี้บอกความสะดุด. ยิ่งสูงและนิ่งยิ่งดี',
    svg: s => lines({ id: 'low-timeline', standalone: s, title: '1% low รายนาที', sub: 'FPS ของ 1% เฟรมที่ช้าที่สุดในแต่ละนาที', sa: A_low, sc: C_low, yMax: 140, yUnit: 'FPS', xLabel: 'นาทีที่เล่น', fmt: v => num(v, 0) }),
    table: { head: ['นาที', 'ก่อน (1% low)', 'หลัง (1% low)'], rows: Array.from({ length: Math.max(A_low.length, C_low.length) }, (_, i) => [i, A_low[i] ?? '', C_low[i] ?? '']) } },
  { id: 'frametime', title: 'Frame time ที่เปอร์เซ็นไทล์ต่าง ๆ', caption: 'ต่ำกว่าดีกว่า. p50 คือเฟรมทั่วไป, p99 คือเฟรมที่ช้าเกือบสุด 1%',
    svg: s => groupedBars({ id: 'frametime', standalone: s, title: 'Frame time (ms) ที่เปอร์เซ็นไทล์ต่าง ๆ', sub: 'ต่ำกว่าดีกว่า · 16.7 ms = 60 FPS, 8.3 ms = 120 FPS, 5.0 ms = 200 FPS', unit: 'ms', yMax: 40,
      groups: [{ label: 'p50', a: A.p50, c: C.p50 }, { label: 'p90', a: A.p90, c: C.p90 }, { label: 'p99', a: A.p99, c: C.p99 }, { label: 'p99.9', a: A.p999, c: C.p999 }], fmt: v => num(v, 1) }),
    table: { head: ['เปอร์เซ็นไทล์', 'ก่อน (ms)', 'หลัง (ms)'], rows: [['p50', A.p50, C.p50], ['p90', A.p90, C.p90], ['p99', A.p99, C.p99], ['p99.9', A.p999, C.p999], ['เฟรมช้าสุด', A.maxMs, C.maxMs]] } },
  { id: 'histogram', title: 'การกระจายของ frame time', caption: 'เฟรมของ "หลัง" กองอยู่ฝั่งซ้าย (เร็ว) มากกว่า',
    svg: s => hist({ id: 'histogram', standalone: s, title: 'การกระจายของ frame time', sub: 'สัดส่วนเฟรมในแต่ละช่วง ms · ซ้ายคือเร็ว ขวาคือสะดุด' }),
    table: { head: ['ช่วง (ms)', 'ก่อน (% เฟรม)', 'หลัง (% เฟรม)'], rows: A.histLabels.map((l, i) => [l, A.histShare[i], C.histShare[i]]) } },
  { id: 'hitches', title: 'เฟรมสะดุดต่อนาที', caption: 'จำนวนเฟรมที่ช้ากว่าเกณฑ์ ต่อนาทีที่เล่น (ต่ำกว่าดีกว่า)',
    svg: s => groupedBars({ id: 'hitches', standalone: s, title: 'เฟรมสะดุดต่อนาที', sub: 'ต่ำกว่าดีกว่า · นับเฟรมที่ช้ากว่าเกณฑ์ แล้วหารด้วยจำนวนนาทีที่เล่น', unit: 'เฟรม/นาที', yMax: 9,
      groups: [{ label: 'ช้ากว่า 33 ms\n(กระตุกพอรู้สึก)', a: hitchRate(A, 'over33'), c: hitchRate(C, 'over33') }, { label: 'ช้ากว่า 50 ms', a: hitchRate(A, 'over50'), c: hitchRate(C, 'over50') }, { label: 'ช้ากว่า 100 ms\n(ค้างชัด)', a: hitchRate(A, 'over100'), c: hitchRate(C, 'over100') }], fmt: v => num(v, 2) }),
    table: { head: ['เกณฑ์', 'ก่อน (จำนวนเฟรม)', 'หลัง (จำนวนเฟรม)', 'ก่อน (ต่อนาที)', 'หลัง (ต่อนาที)'], rows: [['> 33 ms', A.over33, C.over33, hitchRate(A, 'over33'), hitchRate(C, 'over33')], ['> 50 ms', A.over50, C.over50, hitchRate(A, 'over50'), hitchRate(C, 'over50')], ['> 100 ms', A.over100, C.over100, hitchRate(A, 'over100'), hitchRate(C, 'over100')], ['> 250 ms', A.over250, C.over250, hitchRate(A, 'over250'), hitchRate(C, 'over250')]] } },
  { id: 'bottleneck', title: 'CPU หรือ GPU เป็นคอขวด', caption: 'เวลาที่ CPU/GPU ใช้ต่อเฟรม. CPU ใช้เวลาเกือบเท่าทั้งเฟรม ส่วน GPU ทำงานจริงแค่ส่วนเดียว = เกมถูกจำกัดที่ CPU',
    svg: s => groupedBars({ id: 'bottleneck', standalone: s, title: 'เวลาต่อเฟรมของ CPU และ GPU (ms)', sub: 'ต่ำกว่าดีกว่า · GPU ว่างรอ CPU อยู่ ทั้งก่อนและหลัง', unit: 'ms ต่อเฟรม', yMax: 12,
      groups: [{ label: 'CPU ทำงาน', a: A.cpuBusyMs, c: C.cpuBusyMs }, { label: 'GPU ทำงานจริง', a: A.gpuBusyMs, c: C.gpuBusyMs }, { label: 'GPU ทั้งเฟรม\n(รวมรอ)', a: A.gpuTimeMs, c: C.gpuTimeMs }], fmt: v => num(v, 1) }),
    table: { head: ['ค่า', 'ก่อน (ms)', 'หลัง (ms)'], rows: [['CPU ทำงาน/เฟรม', A.cpuBusyMs, C.cpuBusyMs], ['GPU ทำงานจริง/เฟรม', A.gpuBusyMs, C.gpuBusyMs], ['GPU ทั้งเฟรม (รวมรอ)', A.gpuTimeMs, C.gpuTimeMs]] } },
  { id: 'cpu-30min', title: 'CPU ตลอด 30 นาทีหลังปรับ', caption: 'อุณหภูมินิ่ง ไฟและความเร็วคงที่ตลอด ไม่มีอาการ thermal throttle. เส้นประคือค่าอ้างอิง',
    svg: s => cpuPanels({ id: 'cpu-30min', standalone: s, title: 'CPU ตลอด 30 นาที (หลังตั้ง PL1 = 125 W)', sub: 'HWiNFO ทุก ~0.9 วินาที สรุปเป็นรายนาที · เส้นประ = ค่าอ้างอิง' }),
    table: { head: ['นาที', 'CPU เฉลี่ย °C', 'CPU สูงสุด °C', 'ไฟ W', 'P-core MHz', 'MOS °C', 'GPU °C'], rows: D.hwC_perMinute.map(r => [r.minute, r.cpuTempAvg, r.cpuTempMax, r.cpuW, r.pClkMHz, r.mosC, r.gpuC]) } },
  { id: 'vram', title: 'VRAM ที่ใช้', caption: 'ตัวเลขเป็นของทั้งการ์ด (รวมโปรแกรมอื่น). ตอนเริ่ม VRAM เกือบเต็ม เสี่ยงล้นไป RAM',
    svg: s => vramChart({ id: 'vram', standalone: s, title: 'VRAM ที่ใช้ทั้งการ์ด (GB)', sub: 'การ์ด 8 GB · ต่ำกว่าเส้นประ = ยังไม่เต็ม' }),
    table: { head: ['ช่วง', 'VRAM (GB)'], rows: [['ตอนเริ่ม (ตั้งค่าเดิม)', +(7048 / 1024).toFixed(2)], ['หลังลดกราฟิก + ReShade เบา (เฉลี่ย 28 นาที)', +(D.systemA_stats.vramMB.avg / 1024).toFixed(2)], ['หลังอัป BIOS (เฉลี่ย 3 นาที)', +(D.systemB_stats.vramMB.avg / 1024).toFixed(2)]] } },
];

// ---------- write static SVGs ----------
const outDir = path.join(ROOT, 'docs', 'charts');
fs.mkdirSync(outDir, { recursive: true });
CHARTS.forEach(c => fs.writeFileSync(path.join(outDir, c.id + '.svg'), c.svg(true)));

// ---------- interactive page (Tailwind) ----------
BARE = true;
require('./build-page.js')({ D, A, B, C, CHARTS, esc, num });
