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
text{font-family:"Segoe UI","Leelawadee UI","Noto Sans Thai","Sarabun",system-ui,-apple-system,sans-serif}`;

const W = 860;
const esc = s => String(s).replace(/&/g, '&amp;').replace(/</g, '&lt;').replace(/>/g, '&gt;').replace(/"/g, '&quot;');
const num = (x, d = 1) => Number(x).toLocaleString('en-US', { maximumFractionDigits: d, minimumFractionDigits: 0 });
const LBL = { before: 'ก่อน (PL1 65 W)', after: 'หลัง (PL1 125 W)' };

function open(id, title, sub, h, standalone) {
  return `<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 ${W} ${h}" width="${W}" height="${h}" role="img" aria-labelledby="${id}-t ${id}-d" font-size="12">
<title id="${id}-t">${esc(title)}</title><desc id="${id}-d">${esc(sub)}</desc>
${standalone ? `<style>${THEME}${MARKS}</style>` : ''}<rect class="bg" width="${W}" height="${h}" rx="8"/>
<text class="t1" x="24" y="30" font-size="16" font-weight="600">${esc(title)}</text>
<text class="t2" x="24" y="50" font-size="12">${esc(sub)}</text>`;
}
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
  const h = 400, L = 64, R = 24, T = 96, Bm = 64, pw = W - L - R, ph = h - T - Bm;
  const ticks = niceTicks(yMax || Math.max(...groups.flatMap(g => [g.a, g.c])) * 1.15);
  const top = ticks[ticks.length - 1], y = v => T + ph - (v / top) * ph;
  let s = open(id, title, sub, h, standalone) + legend(W - 24 - 270, 62);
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
  const h = 380, L = 64, R = 70, T = 96, Bm = 56, pw = W - L - R, ph = h - T - Bm;
  const n = Math.max(sa.length, sc.length);
  const ticks = niceTicks(yMax), top = ticks[ticks.length - 1];
  const x = i => L + (n === 1 ? 0 : (i / (n - 1)) * pw), y = v => T + ph - (v / top) * ph;
  let s = open(id, title, sub, h, standalone) + legend(W - 24 - 270, 62);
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
  const h = 400, L = 64, R = 24, T = 96, Bm = 70, pw = W - L - R, ph = h - T - Bm;
  const labs = A.histLabels, a = A.histShare, c = C.histShare;
  const ticks = niceTicks(Math.max(...a, ...c) * 1.1), top = ticks[ticks.length - 1], y = v => T + ph - (v / top) * ph;
  let s = open(id, title, sub, h, standalone) + legend(W - 24 - 270, 62);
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
  const m = D.hwC_perMinute, n = m.length, L = 64, R = 150, pw = W - L - R, ph = 96, gap = 52, T0 = 100;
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
  const h = 380, L = 64, R = 150, T = 100, Bm = 70, pw = W - L - R, ph = h - T - Bm, top = 8, y = v => T + ph - (v / top) * ph;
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

// ---------- interactive page ----------
const tbl = t => `<table><thead><tr>${t.head.map(h => `<th>${esc(h)}</th>`).join('')}</tr></thead><tbody>${t.rows.map(r => `<tr>${r.map(v => `<td>${esc(v)}</td>`).join('')}</tr>`).join('')}</tbody></table>`;
const tile = (label, before, after, unit, better) => `<div class="tile"><div class="tl">${esc(label)}</div><div class="tv"><span class="b">${before}</span><span class="arrow" aria-hidden="true">→</span><span class="a">${after}</span> <small>${esc(unit)}</small></div><div class="tn">${esc(better)}</div></div>`;
const pct = (a, c) => `${c > a ? '+' : ''}${num(((c - a) / a) * 100, 0)}%`;
const page = `<!doctype html>
<html lang="th"><head><meta charset="utf-8"><meta name="viewport" content="width=device-width,initial-scale=1">
<title>FiveM Performance Guide — benchmark ก่อน/หลังปรับเครื่อง</title>
<meta name="description" content="วัดผลจริงด้วย PresentMon + HWiNFO: i7-14700F + RTX 5060 บนเซิร์ฟ FiveM ขนาดใหญ่ ปรับ BIOS power limit, XMP และ P-core lock">
<style>${THEME}${MARKS}
:root{color-scheme:light dark}
:root[data-theme="light"]{color-scheme:light}:root[data-theme="dark"]{color-scheme:dark}
*{box-sizing:border-box}body{margin:0;background:var(--surface);color:var(--t1);font:15px/1.65 "Segoe UI","Leelawadee UI","Noto Sans Thai","Sarabun",system-ui,sans-serif}
main{max-width:920px;margin:0 auto;padding:32px 20px 80px}
header{display:flex;justify-content:space-between;gap:16px;align-items:flex-start;flex-wrap:wrap}
h1{font-size:28px;line-height:1.25;margin:0 0 8px}h2{font-size:20px;margin:48px 0 6px}h3{font-size:16px;margin:0 0 4px}
p{margin:.4em 0}.muted{color:var(--t2)}
button{font:inherit;color:var(--t1);background:transparent;border:1px solid var(--axis);border-radius:8px;padding:6px 12px;cursor:pointer}button:hover{border-color:var(--t2)}
.tiles{display:grid;grid-template-columns:repeat(auto-fit,minmax(200px,1fr));gap:12px;margin:24px 0}
.tile{border:1px solid var(--grid);border-radius:12px;padding:14px 16px}.tl{color:var(--t2);font-size:13px}.tv{font-size:26px;font-weight:650;margin:2px 0}
.tv .b{color:var(--t2);font-weight:500}.tv .a{color:var(--t1)}.tv small{font-size:13px;font-weight:400;color:var(--t2)}.arrow{margin:0 8px;color:var(--t2);font-weight:400}.tn{font-size:12px;color:var(--t2)}
figure{margin:20px 0}figure svg{width:100%;height:auto;display:block;border:1px solid var(--grid);border-radius:8px}
figcaption{color:var(--t2);font-size:13px;margin-top:6px}
details{margin:8px 0}summary{cursor:pointer;color:var(--t2);font-size:13px}
table{border-collapse:collapse;width:100%;font-size:13px;margin:8px 0 4px}th,td{text-align:left;padding:5px 10px;border-bottom:1px solid var(--grid)}th{color:var(--t2);font-weight:600}td:not(:first-child),th:not(:first-child){text-align:right;font-variant-numeric:tabular-nums}
.note{border-left:3px solid var(--before);padding:8px 14px;margin:16px 0;background:color-mix(in srgb,var(--before) 8%,transparent);border-radius:0 8px 8px 0}
code{background:color-mix(in srgb,var(--t2) 14%,transparent);padding:1px 5px;border-radius:4px;font-size:.92em}
#tip{position:fixed;pointer-events:none;background:var(--t1);color:var(--surface);padding:6px 10px;border-radius:6px;font-size:12px;max-width:320px;display:none;z-index:9}
a{color:var(--after)}
.legend-dot{display:inline-block;width:11px;height:11px;border-radius:3px;margin-right:6px;vertical-align:-1px}.legend-dot.fb{background:var(--before)}.legend-dot.fa{background:var(--after)}
</style></head><body><main>
<header><div><h1>FiveM Performance Guide<br><span class="muted" style="font-size:18px;font-weight:500">วัดผลก่อน/หลังปรับเครื่อง — i7-14700F + RTX 5060</span></h1>
<p class="muted">วัดจริงบนเซิร์ฟ FiveM RP ขนาดใหญ่ (~1,800 คน) ด้วย PresentMon + HWiNFO · 11–12 ธ.ค. 2026</p></div>
<button id="theme" type="button" aria-label="สลับธีม">ธีม: อัตโนมัติ</button></header>

