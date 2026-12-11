# pcore-lock (เวอร์ชันทดลอง)

สคริปต์ PowerShell จำกัด process ของเกม FiveM (`FiveM_*GTAProcess`) ให้ใช้เฉพาะ P-core ของ CPU Intel แบบ hybrid
เหตุผลและผลวัด: [BENCHMARK.md ข้อ 7](../../BENCHMARK.md#7-cpu-ไฟ-ความเร็ว-อุณหภูมิ) · คู่มือ: [docs/GUIDE.md ข้อ 4](../../docs/GUIDE.md#4-ล็อกเกมให้ใช้-p-core-cpu-intel-รุ่น-12-14)

> ⚠️ **ฮาร์ดโค้ดสำหรับ i7-14700F** — mask `0xFFFF` = thread 0–15 (P-core ทั้ง 8 ตัว + hyper-threading) CPU อื่นต้องแก้ค่า `$PCoreMask` ก่อนใช้ ถ้าใส่ผิดเกมจะใช้ E-core หรือใช้คอร์น้อยเกินไป
> สถานะ: **ทดลอง** ใช้งานได้บนเครื่องเดียวที่ทดสอบ ยังไม่ได้ทำให้ทั่วไปหรือเก็บกวาดโค้ด

| ไฟล์ | ทำอะไร |
|---|---|
| `FiveM-PCoreLock.ps1` | ล็อกครั้งเดียวแล้วจบ ถ้าเกมยังไม่เปิดจะรอ (เช็คทุก 3 วินาที สูงสุด 10 นาที) เจอแล้วล็อกและปิดตัวเอง ใส่ `-Launch` เพื่อเปิด FiveM ให้ด้วย |
| `FiveM-PCoreLock-UI.ps1` | หน้าต่างเล็ก ๆ มีปุ่มเปิด/ปิดการล็อก และปุ่มเปิด FiveM · สถานะอัปเดตเมื่อคลิกกลับมาที่หน้าต่าง ปิดหน้าต่างแล้วไม่มีอะไรค้างเบื้องหลัง |

## วิธีใช้

```powershell
# ล็อกเกมที่เปิดอยู่ (หรือรอจนเกมเปิด)
pwsh -NoProfile -ExecutionPolicy Bypass -File .\FiveM-PCoreLock.ps1

# หน้าต่างสลับเปิด/ปิด (ต้องใช้ Windows PowerShell 5.1 + -STA)
powershell -NoProfile -STA -ExecutionPolicy Bypass -File .\FiveM-PCoreLock-UI.ps1
```

- ไม่ต้องใช้สิทธิ์ Administrator (ตั้ง affinity ของโปรเซสที่เป็นของผู้ใช้เอง)
- มีผลถึงปิดเกม ไม่ได้แก้ไฟล์ของ FiveM หรือ Windows
- เขียน log ไว้ที่ `FiveM-PCoreLock.log` ข้างสคริปต์
- `FiveM-PCoreLock-UI.ps1` บันทึกเป็น UTF-8 แบบมี BOM เพื่อให้ Windows PowerShell 5.1 อ่านภาษาไทยถูก

## เอาออก

ลบโฟลเดอร์นี้ (และ shortcut ถ้าสร้างไว้) ไม่มีอะไรลงทะเบียนไว้ในระบบ
