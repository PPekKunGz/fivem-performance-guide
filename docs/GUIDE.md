# คู่มือ: วินิจฉัยและปรับ FiveM ให้ลื่นขึ้น (ทีละขั้น)

คู่มือนี้คือขั้นตอนที่ใช้จริงในรายงาน [BENCHMARK.md](../BENCHMARK.md) เรียงแบบ **วัด → วินิจฉัย → ปรับ → วัดซ้ำ**
อย่าปรับทีเดียวหลายอย่างโดยไม่วัด เพราะจะไม่รู้ว่าอะไรช่วย (รอบของเราก็พลาดจุดนี้ ดู[ข้อจำกัด](../BENCHMARK.md#10-ข้อจำกัดและสิ่งที่ยังไม่ได้ทดสอบ))

> ⚠️ ขั้น BIOS/power limit ทำให้ฮาร์ดแวร์ร้อนขึ้นและมีความเสี่ยงถ้าทำผิด ทำด้วยความเสี่ยงของตัวเอง ตรวจอุณหภูมิทุกครั้ง

## สารบัญ

0. [เครื่องมือที่ต้องมี](#0-เครื่องมือที่ต้องมี)
1. [วัดก่อนปรับ](#1-วัดก่อนปรับ)
2. [วินิจฉัย: CPU, GPU หรือ VRAM?](#2-วินิจฉัย-cpu-gpu-หรือ-vram)
3. [แก้ VRAM](#3-แก้-vram-ถ้าเกือบเต็ม)
4. [ล็อกเกมให้ใช้ P-core](#4-ล็อกเกมให้ใช้-p-core-cpu-intel-รุ่น-12-14)
5. [อัป BIOS](#5-อัป-bios)
6. [เปิด XMP/EXPO](#6-เปิด-xmp)
7. [ปรับ Power Limit (ตัวที่ให้ผลมากสุดในเครื่องนี้)](#7-ปรับ-power-limit)
8. [วัดซ้ำ](#8-วัดซ้ำ)
9. [สิ่งที่ไม่ควรทำ / ไม่ช่วย](#9-สิ่งที่ไม่ควรทำ--ไม่ช่วย)

---

## 0. เครื่องมือที่ต้องมี

| เครื่องมือ | ใช้ทำอะไร | หมายเหตุ |
|---|---|---|
| [PresentMon](https://github.com/GameTechDev/PresentMon/releases) | FPS/frame time ทุกเฟรม | ไฟล์ `.exe` ตัวเดียว ลงลายเซ็น Intel ต้องรันเป็น Administrator |
| [HWiNFO](https://www.hwinfo.com/) | อุณหภูมิ/ไฟ/ความเร็ว CPU | ฟรี เปิดโหมด Sensors-only ได้ |
| `nvidia-smi` | VRAM / GPU load | มากับไดรเวอร์ NVIDIA |
| PowerShell 7 | รันคำสั่งในคู่มือ | Windows PowerShell 5.1 ก็ใช้ได้เกือบทั้งหมด |

ดาวน์โหลด PresentMon จากหน้า Releases ของ GameTechDev โดยตรงเท่านั้น และตรวจลายเซ็นก่อนรัน:

```powershell
Get-AuthenticodeSignature .\PresentMon-2.6.1-x64.exe | Format-List Status,SignerCertificate
# Status ควรเป็น Valid และผู้ลงนามเป็น Intel Corporation
```

---

## 1. วัดก่อนปรับ

เล่นในเมืองที่เคยกระชากอย่างน้อย **10–15 นาที** แล้ววัด ถ้าจะเทียบก่อน/หลังอย่างยุติธรรม ให้ **วนเส้นทางเดิมและเปิดเกมค้างไว้ให้ cache โหลดครบก่อน**

```powershell
# รันใน PowerShell แบบ Administrator ตอนเกมเปิดอยู่ (--timed 900 = เก็บ 900 วินาที; แก้ชื่อโปรเซสตาม build ของเกม)
.\PresentMon-2.6.1-x64.exe --process_name FiveM_b3889_GTAProcess.exe `
  --output_file before.csv --v2_metrics --timed 900 --terminate_after_timed --no_console_stats
```

ชื่อโปรเซสของเกมดูได้ที่ Task Manager (ตอนนี้คือ `FiveM_b####_GTAProcess.exe`)

วัดอุณหภูมิ/ไฟ CPU พร้อมกัน: เปิด HWiNFO → Sensors → **Settings → Main Settings → ติ๊ก "Shared Memory Support"** แล้วเปิดหน้าต่าง Sensors ค้างไว้ จากนั้น:

```powershell
# ดูรายชื่อเซนเซอร์ที่อ่านได้
.\tools\measure\hwinfo-log.ps1 -List
# เก็บ 15 นาที (900 วินาที) เป็น CSV
.\tools\measure\hwinfo-log.ps1 -Seconds 900 -Out hw-before.csv
```

สรุป PresentMon CSV เป็น FPS เฉลี่ย / 1% low ได้ด้วยสูตรใน [BENCHMARK.md ข้อ 4](../BENCHMARK.md#4-วิธีวัด) (ใช้ค่า `FrameTime` ใน ms; FPS = 1000 ÷ frame time)

---

## 2. วินิจฉัย: CPU, GPU หรือ VRAM?

ดูตัวเลขจากไฟล์ที่วัด:

| อาการที่เห็น | แปลว่า | ไปข้อ |
|---|---|---|
| GPU load ต่ำ (<60%) แต่ FPS ไม่ขึ้น, คอร์ CPU คอร์เดียวสูง 90%+ | **CPU-bound** (เกมนี้ส่วนใหญ่เป็นแบบนี้) | 4, 5, 6, 7 |
| `CPUBusy` ใน PresentMon ≈ `FrameTime` เกือบทั้งเฟรม | CPU-bound ยืนยัน | 4, 5, 6, 7 |
| VRAM ใกล้เต็ม (>90%) แล้วค้างเป็นจุด ๆ ตอนเข้าโซนหนาแน่น | VRAM ล้นไปใช้ RAM | 3 |
| ดิสก์อ่านพุ่ง + เน็ตขาเข้าพุ่ง แล้วค้าง | เกมกำลังโหลด asset จากเซิร์ฟ | รอให้ cache เต็ม (แก้ฝั่งเครื่องไม่ได้) |
| RAM ว่างเหลือ <2 GB | มีโปรแกรมอื่นกิน RAM (Java, Chrome ฯลฯ) | 9 |

### เช็คว่า CPU ถูกจำกัดไฟหรือไม่ (สำคัญ)

ตอนเล่นอยู่ อ่านไฟ CPU ที่ใช้อยู่:

```powershell
(Get-Counter '\Energy Meter(RAPL_Package0_PKG)\Power' -SampleInterval 1 -MaxSamples 10).CounterSamples |
  ForEach-Object { '{0:N1} W' -f ($_.CookedValue / 1000) }
```

ถ้าตัวเลขนิ่งอยู่ที่ **65 W (หรือค่า PL1 ของ CPU คุณ) ตลอด** ขณะที่ GPU ว่าง = CPU โดน power limit กดอยู่ ใน HWiNFO ดู `PL1 Power Limit` และ `P-core x Clock` ว่าต่ำกว่าเทอร์โบสูงสุดมากไหม (i7-14700F: 5.3 GHz) ในรายงานของเรา P-core วิ่งแค่ ~3.5 GHz

อ่านความเร็วโดยประมาณจาก Windows (ไม่ต้องใช้โปรแกรมเสริม):

```powershell
# % Processor Performance × ความเร็วฐาน (i7-14700F = 2.1 GHz) ≈ ความเร็วจริงของคอร์นั้น
(Get-Counter '\Processor Information(0,*)\% Processor Performance').CounterSamples |
  Where-Object { $_.InstanceName -match '^0,\d+$' } | Sort-Object CookedValue -Descending | Select-Object -First 4 InstanceName,CookedValue
```

---

## 3. แก้ VRAM (ถ้าเกือบเต็ม)

เช็ค: `nvidia-smi --query-gpu=memory.used,memory.total --format=csv`

1. **Texture Quality** High → Normal (ในเกม: Settings → Graphics) หรือแก้ `gta5_settings.xml`: `<TextureQuality value="0" />` (0 = Normal, 1 = High, 2 = Very High) — ปิดเกมก่อนแก้ ไม่งั้นถูกเขียนทับ ไฟล์อยู่ที่ `%APPDATA%\CitizenFX\gta5_settings.xml`
2. ReShade: เอา effect ที่หนักออก (เช่น **RadiantGI**) และเปิด `PerformanceMode=1`, `SkipLoadingDisabledEffects=1` ใน `ReShade.ini`
3. ปิดโปรแกรมที่ใช้ VRAM: Wallpaper Engine, NVIDIA Overlay (NVIDIA App → Settings → Features → NVIDIA Overlay), Discord (ปิด Hardware Acceleration), เบราว์เซอร์จำนวนมาก
4. ถอดจอเสมือน (spacedesk, Virtual Display Driver) ระหว่างเล่น — ปิดได้โดยไม่ต้องถอนการติดตั้ง (Device Manager → Display adapters → Disable)

---

## 4. ล็อกเกมให้ใช้ P-core (CPU Intel รุ่น 12–14)

CPU แบบ hybrid (P-core + E-core) บางครั้ง Windows ย้ายเธรดหลักของเกมไปอยู่บน E-core ซึ่งช้ากว่ามาก วิธีกันคือจำกัด affinity ของโปรเซสเกมให้ใช้เฉพาะ P-core

**หา mask ของ CPU คุณ:** i7-14700F มี P-core 8 ตัว (hyper-threading → 16 threads) ลำดับ thread 0–15 คือ P-core, 16–27 คือ E-core → mask = `0xFFFF` ถ้า CPU คุณต่างไปให้คำนวณใหม่ (P-core ไม่เสมอไปอยู่ตัวแรก ๆ แต่บน Intel Windows ลำดับ P-core ก่อน E-core ตามปกติ) ตรวจจริงด้วย `GetLogicalProcessorInformationEx` (ฟิลด์ `EfficiencyClass`: ค่ามากกว่า = P-core)

ล็อกครั้งเดียวผ่าน PowerShell (มีผลถึงปิดเกม):

```powershell
$p = Get-Process | Where-Object Name -like 'FiveM_*GTAProcess'
$p.ProcessorAffinity = [IntPtr]0xFFFF
```

โปรแกรมสำเร็จรูป **PCoreLock** (ไฟล์ `.exe` เล็ก ๆ ในถาดระบบ ไม่ต้องติดตั้ง ล็อกให้อัตโนมัติตอนเปิดเกม และหา P-core เอง) อยู่ที่ [`tools/pcore-lock/`](../tools/pcore-lock/) สร้างเองด้วย `build.cmd`

ผลในรายงาน: ช่วงที่คอร์หนักสุดตัน ≥90% ลดจาก 3.5% → 1.9% ของเวลา (วัดฝั่ง CPU เท่านั้น ไม่ได้วัด FPS แยก)

---

## 5. อัป BIOS

ทำเพราะ CPU Intel Core รุ่น 13/14 เคยมีปัญหาแรงดันไฟที่ทำให้เสื่อมเร็ว BIOS ใหม่แก้ด้วย microcode ใหม่ และควรอัป **ก่อน** เพิ่มกำลังไฟ

1. หาหน้า Support ของ **เมนบอร์ดรุ่นของคุณ** (ในรายงาน: MSI PRO B760M-A WIFI DDR4) เลือก BIOS ตัวล่าสุดที่ **ไม่ใช่ Beta** และเทียบ SHA-256 ที่หน้าเว็บให้ไว้กับไฟล์ zip ที่โหลด
2. เช็ค BitLocker: ถ้าเปิดอยู่ให้ Suspend หรือเก็บ recovery key (`manage-bde -status`, ต้องใช้ Administrator)
3. แตกไฟล์ zip แล้ว copy **ไฟล์ BIOS ไฟล์เดียว** ไปที่ root ของแฟลชไดรฟ์ที่เป็น **FAT32** (หรือ exFAT ถ้า BIOS รองรับ; NTFS ไม่ได้)
4. ถ่ายรูปหน้า BIOS ที่ตั้งไว้ก่อน (ใน MSI กด **F12** ในแต่ละหน้า เพื่อบันทึกภาพลง USB FAT32)
5. เข้า BIOS (`shutdown /r /fw /t 10` จาก Windows หรือกด Del ตอนบูต) → **M-FLASH** (MSI) → เลือกไฟล์ → รอจนเสร็จ **ห้ามปิดเครื่อง/ถอด USB** จอดำได้หลายนาที
6. หลังอัป ค่าทั้งหมดรีเซ็ต **XMP หลุด** ต้องตั้งใหม่ (ข้อ 6)

เช็คเวอร์ชันหลังอัปจาก Windows:

```powershell
Get-CimInstance Win32_BIOS | Select-Object SMBIOSBIOSVersion,ReleaseDate
```

---

## 6. เปิด XMP

หลังอัป BIOS ให้เช็คความเร็วแรมจาก Windows:

```powershell
Get-CimInstance Win32_PhysicalMemory | Select-Object Capacity,Speed,ConfiguredClockSpeed
```

ถ้า `ConfiguredClockSpeed` ต่ำกว่าที่แรมระบุ (เช่น 2400 แทน 3200) → XMP หลุด เข้า BIOS แล้วเปิด **XMP Profile 1** (MSI: ปุ่ม XMP Profile 1 ที่หน้า EZ Mode หรือ OC → Extreme Memory Profile) แล้ว F10 บันทึก

---

## 7. ปรับ Power Limit

CPU รุ่น F/non-K ตั้งค่าเริ่มต้นจากโรงงานให้ใช้ไฟต่อเนื่อง **65 W (PL1)** กับ Tau 28 วินาที แปลว่าหลังจาก 28 วินาทีของโหลดหนัก CPU ถูกกดเหลือ ~65 W ซึ่งช้ากว่าที่ฮาร์ดแวร์ทำได้มาก เกมที่ติดคอขวดคอร์เดียวอย่าง FiveM จึงเสียโอกาส

**MSI Click BIOS 5:** กด F7 (Advanced) → **OC → Advanced CPU Configuration** (หน้าตัวอย่างอยู่ใน [BENCHMARK.md ข้อ 3](../BENCHMARK.md#3-bios-ก่อนหลัง))

| ค่า | ตั้ง | หมายเหตุ |
|---|---|---|
| Long Duration Power Limit(W) **(PL1)** | เริ่มที่ **125** | คลิกช่อง Auto → พิมพ์ตัวเลข → Enter |
| Long Duration Maintained(s) (Tau) | ปล่อย Auto | PL1 สูงแล้วแทบไม่มีผล |
| Short Duration Power Limit(W) (PL2) | ปล่อย Auto (219 W) | |
| CPU Current Limit(A) | ปล่อย Auto | |
| **ทุกค่าแรงดันไฟ (Voltage)** | **ห้ามแตะ** | ปล่อย Auto |

บอร์ดยี่ห้ออื่นมีชื่อต่างกัน (เช่น "Long Duration Package Power Limit", "PL1") หลักการเดียวกัน

### กติกาความปลอดภัย

1. ขยับทีละ **15–25 W** แล้ววัดซ้ำ (ไม่ต้องกระโดดไป 219 W)
2. **CPU Package ไม่ควรเกิน ~85–90 °C** ขณะเล่นต่อเนื่อง เกินแล้วให้ลด PL1 ลง
3. ดูอุณหภูมิ **VRM/MOS** ของบอร์ดด้วย (HWiNFO) บอร์ดราคาประหยัดมี VRM ไม่ใหญ่ ถ้าร้อนเกิน ~90 °C ให้ลด
4. อัป BIOS ให้มี microcode ล่าสุดก่อน (ข้อ 5)
5. ย้อนกลับ: ตั้ง PL1 กลับเป็น Auto

ผลบนเครื่องรายงาน (ซิงค์ลม, PL1 = 125 W): CPU เฉลี่ย 76 °C สูงสุด 82 °C, MOS 63 °C นิ่งตลอด 30 นาที ยังเหลือที่ว่างอีก ~10 °C แต่ไม่ได้ลองสูงกว่านี้

---

## 8. วัดซ้ำ

ทำตามข้อ 1 อีกรอบ (เส้นทางเดิม เวลาเท่ากัน) แล้วเทียบ:

- FPS เฉลี่ยและ **1% low** (ค่านี้บอกความสะดุดดีกว่า FPS เฉลี่ย)
- ไฟ CPU: ควรผ่านเพดานเดิม (เช่น 65 W) ไปมาก
- ความเร็ว P-core: ควรสูงขึ้นชัด (รายงาน: ~3.5 → ~4.5 GHz)
- อุณหภูมิ CPU/VRM: อยู่ในเกณฑ์ปลอดภัย และ **นิ่ง ไม่ไต่ขึ้นเรื่อย ๆ** ตลอดช่วงที่วัด

---

## 9. สิ่งที่ไม่ควรทำ / ไม่ช่วย

- **อย่าลบ server cache ของ FiveM เพื่อหวังให้ FPS ขึ้น** (`%LOCALAPPDATA%\FiveM\FiveM.app\data\server-cache-priv`) ไม่ได้ช่วย และเซิร์ฟใหญ่ต้องโหลดใหม่หลาย GB ที่ความเร็วที่เซิร์ฟจำกัด (เราได้ ~5–7 Mbps ทั้งที่เน็ตบ้าน 530 Mbps) ใช้เวลาเป็นชั่วโมง
- **การลดกราฟิกต่อเมื่อ GPU ว่างอยู่แล้ว** ไม่ช่วยเมื่อเกมติดคอขวด CPU
- **Docker/WSL ที่ค้างอยู่** ไม่ได้ทำให้ FiveM ช้า (เราตรวจแล้ว) แต่ Java/Gradle/Minecraft ที่เปิดค้างกิน RAM หลาย GB ทำให้ RAM ว่างเหลือ ~1.4 GB และมีผลได้
- **ค่า `Windowed` ใน `gta5_settings.xml`:** `0` = Windowed, `1` = Borderless, `2` = Full Screen (ลำดับนี้สับสนง่าย ตรวจกับเมนูในเกมก่อนแก้ไฟล์) ในรายงานใช้ Full Screen แม้ตั้งแบบนี้ PresentMon ก็ยังรายงาน `Composed: Copy with GPU GDI` ซึ่งยังไม่ทราบสาเหตุ (อาจมาจาก FiveM/ReShade)
- ไม่ควรแตะแรงดันไฟ/undervolt/overclock ในคู่มือนี้ ไม่ได้ทดสอบ