<div class="tiles">
${tile('FPS เฉลี่ย', num(A.avgFps, 0), num(C.avgFps, 0), 'FPS', pct(A.avgFps, C.avgFps) + ' · สูงกว่าดี')}
${tile('1% low', num(A.low1, 0), num(C.low1, 0), 'FPS', pct(A.low1, C.low1) + ' · สูงกว่าดี')}
${tile('Frame time p99', num(A.p99, 1), num(C.p99, 1), 'ms', pct(A.p99, C.p99) + ' · ต่ำกว่าดี')}
${tile('ไฟ CPU', '63', num(D.hwC_stats.cpuPkgW.avg, 0), 'W', 'ติดเพดาน 65 W → PL1 125 W')}
${tile('ความเร็ว P-core', '3.5', num(D.hwC_stats.pClkMax.avg / 1000, 1), 'GHz', 'CPU ไม่ถูกกดความเร็วแล้ว')}
${tile('อุณหภูมิ CPU', '—', num(D.hwC_stats.cpuPkgC.avg, 0), '°C เฉลี่ย', 'สูงสุด ' + num(D.hwC_stats.cpuPkgC.max, 0) + ' °C · นิ่งตลอด 30 นาที')}
</div>

<div class="note"><strong>อ่านก่อน:</strong> "ก่อน" และ "หลัง" วัดคนละโซนและคนละช่วงเวลา (ไม่ใช่เส้นทางเดียวกัน) จึงดูทิศทางได้ชัด แต่อย่ายึดตัวเลขเป๊ะ ๆ เช่น 96 → 180 FPS ผลบนเครื่องคุณจะต่างตามเซิร์ฟ CPU และโซน ดูรายละเอียดวิธีวัดและข้อจำกัดใน <a href="../BENCHMARK.md">BENCHMARK.md</a></div>

