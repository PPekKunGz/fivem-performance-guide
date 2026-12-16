// Builds docs/index.html (Tailwind CSS page). Called by build-charts.js with the data and chart renderers.
// Styles come from tools/site.css -> docs/assets/site.css  (npm run build)
'use strict';
const fs = require('fs');
const path = require('path');

module.exports = function build({ D, A, B, C, CHARTS, esc, num }) {
  const chart = id => CHARTS.find(c => c.id === id);
  const svg = id => chart(id).svg(false);
  const pct = (a, c) => `${c > a ? '+' : '−'}${num(Math.abs(((c - a) / a) * 100), 0)}%`;
  const lowMin = (arr) => [Math.min(...arr), Math.max(...arr)].map(v => num(v, 0));
  const aLow = lowMin(A.minutes.slice(1).map(m => m.low1)), cLow = lowMin(C.minutes.slice(1).map(m => m.low1));
  const hw = D.hwC_stats;
  // docs/index.html is also served by GitHub Pages, where relative links to the markdown files break: link the repo directly
  const GH = 'https://github.com/PPekKunGz/fivem-performance-guide';
  const blob = p => `${GH}/blob/main/${p}`;

  // ---- tiny icon set (lucide paths, 16px, stroke 1.5) ----
  const ICON = {
    sun: '<circle cx="12" cy="12" r="4"/><path d="M12 2v2M12 20v2m-7.07-2.93 1.41-1.41m11.32-11.32 1.41-1.41M2 12h2m16 0h2M4.93 4.93l1.41 1.41m11.32 11.32 1.41 1.41"/>',
    moon: '<path d="M12 3a6 6 0 0 0 9 9 9 9 0 1 1-9-9Z"/>',
    menu: '<path d="M4 6h16M4 12h16M4 18h16"/>',
    x: '<path d="M18 6 6 18M6 6l12 12"/>',
    arrow: '<path d="M5 12h14m-7-7 7 7-7 7"/>',
    ext: '<path d="M15 3h6v6m0-6L10 14M18 13v6a2 2 0 0 1-2 2H5a2 2 0 0 1-2-2V8a2 2 0 0 1 2-2h6"/>',
    info: '<circle cx="12" cy="12" r="10"/><path d="M12 16v-4m0-4h.01"/>',
    alert: '<path d="m21.73 18-8-14a2 2 0 0 0-3.48 0l-8 14A2 2 0 0 0 4 21h16a2 2 0 0 0 1.73-3ZM12 9v4m0 4h.01"/>',
  };
  const icon = (n, cls = 'size-4') => `<svg class="${cls} shrink-0" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.5" stroke-linecap="round" stroke-linejoin="round" aria-hidden="true">${ICON[n]}</svg>`;

  const NAV = [['overview', 'ภาพรวม'], ['results', 'ผล FPS'], ['bottleneck', 'คอขวด'], ['cpu', 'CPU'], ['vram', 'VRAM'], ['changes', 'สิ่งที่ปรับ'], ['guide', 'ทำตามเอง'], ['specs', 'เครื่อง'], ['limits', 'ข้อจำกัด']];
  const legend = `<div class="flex flex-wrap items-center gap-x-5 gap-y-2 text-sm text-t2"><span class="inline-flex items-center gap-2"><i class="size-3 rounded-[3px] dot-before"></i>ก่อน · PL1 65 W</span><span class="inline-flex items-center gap-2"><i class="size-3 rounded-[3px] dot-after"></i>หลัง · PL1 125 W</span></div>`;
  const table = t => `<div class="overflow-x-auto"><table class="w-full min-w-[320px] text-sm"><thead><tr class="text-left text-t3">${t.head.map((h, i) => `<th class="py-2 pr-4 font-normal ${i ? 'text-right' : ''}">${esc(h)}</th>`).join('')}</tr></thead><tbody>${t.rows.map(r => `<tr class="border-t border-line">${r.map((v, i) => `<td class="py-2 pr-4 ${i ? 'text-right font-mono text-[13px]' : 'text-t2'}">${esc(v)}</td>`).join('')}</tr>`).join('')}</tbody></table></div>`;
  const data = id => `<details class="group mt-4"><summary class="inline-flex h-8 cursor-pointer list-none items-center gap-2 rounded-lg px-2 text-sm text-t3 transition-colors duration-150 hover:bg-raised hover:text-t1 [&::-webkit-details-marker]:hidden">ดูเป็นตารางข้อมูล</summary><div class="mt-2">${table(chart(id).table)}</div></details>`;
  const read = items => `<ul class="space-y-3 text-[15px] leading-7 text-t2">${items.map(i => `<li class="flex gap-3"><span class="mt-[13px] h-px w-3 shrink-0 bg-t3"></span><span>${i}</span></li>`).join('')}</ul>`;
  const h2 = (kicker, title, lead) => `<div class="mb-10 max-w-2xl"><p class="readout mb-3">${esc(kicker)}</p><h2 class="text-[28px] font-medium leading-[1.3] md:text-[32px]">${esc(title)}</h2>${lead ? `<p class="mt-3 text-[17px] leading-8 text-t2">${lead}</p>` : ''}</div>`;
  const card = (inner, cls = '') => `<div class="min-w-0 rounded-2xl border border-line bg-card p-5 md:p-6 ${cls}">${inner}</div>`;
  // lead = the one number the page is about: bigger, and the only figure drawn in the accent colour
  const tile = (label, from, to, unit, note, lead = false, wide = false) => `<div class="rounded-xl border bg-card p-4 md:p-5 ${lead ? 'col-span-2 border-accent/30 lg:col-span-1' : (wide ? 'col-span-2 border-line lg:col-span-1' : 'border-line')}"><p class="text-sm text-t3">${esc(label)}</p><p class="mt-2 flex flex-wrap items-baseline gap-x-2 gap-y-1 font-mono ${lead ? 'text-[44px]' : 'text-[24px] sm:text-[28px]'} font-medium leading-none tabular-nums"><span class="text-t3 ${lead ? 'text-[28px]' : ''}">${from}</span><span class="text-base font-normal text-t3">→</span><span class="${lead ? 'text-accent' : ''}">${to}</span><span class="text-sm font-normal text-t3">${esc(unit)}</span></p><p class="mt-3 text-[13px] text-t3">${note}</p></div>`;
  // collapsible explanation: native <details>, closed by default
  const more = (title, body) => `<details class="more"><summary><span>${esc(title)}</span></summary><div class="more-body">${body}</div></details>`;

  // ---- results tabs ----
  const TABS = [
    ['fps-summary', 'สรุป', 'FPS เฉลี่ย / 1% low / 0.1% low', [`FPS เฉลี่ย <strong class="font-medium text-t1">${num(A.avgFps, 0)} → ${num(C.avgFps, 0)}</strong> (${pct(A.avgFps, C.avgFps)})`, `1% low <strong class="font-medium text-t1">${num(A.low1, 0)} → ${num(C.low1, 0)}</strong> ภาพสะดุดน้อยลงชัดเจน`, `0.1% low ยังต่ำ (${num(C.low01, 0)}) เฟรมค้างหนักที่เหลือมาจากการโหลด asset จากเซิร์ฟ`]],
    ['fps-timeline', 'FPS รายนาที', 'FPS เฉลี่ยรายนาที', ['นาทีที่ 3–21 หลังปรับอยู่ที่ราว 190–217 FPS', 'นาทีที่ 21–30 ลดเหลือ 124–158 เพราะโซนหนักขึ้น ความเร็ว CPU ยังคงที่ ไม่ใช่ความร้อน', 'นาทีแรกของทั้งสองรอบต่ำ เพราะเกมเพิ่งโหลดฉาก']],
    ['low-timeline', '1% low', '1% low รายนาที', [`เส้นนี้บอกความสะดุดได้ดีกว่า FPS เฉลี่ย`, `ก่อนปรับส่วนใหญ่อยู่ที่ ${aLow[0]}–${aLow[1]} หลังปรับ ${cLow[0]}–${cLow[1]}`, 'นาทีที่ 9 หลังปรับสูงสุด เพราะขับในโซนโล่ง']],
    ['frametime', 'Frame time', 'Frame time ที่เปอร์เซ็นไทล์ต่าง ๆ', [`p50 <strong class="font-medium text-t1">${A.p50} → ${C.p50} ms</strong>`, `p99 <strong class="font-medium text-t1">${A.p99} → ${C.p99} ms</strong> เฟรมที่ช้าที่สุด 1% เร็วขึ้นเกือบครึ่ง`, '16.7 ms = 60 FPS · 8.3 ms = 120 FPS · 5.0 ms = 200 FPS']],
    ['histogram', 'การกระจาย', 'การกระจายของ frame time', ['เฟรมหลังปรับกองอยู่ที่ 4–7 ms ส่วนก่อนปรับอยู่ที่ 8–14 ms', 'หางขวา (เฟรมช้า) เตี้ยลงทั้งแถบ']],
    ['hitches', 'เฟรมสะดุด', 'เฟรมสะดุดต่อนาที', [`เฟรมช้ากว่า 33 ms ต่อนาที <strong class="font-medium text-t1">${(A.over33 / A.durationMin).toFixed(1)} → ${(C.over33 / C.durationMin).toFixed(1)}</strong>`, `เฟรมค้างเกิน 100 ms เท่าเดิมต่อนาที (${(A.over100 / A.durationMin).toFixed(2)} vs ${(C.over100 / C.durationMin).toFixed(2)}) ตรงกับช่วงที่ดิสก์และเน็ตพุ่ง คือเกมโหลด asset จากเซิร์ฟ แก้ฝั่งเครื่องไม่ได้`]],
  ];
  const tabButtons = TABS.map((t, i) => `<button type="button" role="tab" id="tab-${t[0]}" aria-controls="panel-${t[0]}" aria-selected="${i === 0}" tabindex="${i === 0 ? 0 : -1}" class="tab h-9 shrink-0 rounded-lg px-3 text-sm text-t2 transition-colors duration-150 hover:bg-raised hover:text-t1">${esc(t[1])}</button>`).join('');
  const tabPanels = TABS.map((t, i) => `<div role="tabpanel" id="panel-${t[0]}" aria-labelledby="tab-${t[0]}" ${i ? 'hidden' : ''} class="mt-6 grid gap-6 grid-cols-[minmax(0,1fr)] lg:grid-cols-[minmax(0,1fr)_300px]">
    ${card(`<div class="mb-4 flex flex-wrap items-center justify-between gap-3"><h3 class="text-base font-medium">${esc(t[2])}</h3>${legend}</div><div class="viz">${svg(t[0])}</div>${data(t[0])}`)}
    <div class="lg:pt-2"><p class="readout mb-4">อ่านผล</p>${read(t[3])}</div></div>`).join('');

  // ---- timeline of changes ----
  const STEPS = [
    ['ตั้งต้น', 'VRAM 7,048 / 8,151 MiB (86%), RAM ว่าง 4.3 GB ยังไม่ได้วัด FPS'],
    ['ลดกราฟิกและ ReShade', 'Texture High → Normal, เอา RadiantGI ออก, เปิด ReShade Performance Mode'],
    ['ปิดสิ่งที่แย่งทรัพยากร', 'จอเสมือน, Minecraft/Java ที่ค้าง · RAM ว่าง 1.4 → 6.2 GB'],
    ['ล็อกเกมให้ใช้ P-core', 'คอร์ตัน ≥ 90% ลดจาก 3.5% → 1.9% ของเวลา (วัดฝั่ง CPU)'],
    ['วัดรอบแรก (Run A)', `${num(A.avgFps, 0)} FPS · ไฟ CPU ติดเพดาน ~63 W · P-core ~3.5 GHz`, 'พบคอขวด: CPU โดนจำกัดไฟ'],
    ['อัป BIOS 1.D0 → 1.J0', 'XMP หลุดกลับเป็น 2400 MHz ต้องเปิดใหม่'],
    ['เปิด XMP และตั้ง PL1 65 → 125 W', 'ไฟ CPU ~124 W · P-core ~4.5 GHz', 'ตัวที่ให้ผลมากที่สุด', true],
    ['วัดหลังปรับ (Run B, C)', `${num(B.avgFps, 0)} FPS (3 นาที) · ${num(C.avgFps, 0)} FPS (30 นาที) · CPU ${num(hw.cpuPkgC.avg, 0)} °C เฉลี่ย`],
  ];
  const stepsHtml = STEPS.map((s, i) => `<li class="relative flex gap-4 pb-8 last:pb-0"><span class="absolute left-[11px] top-7 h-[calc(100%-20px)] w-px bg-line last:hidden"></span><span class="relative z-10 mt-1 flex size-6 shrink-0 items-center justify-center rounded-full border ${s[3] ? 'border-accent bg-accent text-page' : 'border-line bg-card text-t3'} font-mono text-[11px]">${i + 1}</span><div class="min-w-0"><p class="text-[15px] font-medium leading-7 ${s[3] ? 'text-t1' : ''}">${esc(s[0])}${s[2] ? ` <span class="ml-2 rounded-md bg-raised px-2 py-0.5 text-xs font-normal text-t2">${esc(s[2])}</span>` : ''}</p><p class="text-[15px] leading-7 text-t2">${esc(s[1])}</p></div></li>`).join('');

  // ---- guide cards ----
  const G = [
    ['1', 'วัดก่อนปรับ', 'PresentMon เก็บทุกเฟรม + HWiNFO เก็บไฟ/อุณหภูมิ เล่น 10–15 นาที', '1-วัดก่อนปรับ'],
    ['2', 'วินิจฉัย', 'GPU ว่างแต่ FPS ไม่ขึ้น? ไฟ CPU ติดเพดานไหม? VRAM เกือบเต็มไหม?', '2-วินิจฉัย-cpu-gpu-หรือ-vram'],
    ['3', 'แก้ VRAM', 'Texture Normal, เอา effect ReShade ที่หนักออก, ปิดโปรแกรมที่ใช้ VRAM', '3-แก้-vram-ถ้าเกือบเต็ม'],
    ['4', 'ล็อก P-core', 'จำกัด affinity ของเกมให้อยู่บน P-core (สำหรับ Intel รุ่น 12–14)', '4-ล็อกเกมให้ใช้-p-core-cpu-intel-รุ่น-12-14'],
    ['5', 'อัป BIOS และเปิด XMP', 'อัปเป็นเวอร์ชันล่าสุด (microcode ใหม่) แล้วเปิด XMP ที่หลุดกลับมา', '5-อัป-bios'],
    ['6', 'ปรับ Power Limit', 'เริ่มที่ PL1 = 125 W ขยับทีละ 15–25 W และดูอุณหภูมิทุกครั้ง', '7-ปรับ-power-limit'],
  ];
  const guideHtml = G.map(g => `<a href="${blob('docs/GUIDE.md')}#${g[3]}" class="group flex flex-col rounded-2xl border border-line bg-card p-5 transition-colors duration-150 hover:bg-raised"><span class="font-mono text-xs text-t3">ขั้นที่ ${g[0]}</span><span class="mt-2 text-base font-medium">${esc(g[1])}</span><span class="mt-2 flex-1 text-[15px] leading-7 text-t2">${esc(g[2])}</span><span class="mt-4 inline-flex items-center gap-2 text-sm text-accent">ดูวิธีทำ ${icon('arrow')}</span></a>`).join('');

  // ---- specs ----
  const SPEC = [
    ['CPU', 'Intel Core i7-14700F · 8P + 12E, 28 threads'],
    ['เมนบอร์ด', 'MSI PRO B760M-A WIFI DDR4 (MS-7D99)'],
    ['แรม', '2 × 16 GB Kingston DDR4-3200 CL16 · XMP 16-20-20-39 1.35 V'],
    ['การ์ดจอ', 'GeForce RTX 5060 8 GB (Palit Dual) · Re-Size BAR เปิด'],
    ['ไดรเวอร์การ์ดจอ', 'Windows 32.0.16.1742 (30 ก.ย. 2026) ≈ NVIDIA 617.42'],
    ['ดิสก์', 'GTA V: WD_BLACK SN770 500 GB · FiveM + cache: WD_BLACK SN850X 1 TB'],
    ['จอ', '2560×1440 @ 200 Hz · Full Screen · VSync ปิด'],
    ['ระบบปฏิบัติการ', 'Windows 11 Pro 26H2 (build 26300.9974) + ReviOS 11 26.10 (Playbook จาก revi.cc)'],
    ['เกม', 'FiveM beta · game build 3889 · DirectX 11'],
    ['เซิร์ฟ', 'RP ภาษาไทยขนาดใหญ่ ~1,800 / 2,000 คน มี MLO/รถ addon มาก'],
    ['กราฟิกในเกม', 'ต่ำเกือบทั้งหมด: ทุกคุณภาพ Normal, MSAA ปิด, FXAA เปิด, AF x16, ความหนาแน่นต่ำ'],
    ['เครื่องมือวัด', 'PresentMon 2.6.1 · HWiNFO 8.60 · nvidia-smi · Windows counters'],
  ];
  const specRow = s => `<div class="grid gap-1 border-t border-line py-3 first:border-t-0 sm:grid-cols-[168px_1fr] sm:gap-6"><dt class="text-sm text-t3">${esc(s[0])}</dt><dd class="text-[15px] leading-7">${esc(s[1])}</dd></div>`;
  const specHtml = SPEC.slice(0, 4).map(specRow).join('');
  const specMore = `<details class="more mt-3"><summary><span>ดูสเปคอีก ${SPEC.length - 4} รายการ</span></summary><div class="more-body"><dl>${SPEC.slice(4).map(specRow).join('')}</dl></div></details>`;
  const biosRows = [['เวอร์ชัน', '1.D0 (2024)', '1.J0 (2026-09-02)'], ['Microcode', '—', '0x137'], ['XMP', 'Profile 1', 'Profile 1 (ต้องเปิดใหม่หลังอัป)'], ['PL1 (Long Duration)', '65 W (Auto)', '125 W'], ['PL2 / Current Limit', '219 W / 279 A', '219 W / 279 A'], ['แรงดันไฟ', 'Auto', 'Auto (ไม่ได้แตะ)']];
  const biosHtml = `<table class="w-full text-sm"><thead><tr class="text-left text-t3"><th class="py-2 pr-4 font-normal">BIOS</th><th class="py-2 pr-4 font-normal">ก่อน</th><th class="py-2 font-normal">หลัง</th></tr></thead><tbody>${biosRows.map((r, i) => `<tr class="border-t border-line ${i === 3 ? 'font-medium' : ''}"><td class="py-2.5 pr-4 text-t2">${esc(r[0])}</td><td class="py-2.5 pr-4 font-mono text-[13px]">${esc(r[1])}</td><td class="py-2.5 font-mono text-[13px]">${esc(r[2])}</td></tr>`).join('')}</tbody></table>`;

  // ---- limits ----
  const LIM = [
    ['ไม่ใช่การทดสอบแบบควบคุม', '“ก่อน” กับ “หลัง” วัดคนละโซนและคนละช่วงเวลา จำนวนคนในเซิร์ฟต่างกัน ผลบอกทิศทางได้ชัด แต่ 96 → 180 FPS ไม่ควรยึดเป็นตัวเลขเป๊ะ'],
    ['ไม่ได้แยกผลของแต่ละอย่าง', 'อัป BIOS, เปิด XMP และตั้ง PL1 ทำพร้อมกันในรอบเดียว PL1 น่าจะเป็นตัวหลักเพราะไฟ CPU เคยติดเพดาน 65 W แต่ไม่ได้พิสูจน์แยก'],
    ['ไม่มี FPS ตั้งต้น', 'ก่อนปรับอะไรเลยมีแค่ VRAM/GPU/RAM ไม่มี FPS ไฟและความเร็ว CPU ของ Run A เป็นค่าที่เช็คจุดเดียว'],
    ['เครื่องเดียว เซิร์ฟเดียว', 'ซิงค์ระบายความร้อนเดียว Windows ที่ปรับแต่งด้วย ReviOS อาจมีภาระต่ำกว่าเครื่องปกติ ตัวเลขสัมบูรณ์บนเครื่องคุณจะต่างไป'],
    ['เฟรมค้างหนักยังอยู่', 'เฟรมเกิน 100 ms ยังมีเท่าเดิมต่อนาที ส่วนใหญ่มาจากการโหลด asset จากเซิร์ฟ'],
    ['ยังไม่ได้ทดสอบ', 'PL1 ที่สูงกว่า 125 W, ผลของโหมดแสดงภาพ “Composed: Copy” ที่ PresentMon รายงาน, MSAA กับจุดสีบนใบไม้'],
  ];
  const limHtml = LIM.map((l, i) => `<li class="flex gap-4 border-t border-line py-4 first:border-t-0"><span class="mt-1 font-mono text-xs text-t3">${String(i + 1).padStart(2, '0')}</span><div><p class="text-[15px] font-medium leading-7">${esc(l[0])}</p><p class="text-[15px] leading-7 text-t2">${esc(l[1])}</p></div></li>`).join('');

  const navDesktop = NAV.map(n => `<a href="#${n[0]}" data-nav="${n[0]}" class="navlink inline-flex h-8 items-center rounded-lg px-3 text-sm text-t2 transition-colors duration-150 hover:bg-raised hover:text-t1">${esc(n[1])}</a>`).join('');
  const navMobile = NAV.map(n => `<a href="#${n[0]}" data-nav="${n[0]}" class="navlink flex h-11 items-center rounded-lg px-3 text-[15px] text-t2 hover:bg-raised hover:text-t1">${esc(n[1])}</a>`).join('');

  const html = `<!doctype html>
<html lang="th" data-theme="dark">
<head>
<meta charset="utf-8">
<meta name="viewport" content="width=device-width,initial-scale=1">
<title>FiveM Performance Guide — ผลวัดก่อน/หลังปรับเครื่อง</title>
<meta name="description" content="วัดทุกเฟรมด้วย PresentMon: i7-14700F + RTX 5060 บนเซิร์ฟ FiveM ขนาดใหญ่ ปรับ BIOS power limit, XMP และ P-core lock FPS เฉลี่ย 96 → 180">
<link rel="preconnect" href="https://fonts.googleapis.com"><link rel="preconnect" href="https://fonts.gstatic.com" crossorigin>
<link href="https://fonts.googleapis.com/css2?family=IBM+Plex+Mono:wght@400;500&family=IBM+Plex+Sans+Thai:wght@400;500&display=swap" rel="stylesheet">
<link rel="stylesheet" href="assets/site.css">
<script>try{var t=localStorage.getItem('theme');if(t==='light')document.documentElement.setAttribute('data-theme','light')}catch(e){}</script>
<noscript><style>[role=tabpanel][hidden]{display:grid!important}</style></noscript>
</head>
<body class="min-h-screen text-[15px] leading-7">

<header class="sticky top-0 z-40 border-b border-line bg-page">
  <div class="mx-auto flex h-14 max-w-6xl items-center justify-between gap-4 px-6">
    <a href="#overview" class="flex items-center gap-3 text-[17px] font-medium leading-none">
      <span class="grid size-6 grid-cols-2 gap-[3px]" aria-hidden="true"><i class="rounded-[2px] dot-before"></i><i class="rounded-[2px] dot-after"></i><i class="rounded-[2px] bg-line"></i><i class="rounded-[2px] dot-after"></i></span>
      FiveM Performance Guide
    </a>
    <nav aria-label="หมวดหมู่" class="hidden items-center gap-0.5 lg:flex">${navDesktop}</nav>
    <div class="flex items-center gap-2">
      <button id="theme" type="button" aria-label="สลับธีมสว่าง/มืด" class="inline-flex size-8 items-center justify-center rounded-lg text-t2 transition-colors duration-150 hover:bg-raised hover:text-t1"><span class="dark:hidden">${icon('moon')}</span><span class="hidden dark:inline">${icon('sun')}</span></button>
      <button id="menu" type="button" aria-expanded="false" aria-controls="mobile-nav" aria-label="เมนูหมวดหมู่" class="inline-flex size-8 items-center justify-center rounded-lg text-t2 hover:bg-raised hover:text-t1 lg:hidden">${icon('menu')}</button>
    </div>
  </div>
  <nav id="mobile-nav" aria-label="หมวดหมู่" class="hidden border-t border-line bg-page px-4 py-3 lg:hidden"><div class="mx-auto grid max-w-6xl grid-cols-2 gap-1 sm:grid-cols-3">${navMobile}</div></nav>
</header>

<main>
<!-- ============ overview ============ -->
<section id="overview" class="mx-auto max-w-6xl px-6 pb-16 pt-14 md:pb-20 md:pt-20">
  <div class="reveal max-w-3xl">
    <p class="readout mb-5">ผลวัดจริง · 11–12 ธ.ค. 2026 · PresentMon + HWiNFO · i7-14700F + RTX 5060</p>
    <h1 class="text-[40px] font-medium leading-[1.2] md:text-[60px] md:leading-[1.15]">FiveM ลื่นขึ้นเกือบสองเท่า เมื่อปลดเพดานไฟของ CPU</h1>
    <p class="mt-6 max-w-2xl text-lg leading-8 text-t2 md:text-xl md:leading-9">วัดทุกเฟรมบนเซิร์ฟ RP ขนาดใหญ่ ก่อนและหลังอัป BIOS เปิด XMP และตั้ง PL1 จาก 65 เป็น 125 W เกมนี้ติดคอขวดที่ CPU ไม่ใช่การ์ดจอ</p>
    <div class="mt-8 flex flex-wrap gap-3">
      <a href="#results" class="inline-flex h-12 items-center gap-2 rounded-lg bg-t1 px-5 text-[15px] font-medium text-page transition-opacity duration-150 hover:opacity-90">ดูผลวัด ${icon('arrow')}</a>
      <a href="#guide" class="inline-flex h-12 items-center rounded-lg border border-line bg-raised px-5 text-[15px] transition-colors duration-150 hover:border-t3">ทำตามเอง</a>
    </div>
  </div>

  <div class="reveal mt-10 grid grid-cols-2 gap-3 lg:grid-cols-[1.5fr_1fr_1fr_1fr]" style="animation-delay:60ms">
    ${tile('FPS เฉลี่ย', num(A.avgFps, 0), num(C.avgFps, 0), 'FPS', `${pct(A.avgFps, C.avgFps)} · สูงกว่าดี`, true)}
    ${tile('1% low', num(A.low1, 0), num(C.low1, 0), 'FPS', `${pct(A.low1, C.low1)} · สูงกว่าดี`)}
    ${tile('Frame time p99', num(A.p99, 1), num(C.p99, 1), 'ms', `${pct(A.p99, C.p99)} · ต่ำกว่าดี`)}
    ${tile('ความเร็ว P-core', '3.5', num(hw.pClkMax.avg / 1000, 1), 'GHz', `ไฟ CPU 63 → ${num(hw.cpuPkgW.avg, 0)} W · ${num(hw.cpuPkgC.avg, 0)} °C เฉลี่ย`, false, true)}
  </div>

  <div class="reveal mt-3" style="animation-delay:120ms">
    ${card(`<div class="mb-4 flex flex-wrap items-center justify-between gap-3"><div><h2 class="text-base font-medium">FPS เฉลี่ยรายนาที</h2><p class="readout mt-1">${num(A.frames)} เฟรม (ก่อน, ${num(A.durationMin, 0)} นาที) · ${num(C.frames)} เฟรม (หลัง, ${num(C.durationMin, 0)} นาที)</p></div>${legend}</div><div class="viz">${svg('fps-timeline')}</div>`, 'md:p-8')}
    <p class="mt-4 flex items-start gap-2 text-sm leading-6 text-t3">${icon('info', 'mt-1 size-4 shrink-0')}<span>“ก่อน” กับ “หลัง” วัดคนละโซนและคนละช่วงเวลา ดูทิศทางได้ แต่อย่ายึดตัวเลขเป๊ะ <a href="#limits" class="text-accent underline underline-offset-4">อ่านข้อจำกัด</a></span></p>
  </div>
</section>

<!-- ============ results ============ -->
<section id="results" class="border-t border-line bg-deep/40">
  <div class="mx-auto max-w-6xl px-6 py-20 md:py-24">
    ${h2('01 · ผล FPS และ frame time', 'เร็วขึ้นทั้งค่าเฉลี่ยและค่าที่แย่ที่สุด', `เลือกมุมมองด้านล่าง แต่ละแท็บมีคำอ่านผลและตารางข้อมูลของกราฟนั้น`)}
    <div role="tablist" aria-label="มุมมองผลวัด" class="-mx-1 flex gap-1 overflow-x-auto px-1 pb-1">${tabButtons}</div>
    ${tabPanels}
    <div class="mt-8 max-w-3xl space-y-3">
      ${more('1% low, 0.1% low และ frame time อ่านยังไง', `<p><strong>FPS เฉลี่ย</strong> = จำนวนเฟรม ÷ เวลารวม บอกความลื่นโดยรวม แต่ซ่อนเฟรมค้างสั้นๆ ไว้ได้</p><p><strong>1% low</strong> = 1000 ÷ ค่าเฉลี่ย frame time ของ 1% เฟรมที่ช้าที่สุด ยิ่งสูงยิ่งสะดุดน้อย บอกอาการกระตุกได้ดีกว่า FPS เฉลี่ย ส่วน <strong>0.1% low</strong> คิดแบบเดียวกันแต่ดูเฉพาะเฟรมที่แย่ที่สุด 1 ใน 1,000</p><p><strong>Frame time</strong> คือเวลาที่ใช้ต่อ 1 เฟรม (มิลลิวินาที) p50 คือค่ากลาง p99 คือระดับที่ 99% ของเฟรมเร็วกว่า · 16.7 ms = 60 FPS · 8.3 ms = 120 FPS · 5.0 ms = 200 FPS</p>`)}
      ${more('วัดยังไง และเทียบกันได้แค่ไหน', `<p>เก็บทุกเฟรมด้วย PresentMon: ก่อนปรับ ${num(A.frames)} เฟรม (${num(A.durationMin, 0)} นาที) หลังปรับ ${num(C.frames)} เฟรม (${num(C.durationMin, 0)} นาที) ส่วนไฟ อุณหภูมิ และความเร็ว CPU เก็บด้วย HWiNFO</p><p>“ก่อน” กับ “หลัง” วัดคนละโซนและคนละช่วงเวลา จำนวนคนในเซิร์ฟไม่เท่ากัน ดูทิศทางได้ชัด แต่ไม่ควรยึด 96 → 180 FPS เป็นตัวเลขเป๊ะ <a href="#limits">อ่านข้อจำกัดทั้งหมด</a></p>`)}
    </div>
  </div>
</section>

<!-- ============ bottleneck ============ -->
<section id="bottleneck" class="border-t border-line">
  <div class="mx-auto max-w-6xl px-6 py-20 md:py-24">
    ${h2('02 · คอขวด', 'GPU ว่างรอ CPU ทั้งก่อนและหลังปรับ', 'ลดกราฟิกต่อไปจึงแทบไม่ช่วย สิ่งที่ช่วยคือทำให้ CPU เร็วขึ้น')}
    <div class="grid gap-6 grid-cols-[minmax(0,1fr)] lg:grid-cols-[300px_minmax(0,1fr)]">
      ${card(`<div class="mb-4 flex flex-wrap items-center justify-between gap-3"><h3 class="text-base font-medium">เวลาต่อเฟรมของ CPU และ GPU (ms)</h3>${legend}</div><div class="viz">${svg('bottleneck')}</div>${data('bottleneck')}`)}
      <div class="lg:order-first lg:pt-2"><p class="readout mb-4">อ่านผล</p>${read([`CPU ใช้เวลา ${A.cpuBusyMs} ms ต่อเฟรมจากเฟรมทั้งหมด ${A.gpuTimeMs} ms เกือบเต็มเฟรม`, `GPU ทำงานจริงแค่ ${A.gpuBusyMs} ms ที่เหลือคือรอ CPU`, 'หลังปรับ CPU เหลือ ' + C.cpuBusyMs + ' ms GPU ยังรอเหมือนเดิม คอขวดยังเป็น CPU เธรดหลักของเกม', 'ไม่ใช่สคริปต์ของเซิร์ฟ: สคริปต์ฝั่งไคลเอนต์รวมกันใช้ ~0.9 ms ต่อเฟรม'])}</div>
    </div>
    <div class="mt-6 max-w-3xl space-y-3">
      ${more('อ่านกราฟคอขวดยังไง', `<p>ในแต่ละเฟรม CPU ต้องเตรียมงานให้ GPU ก่อน แล้ว GPU ถึงวาดภาพ ถ้า GPU ใช้เวลาวาดน้อยกว่าเวลารวมต่อเฟรมมาก ส่วนที่เหลือคือ <strong>GPU ว่างรอ CPU</strong></p><p>แปลว่าเกมถูก CPU จำกัด ลดกราฟิกต่อไปจึงแทบไม่ช่วย สิ่งที่ช่วยคือทำให้ CPU ทำงานได้เร็วขึ้น เช่น ปลดเพดานไฟ</p>`)}
    </div>
  </div>
</section>

<!-- ============ cpu ============ -->
<section id="cpu" class="border-t border-line bg-deep/40">
  <div class="mx-auto max-w-6xl px-6 py-20 md:py-24">
    ${h2('03 · CPU: ไฟ ความเร็ว อุณหภูมิ', 'ปลดเพดาน 65 W แล้ว CPU ร้อนขึ้นแค่ไม่กี่องศา และนิ่งตลอด 30 นาที', 'วัดด้วย HWiNFO 1,974 ตัวอย่าง ระหว่างเล่นต่อเนื่องหลังตั้ง PL1 = 125 W')}
    <div class="mb-6 grid grid-cols-2 gap-3 md:grid-cols-4">
      ${[['CPU Package', `${num(hw.cpuPkgC.avg, 0)} °C`, `สูงสุด ${num(hw.cpuPkgC.max, 0)} °C · เพดานแนะนำ 85`], ['ไฟ CPU', `${num(hw.cpuPkgW.avg, 0)} W`, `ช่วง ${num(hw.cpuPkgW.min, 0)}–${num(hw.cpuPkgW.max, 0)} W`], ['P-core', `${num(hw.pClkMax.avg / 1000, 2)} GHz`, 'เดิม ~3.5 GHz'], ['MOS (VRM บอร์ด)', `${num(hw.vrmC.avg, 0)} °C`, `สูงสุด ${num(hw.vrmC.max, 0)} °C`]].map(t => `<div class="rounded-xl border border-line bg-card p-4"><p class="text-sm text-t3">${t[0]}</p><p class="mt-2 font-mono text-[28px] font-medium leading-none tabular-nums">${t[1]}</p><p class="mt-3 text-[13px] text-t3">${t[2]}</p></div>`).join('')}
    </div>
    <div class="grid gap-6 grid-cols-[minmax(0,1fr)] lg:grid-cols-[minmax(0,1fr)_300px]">
      ${card(`<div class="mb-4"><h3 class="text-base font-medium">CPU ตลอด 30 นาที</h3><p class="readout mt-1">เส้นประ = ค่าอ้างอิง · hover ดูค่ารายนาที</p></div><div class="viz">${svg('cpu-30min')}</div>${data('cpu-30min')}`)}
      <div class="lg:pt-2"><p class="readout mb-4">อ่านผล</p>${read(['อุณหภูมินิ่ง ไม่ไต่ขึ้นเรื่อย ๆ แปลว่าซิงค์ระบายความร้อนรับ 125 W ได้ ไม่มี thermal throttle', 'ไฟ CPU ติดเพดาน PL1 พอดี (เฉลี่ย 125.0 W) ยังเหลือที่ว่างด้านความร้อนอีก ~10 °C แต่ไม่ได้ทดสอบ PL1 ที่สูงกว่านี้', 'ล็อก P-core ลดช่วงที่คอร์หลักตัน ≥ 90% จาก 3.5% เหลือ 1.9% ของเวลา (วัดฝั่ง CPU)'])}</div>
    </div>
    <div class="mt-6 max-w-3xl space-y-3">
      ${more('PL1 คืออะไร ทำไม 65 W ถึงทำให้ช้า', `<p><strong>PL1 (Long Duration Power Limit)</strong> คือเพดานไฟที่ CPU ใช้ได้ต่อเนื่อง CPU รุ่น F ถูกตั้งเริ่มต้นไว้ 65 W พอเล่นต่อเนื่องเกิน 28 วินาที CPU ถูกกดความเร็วลงเหลือราว 3.5 GHz ทั้งที่ FiveM ต้องการความเร็วต่อคอร์สูง</p><p>เครื่องนี้ตั้ง PL1 เป็น 125 W ความเร็ว P-core ขึ้นเป็นราว ${num(hw.pClkMax.avg / 1000, 1)} GHz อุณหภูมิเฉลี่ย ${num(hw.cpuPkgC.avg, 0)} °C</p><p><strong>ก่อนทำตาม:</strong> อัป BIOS ให้มี microcode ล่าสุด ขยับทีละ 15–25 W และห้ามแตะแรงดันไฟ ย้อนกลับได้โดยตั้ง PL1 เป็น Auto</p>`)}
    </div>
  </div>
</section>

<!-- ============ vram ============ -->
<section id="vram" class="border-t border-line">
  <div class="mx-auto max-w-6xl px-6 py-20 md:py-24">
    ${h2('04 · VRAM', 'จากเกือบเต็มเหลือที่ว่างพอ', 'ตัวเลขเป็นของทั้งการ์ด รวมโปรแกรมอื่นที่ใช้ VRAM ด้วย')}
    <div class="grid gap-6 grid-cols-[minmax(0,1fr)] lg:grid-cols-[300px_minmax(0,1fr)]">
      ${card(`<div class="mb-4"><h3 class="text-base font-medium">VRAM ที่ใช้ทั้งการ์ด (GB)</h3><p class="readout mt-1">การ์ด 8 GB · เส้นประ = VRAM ทั้งหมด 7.96 GB</p></div><div class="viz">${svg('vram')}</div>${data('vram')}`)}
      <div class="lg:order-first lg:pt-2"><p class="readout mb-4">อ่านผล</p>${read(['ตอนเริ่มเหลือที่ว่างแค่ ~1 GB เสี่ยงล้นไปใช้ RAM ซึ่งทำให้ค้างเป็นจุด ๆ ตอนเข้าโซนหนาแน่น', 'หลังเปลี่ยน Texture เป็น Normal และเอา RadiantGI ออก เหลือเฉลี่ย ~5.6–6.0 GB', 'ไม่ได้ทดสอบแยกว่า Texture หรือ ReShade ช่วยมากกว่ากัน'])}</div>
    </div>
    <div class="mt-6 max-w-3xl space-y-3">
      ${more('ทำไมเหลือที่ว่างน้อยถึงเสี่ยง', `<p>เมื่อ VRAM เต็ม ข้อมูลภาพบางส่วนต้องล้นไปไว้ใน RAM ของเครื่อง ซึ่งช้ากว่ามาก เกมจึงค้างเป็นจุดๆ ตอนเข้าโซนที่มีของเยอะ</p><p>ตัวเลขในกราฟเป็นของทั้งการ์ด รวมโปรแกรมอื่นที่ใช้ VRAM ด้วย ไม่ใช่เฉพาะ FiveM</p>`)}
    </div>
  </div>
</section>

<!-- ============ changes ============ -->
<section id="changes" class="border-t border-line bg-deep/40">
  <div class="mx-auto max-w-6xl px-6 py-20 md:py-24">
    ${h2('05 · สิ่งที่ปรับ', 'เรียงตามลำดับที่ทำจริง', 'ตัวที่ 7 คือตัวที่ให้ผลมากที่สุด ตัวอื่นเป็นการเก็บกวาดให้ CPU ได้ทำงานเต็มที่')}
    <ol class="max-w-3xl">${stepsHtml}</ol>
  </div>
</section>

<!-- ============ guide ============ -->
<section id="guide" class="border-t border-line">
  <div class="mx-auto max-w-6xl px-6 py-20 md:py-24">
    ${h2('06 · ทำตามเอง', 'วัด → วินิจฉัย → ปรับ → วัดซ้ำ', 'หกขั้นจากคู่มือฉบับเต็ม มีคำสั่งและค่าที่ใช้จริงครบ อย่าปรับหลายอย่างโดยไม่วัด จะไม่รู้ว่าอะไรช่วย')}
    <div class="grid gap-3 sm:grid-cols-2 lg:grid-cols-3">${guideHtml}</div>
    <div class="mt-6 flex gap-3 rounded-2xl border border-line bg-card p-5"><span class="mt-1 text-warn">${icon('alert')}</span><div><p class="text-[15px] font-medium leading-7">ก่อนเพิ่ม power limit</p><p class="text-[15px] leading-7 text-t2">อัป BIOS ให้มี microcode ล่าสุดก่อน (CPU Intel รุ่น 13/14 เคยมีปัญหาแรงดันไฟ) ขยับทีละ 15–25 W ห้ามแตะแรงดันไฟ และดูว่า CPU Package ไม่เกิน ~85–90 °C กับ VRM ไม่เกิน ~90 °C ย้อนกลับได้โดยตั้ง PL1 เป็น Auto</p></div></div>
    <div class="mt-3 flex gap-3 rounded-2xl border border-line bg-card p-5"><span class="mt-1 text-warn">${icon('alert')}</span><div><p class="text-[15px] font-medium leading-7">อย่าลบ server cache ของ FiveM เพื่อหวังให้ FPS ขึ้น</p><p class="text-[15px] leading-7 text-t2">ไม่ได้ช่วย และเซิร์ฟนี้ต้องโหลดใหม่ ~12 GB ที่ ~5–7 Mbps (เซิร์ฟจำกัดความเร็ว ทั้งที่เน็ตบ้าน 530 Mbps) ใช้เวลาเป็นชั่วโมง</p></div></div>
    <p class="mt-6 text-sm text-t3">อยากให้ล็อก P-core ให้อัตโนมัติ? <a class="text-accent underline underline-offset-4" href="${blob('tools/pcore-lock/README.md')}">PCoreLock</a> ตรวจ P-core ให้เองทุกครั้งที่เปิดเกม ไฟล์เดียว ไม่ต้องติดตั้ง ทดสอบบน i7-14700F เครื่องเดียว</p>
  </div>
</section>

<!-- ============ specs ============ -->
<section id="specs" class="border-t border-line bg-deep/40">
  <div class="mx-auto max-w-6xl px-6 py-20 md:py-24">
    ${h2('07 · เครื่องที่ใช้ทดสอบ', 'สเปค ไดรเวอร์ และ BIOS ก่อน/หลัง')}
    <div class="grid gap-6 grid-cols-[minmax(0,1fr)] lg:grid-cols-[minmax(0,1.2fr)_minmax(0,1fr)]">
      ${card(`<dl>${specHtml}</dl>${specMore}`)}
      <div class="space-y-6">
        ${card(biosHtml)}
        <div class="grid grid-cols-2 gap-3">
          <figure><img src="images/bios-before-pl1-65w.png" alt="หน้า BIOS ก่อนปรับ PL1 = 65 W" loading="lazy" class="w-full rounded-lg border border-line"><figcaption class="mt-2 text-[13px] text-t3">ก่อน: PL1 = 65 W</figcaption></figure>
          <figure><img src="images/bios-after-pl1-125w.png" alt="หน้า BIOS หลังปรับ PL1 = 125 W" loading="lazy" class="w-full rounded-lg border border-line"><figcaption class="mt-2 text-[13px] text-t3">หลัง: PL1 = 125 W (ถ่ายก่อน Save XMP จึงยังเห็น 2400 MHz)</figcaption></figure>
        </div>
      </div>
    </div>
  </div>
</section>

<!-- ============ limits ============ -->
<section id="limits" class="border-t border-line">
  <div class="mx-auto max-w-6xl px-6 py-20 md:py-24">
    ${h2('08 · ข้อจำกัด', 'อ่านก่อนเชื่อตัวเลข')}
    <ol class="max-w-3xl">${limHtml}</ol>
  </div>
</section>
</main>

<footer class="border-t border-line bg-deep/40">
  <div class="mx-auto flex max-w-6xl flex-col gap-6 px-6 py-10 md:flex-row md:items-center md:justify-between">
    <div class="text-sm leading-6 text-t3"><p class="text-t2">FiveM Performance Guide</p><p>บันทึกการทดลองส่วนตัว ไม่ใช่คำแนะนำรับประกันผล ทำตามด้วยความเสี่ยงของตัวเอง</p></div>
    <nav class="flex flex-wrap gap-x-6 gap-y-2 text-sm" aria-label="เอกสาร">${[['README', 'README.md'], ['BENCHMARK.md', 'BENCHMARK.md'], ['คู่มือ', 'docs/GUIDE.md'], ['ข้อมูล JSON', 'data/benchmark.json']].map(l => `<a class="inline-flex items-center gap-1.5 text-t2 transition-colors duration-150 hover:text-t1" href="${blob(l[1])}" target="_blank" rel="noopener">${l[0]}${icon('ext', 'size-3.5 text-t3')}</a>`).join('')}<a class="text-t2 hover:text-t1" href="#top-of-page" id="to-top">ขึ้นบนสุด</a></nav>
  </div>
</footer>

<div id="tip" role="tooltip" class="pointer-events-none fixed z-50 hidden max-w-xs rounded-md bg-t1 px-2.5 py-1.5 text-xs text-page"></div>

<script>
(function () {
  var $ = function (s, r) { return (r || document).querySelector(s); };
  var $$ = function (s, r) { return Array.prototype.slice.call((r || document).querySelectorAll(s)); };
  var root = document.documentElement;

  // tooltip on [data-tip]
  var tip = $('#tip');
  document.addEventListener('pointermove', function (e) {
    var t = e.target.closest && e.target.closest('[data-tip]');
    if (!t) { tip.classList.add('hidden'); return; }
    tip.textContent = t.getAttribute('data-tip'); tip.classList.remove('hidden');
    var x = e.clientX + 14, y = e.clientY + 14;
    if (x + tip.offsetWidth > innerWidth - 8) x = e.clientX - tip.offsetWidth - 14;
    if (y + tip.offsetHeight > innerHeight - 8) y = e.clientY - tip.offsetHeight - 14;
    tip.style.left = x + 'px'; tip.style.top = y + 'px';
  });

  // theme toggle
  $('#theme').addEventListener('click', function () {
    var cur = root.getAttribute('data-theme') === 'light' ? 'light' : 'dark';
    var next = cur === 'dark' ? 'light' : 'dark';
    root.setAttribute('data-theme', next);
    try { localStorage.setItem('theme', next); } catch (e) {}
  });

  // mobile menu
  var menu = $('#menu'), mnav = $('#mobile-nav');
  menu.addEventListener('click', function () {
    var open = mnav.classList.toggle('hidden') === false;
    menu.setAttribute('aria-expanded', String(open));
  });
  $$('a', mnav).forEach(function (a) { a.addEventListener('click', function () { mnav.classList.add('hidden'); menu.setAttribute('aria-expanded', 'false'); }); });

  // tabs
  var tabs = $$('[role=tab]');
  function select(tab, focus) {
    tabs.forEach(function (t) {
      var on = t === tab;
      t.setAttribute('aria-selected', String(on)); t.tabIndex = on ? 0 : -1;
      var p = document.getElementById(t.getAttribute('aria-controls')); if (p) p.hidden = !on;
    });
    if (focus) tab.focus();
  }
  tabs.forEach(function (t, i) {
    t.addEventListener('click', function () { select(t); });
    t.addEventListener('keydown', function (e) {
      var n = e.key === 'ArrowRight' ? (i + 1) % tabs.length : e.key === 'ArrowLeft' ? (i + tabs.length - 1) % tabs.length : e.key === 'Home' ? 0 : e.key === 'End' ? tabs.length - 1 : -1;
      if (n >= 0) { e.preventDefault(); select(tabs[n], true); }
    });
  });

  // scroll-spy: mark the category being read
  var links = $$('[data-nav]');
  var secs = links.map(function (l) { return document.getElementById(l.getAttribute('data-nav')); }).filter(function (v, i, a) { return v && a.indexOf(v) === i; });
  function mark(id) { links.forEach(function (l) { if (l.getAttribute('data-nav') === id) l.setAttribute('aria-current', 'true'); else l.removeAttribute('aria-current'); }); }
  if ('IntersectionObserver' in window) {
    var io = new IntersectionObserver(function (es) { es.forEach(function (e) { if (e.isIntersecting) mark(e.target.id); }); }, { rootMargin: '-30% 0px -60% 0px' });
    secs.forEach(function (s) { io.observe(s); });
  }
  $('#to-top').addEventListener('click', function (e) { e.preventDefault(); window.scrollTo({ top: 0, behavior: 'smooth' }); });
})();
</script>
</body>
</html>
`;
  fs.mkdirSync(path.join(__dirname, '..', 'docs', 'assets'), { recursive: true });
  fs.writeFileSync(path.join(__dirname, '..', 'docs', 'index.html'), html);
  console.log('wrote docs/index.html (Tailwind page)');
};