<p><span class="legend-dot fb"></span>ก่อน = BIOS 1.D0 หลังติดตั้ง ReShade เบา + ล็อก P-core + ลดกราฟิก แต่ <strong>CPU ติดเพดาน PL1 65 W</strong> &nbsp; <span class="legend-dot fa"></span>หลัง = BIOS 1.J0 + XMP + <strong>PL1 125 W</strong> (ที่เหลือเหมือนเดิม)</p>

${CHARTS.map(c => `<section id="${c.id}"><h2>${esc(c.title)}</h2><figure>${c.svg(false)}<figcaption>${esc(c.caption)}</figcaption></figure><details><summary>ดูเป็นตารางข้อมูล</summary>${tbl(c.table)}</details></section>`).join('\n')}

<h2>เครื่องที่ใช้ทดสอบ</h2>
<table><tbody>
<tr><td>CPU</td><td>Intel Core i7-14700F (8P + 12E, 28 threads)</td></tr>
<tr><td>เมนบอร์ด</td><td>MSI PRO B760M-A WIFI DDR4 (MS-7D99)</td></tr>
<tr><td>BIOS</td><td>ก่อน 1.D0 → หลัง 1.J0 (7D99v1J, 2 ก.ย. 2026), microcode 0x137</td></tr>
<tr><td>แรม</td><td>2 × 16 GB Kingston DDR4-3200 CL16 (XMP Profile 1: 3200 MHz 16-20-20-39 1.35 V)</td></tr>
<tr><td>การ์ดจอ</td><td>NVIDIA GeForce RTX 5060 8 GB (Palit Dual) · ไดรเวอร์ Windows 32.0.16.1742 (30 ก.ย. 2026)</td></tr>
<tr><td>ดิสก์</td><td>GTA V: NVMe WD_BLACK SN770 500 GB · FiveM + cache: NVMe WD_BLACK SN850X 1 TB</td></tr>
<tr><td>จอ</td><td>2560×1440 @ 200 Hz · Fullscreen · VSync ปิด</td></tr>
<tr><td>ระบบปฏิบัติการ</td><td>Windows 11 Pro 26H2 (build 26300.9974) + ReviOS 11 26.10 (Playbook จาก revi.cc) — ภาระของ Windows อาจต่ำกว่าเครื่องปกติ</td></tr>
<tr><td>เกม</td><td>FiveM beta, game build 3889 (DirectX 11), เซิร์ฟ RP ขนาดใหญ่ ~1,800/2,000 คน</td></tr>
<tr><td>กราฟิกในเกม</td><td>ตั้งต่ำเกือบทั้งหมด: Texture/Shader/Shadow/Reflection/Water/Particles/Grass/Post FX = Normal, Soft Shadows Sharp, AO/Tessellation/DoF/Motion Blur ปิด, FXAA เปิด, MSAA ปิด, AF x16, Population Density ต่ำ</td></tr>
<tr><td>เครื่องมือวัด</td><td>PresentMon 2.6.1 (Intel), HWiNFO 8.60, nvidia-smi, Windows performance counters</td></tr>
</tbody></table>

<h2>ปรับอะไรไปบ้าง</h2>
<table><thead><tr><th>อย่างที่ปรับ</th><th>ก่อน</th><th>หลัง</th></tr></thead><tbody>
<tr><td>BIOS</td><td>1.D0 (ก.ย. 2024)</td><td>1.J0 (ก.ย. 2026)</td></tr>
<tr><td>XMP</td><td>Profile 1 (หลุดตอนอัป ต้องเปิดใหม่)</td><td>Profile 1</td></tr>
<tr><td><strong>Long Duration Power Limit (PL1)</strong></td><td>65 W (Auto)</td><td><strong>125 W</strong></td></tr>
<tr><td>Texture Quality</td><td>High</td><td>Normal</td></tr>
<tr><td>ReShade</td><td>มี RadiantGI (GI หนัก)</td><td>เอา RadiantGI ออก + Performance Mode</td></tr>
<tr><td>Affinity ของเกม</td><td>ทุกคอร์</td><td>เฉพาะ P-core (thread 0–15)</td></tr>
<tr><td>จอเสมือน (spacedesk ฯลฯ)</td><td>เปิดอยู่</td><td>ปิด</td></tr>
</tbody></table>
<p class="muted" style="margin-top:32px">ข้อมูลดิบแบบสรุป: <code>data/benchmark.json</code> และไฟล์ CSV ใน <code>data/</code> · สร้างหน้านี้ใหม่ด้วย <code>node tools/build-charts.js</code></p>
</main>
<div id="tip" role="tooltip"></div>
<script>
(function(){
  var tip=document.getElementById('tip');
  document.addEventListener('pointermove',function(e){
    var t=e.target.closest&&e.target.closest('[data-tip]');
    if(!t){tip.style.display='none';return;}
    tip.textContent=t.getAttribute('data-tip');tip.style.display='block';
    var x=e.clientX+14,y=e.clientY+14;if(x+tip.offsetWidth>innerWidth-8)x=e.clientX-tip.offsetWidth-14;if(y+tip.offsetHeight>innerHeight-8)y=e.clientY-tip.offsetHeight-14;
    tip.style.left=x+'px';tip.style.top=y+'px';
  });
  var btn=document.getElementById('theme'),modes=['auto','light','dark'],names={auto:'อัตโนมัติ',light:'สว่าง',dark:'มืด'};
  var cur=localStorage.getItem('theme')||'auto';
  function apply(){if(cur==='auto')document.documentElement.removeAttribute('data-theme');else document.documentElement.setAttribute('data-theme',cur);btn.textContent='ธีม: '+names[cur];}
  btn.addEventListener('click',function(){cur=modes[(modes.indexOf(cur)+1)%3];localStorage.setItem('theme',cur);apply();});
  apply();
})();
</script></body></html>`;
fs.writeFileSync(path.join(ROOT, 'docs', 'index.html'), page);
console.log('charts:', CHARTS.map(c => c.id).join(', '));
console.log('wrote docs/index.html');
