# Tekla MCP Server

เชื่อม **Claude Desktop** และ **Claude Code** เข้ากับ **Tekla Structures 2026** ผ่าน Tekla Open API
ให้ Claude ค้นหา อ่านข้อมูล สรุปปริมาณ ส่งออกตาราง และสร้าง/แก้ไขชิ้นงานในโมเดลได้ โดยการสร้างและแก้ไขทำทันที ส่วนการลบต้องให้ผู้ใช้อนุมัติก่อน

- 79 tools: อ่านอย่างเดียว 30 ตัว (รวม validate, clash check, รายการ drawing, export IFC/NC/SKP/PDF/DWG/DXF/PNG, จับภาพ model view), เปลี่ยนโมเดล/drawing 49 ตัว (รวมติดตั้ง drawing template และสร้าง drawing ลำดับผูกเหล็ก) รวม `tekla_batch_execute` (รายละเอียดใน [TOOLS.md](TOOLS.md))
- กฎความปลอดภัย: [SAFETY.md](SAFETY.md)
- หน่วย: ความยาว mm, น้ำหนัก kg, มุม องศา; พิกัดเป็น global เสมอ

## ความต้องการของระบบ

| รายการ | ต้องมี |
|---|---|
| Windows | 10/11 แบบ 64-bit |
| .NET Framework | 4.8 ขึ้นไป (Windows 10/11 มีอยู่แล้ว) |
| Tekla Structures | 2026 (ทดสอบกับ 2026 SP6.1, environment SE_Asia) |
| Claude | Claude Desktop และ/หรือ Claude Code |

ตัวติดตั้งไม่มี DLL ของ Tekla/Trimble โปรแกรมโหลดจาก Tekla ที่ติดตั้งในเครื่องตอนทำงาน

## ติดตั้ง

1. ดาวน์โหลด `TeklaMcp-Setup-<version>.exe` แล้วดับเบิลคลิก
2. Windows อาจขึ้นหน้าจอ SmartScreen ("Windows protected your PC") เพราะไฟล์ยังไม่มี code-signing certificate
   ให้กด **More info → Run anyway**
3. เลือกตัวเลือก:
   - ☑ **Register with Claude Desktop** (ค่าเริ่มต้น)
   - ☐ **Register with Claude Code** ต้องมีคำสั่ง `claude` ในเครื่อง
   - ☐ **Read-only mode** ปิดทุก tool ที่เปลี่ยนโมเดล
   - ☑ **Add the Thai rebar grades SD40 and SR24** (ค่าเริ่มต้น) เพิ่มเหล็ก SR24 (RB6–RB25) และ SD40 (DB10–DB32) แบบ main และ tie/stirrup รวม 26 แถว ลงใน rebar catalog ของ SE_Asia (`C:\ProgramData\Trimble\Tekla Structures\2026.0\Environments\SE_Asia\General\profil\rebar_database.inp`)
     - เพิ่มเฉพาะแถวที่ยังไม่มี (เทียบเกรด + ขนาด + usage) แถวที่มีอยู่แล้วแต่ค่าต่างกันจะไม่ถูกแก้
     - ไฟล์นี้เป็นของ Tekla (ผู้ใช้ทั่วไปอ่านได้อย่างเดียว) จึงขึ้นหน้าต่าง UAC ขอสิทธิ์ admin เฉพาะเมื่อต้องเพิ่มแถว ถ้ามีครบแล้วจะไม่ถาม
     - สำรองไฟล์เดิมไว้ข้างกันเป็น `rebar_database.inp.TeklaMcp-backup-<วันเวลา>`
     - ถ้าไม่ได้สิทธิ์ admin จะแจ้งให้รันคำสั่ง `--rebar-grades add` เองภายหลัง
     - ติดตั้งแบบเงียบ (`/VERYSILENT`) จะไม่ขึ้น UAC: เพิ่มแถวให้เฉพาะเมื่อตัวติดตั้งรันด้วยสิทธิ์ admin อยู่แล้ว ถ้าไม่ใช่จะเขียนคำสั่งไว้ใน log ของตัวติดตั้งให้รันเองภายหลัง (ปิดตัวเลือกนี้ด้วย `/MERGETASKS="!rebargrades"`)
     - ต้องปิดแล้วเปิด Tekla ใหม่ catalog ใหม่จึงจะถูกโหลด
4. ติดตั้งแบบรายผู้ใช้ ไม่ต้องใช้สิทธิ์ admin (ยกเว้นตัวเลือกเหล็ก SD40 / SR24 ข้างบน) ไฟล์อยู่ที่ `%LOCALAPPDATA%\Programs\TeklaMcp\`
5. **Quit Claude Desktop จากไอคอนใน tray** แล้วเปิดใหม่ (แค่ปิดหน้าต่างไม่พอ)

ตอนลงทะเบียน โปรแกรมจะสำรองไฟล์ `claude_desktop_config.json` เดิมไว้เป็น `claude_desktop_config.json.bak-<วันเวลา>` และเพิ่มเฉพาะ entry `tekla` ส่วน MCP server อื่นยังอยู่ครบ

## ตรวจว่าใช้งานได้

1. เปิด Tekla Structures 2026 และเปิดโมเดล
2. ในแชต Claude พิมพ์: `ใช้ tekla_status`
3. ถ้ามีปัญหา เปิด PowerShell แล้วรัน

```powershell
& "$env:LOCALAPPDATA\Programs\TeklaMcp\TeklaMcp.exe" --doctor
```

`--doctor` ตรวจ: Windows 64-bit, .NET 4.8, การติดตั้ง Tekla 2026, การเชื่อมต่อ Open API, ไฟล์ settings, และ entry ใน config ของ Claude Desktop / Claude Code

## ตัวอย่างคำสั่งในแชต

อ่านข้อมูล (ไม่เปลี่ยนโมเดล):
- "ตรวจ numbering และ assembly ของโมเดล"
- "ทำ clash check ชิ้นที่เลือก"
- "สรุปปริมาณคอนกรีตแยกตาม profile และ material"
- "สรุปเหล็กเสริมแยกตามขนาด น้ำหนักรวมเท่าไร"
- "ส่งออก BOQ เป็น Excel ชื่อ boq_tower_a.xlsx"
- "ชิ้นที่เลือกอยู่ใน Tekla ตอนนี้มีอะไรบ้าง"
- "เลือกคานทุกตัวที่เป็น WF400X200X8X13 ใน Tekla"
- "รัน report Material List"

เปลี่ยนโมเดล (สร้าง / แก้ทำทันที ส่วนการลบ Claude จะแสดงรายการแล้วรอให้คุณอนุมัติ):
- "สร้างคาน WF400X200X8X13 SS400 จาก (0,0,3000) ถึง (6000,0,3000)"
- "เปลี่ยน class ของชิ้นที่เลือกเป็น 5"
- "ลบชิ้นที่เลือก" → preview จะแสดงรายการทุกชิ้นที่จะถูกลบ รวม bolt/weld/rebar ที่ติดอยู่
- "save โมเดล"
- "ทำ drawing ลำดับผูกเหล็กของฐาน F1 พร้อม front view, รูปตัดที่ x = 6000, มิติความกว้าง และ mark เหล็กทุกชุดในรูปตัด" → Claude รวมเป็น `tekla_batch_execute` ชุดเดียว (เรียกครั้งเดียว ไม่ต้องอนุมัติ)
- "ใส่เหล็ก U ให้ฐานรากที่เลือกทุกตัว" → `tekla_create_footing_rebar` กับ `father_part_guids` (สูงสุด 50 ฐานต่อคำสั่ง)

## การอนุมัติก่อนเปลี่ยนโมเดล

การสร้าง / แก้ / ย้าย ทำใน 1 ครั้ง ไม่ถามยืนยัน การลบ (`tekla_delete_*`, ลบ view, batch ที่มีขั้นลบ) ทำงาน 2 ขั้น ถ้าตั้ง `confirmWrites` = `true` ทุกการเปลี่ยนแปลงทำงาน 2 ขั้น:
1. **preview**: Claude ส่งคำขอแบบ preview → ได้รายการสิ่งที่จะเปลี่ยน + `confirm_token` โมเดลยังไม่เปลี่ยน
2. **apply**: ทำเมื่อคุณพิมพ์อนุมัติในแชตเท่านั้น ต้องใช้ token เดิม และ argument ต้องเหมือนตอน preview ทุกตัว

หลัง apply โปรแกรม commit แล้วอ่านค่ากลับจากโมเดลมาเทียบกับที่ขอ ถ้าไม่ตรงจะแจ้งใน `verification`
**Open API ไม่มี undo** ให้ save โมเดลก่อนเปลี่ยนแปลงจำนวนมาก (มีคำเตือนอัตโนมัติเมื่อเกิน 50 ชิ้น)

## ตั้งค่า (`%LOCALAPPDATA%\TeklaMcp\settings.json`)

ไม่มีไฟล์ = ใช้ค่าเริ่มต้น แก้แล้วต้อง restart Claude

```json
{
  "readOnly": false,
  "confirmWrites": false,
  "logLevel": "info",
  "teklaTimeoutSeconds": 60,
  "confirmTokenMinutes": 10,
  "exportDir": "C:\\Users\\<ชื่อ>\\Documents\\TeklaMcp\\exports",
  "allowedExportDirs": ["D:\\Jobs"]
}
```

| key | ความหมาย |
|---|---|
| `readOnly` | `true` = ปฏิเสธทุก tool ที่เปลี่ยนโมเดล (ตั้งได้ด้วย `--readonly on` / `--readonly off`) |
| `confirmWrites` | `true` = ทุกการเปลี่ยนแปลงต้อง preview และอนุมัติ ค่าเริ่มต้น `false` = อนุมัติเฉพาะการลบ |
| `logLevel` | `debug` / `info` / `warning` / `error` |
| `teklaTimeoutSeconds` | เวลาสูงสุดต่อ 1 คำสั่ง Tekla (วินาที) โมเดลใหญ่อาจต้องเพิ่ม |
| `confirmTokenMinutes` | อายุของ `confirm_token` (นาที) |
| `exportDir` | โฟลเดอร์เริ่มต้นของไฟล์ที่ export (ไม่เขียนทับไฟล์เดิม) ยกเว้น `tekla_run_report` ที่เริ่มต้นที่โฟลเดอร์ `Reports` ของโมเดล |
| `allowedExportDirs` | โฟลเดอร์อื่นที่อนุญาตให้ `output_dir` ใช้ได้ รวมโฟลเดอร์ย่อย (ต้องเป็น path เต็ม) ค่าเริ่มต้นคือไม่มี ส่วน `exportDir` ใช้ได้เสมอ |
| `rebarNameByGradePrefix` | ชื่อเหล็กเริ่มต้นตามคำนำหน้าเกรด เมื่อ `tekla_create_rebar` หรือ `tekla_create_footing_rebar` ไม่ได้ส่ง `name` (คำนำหน้าที่ยาวที่สุดชนะ ไม่สนตัวพิมพ์) ค่าเริ่มต้นคือว่าง ตัวอย่างข้างบนเป็นค่าของผู้ใช้ ไม่ใช่ค่าในโปรแกรม ชื่อที่มีตัวเลข (เช่น `DB12`) จะได้คำเตือนใน preview |

ถ้าไฟล์ settings อ่านไม่ได้ (JSON เสีย) โปรแกรมจะเปิดแบบ read-only เพื่อความปลอดภัย

## คำสั่ง command line

| คำสั่ง | ทำอะไร |
|---|---|
| `TeklaMcp.exe` | เริ่ม MCP server (Claude เรียกเอง ไม่ต้องรันมือ) |
| `TeklaMcp.exe --register desktop\|code\|all` | ลงทะเบียน server `tekla` กับ Claude Desktop / Claude Code |
| `TeklaMcp.exe --unregister desktop\|code\|all` | เอา entry ออก |
| `TeklaMcp.exe --readonly on\|off` | เปิด/ปิดโหมดอ่านอย่างเดียว |
| `TeklaMcp.exe --doctor` | ตรวจปัญหา (รวมว่ามีเหล็ก SD40 / SR24 ใน catalog ของ SE_Asia ครบไหม) |
| `TeklaMcp.exe --rebar-grades check` | ตรวจว่าใน rebar catalog ของ SE_Asia มีเหล็ก SD40 / SR24 ครบ 26 แถวไหม (exit code 0 = ครบ, 3 = ขาด) |
| `TeklaMcp.exe --rebar-grades add` | เพิ่มแถวที่ขาด (ต้องเปิด terminal แบบ Run as administrator) สำรองไฟล์เดิมก่อนเขียน ตรวจซ้ำหลังเขียน |

แถวเหล็กไทยอยู่ในไฟล์ `templates\catalog\rebar_th_sd40_sr24.inp` ข้าง exe (คัดลอกจาก catalog ของผู้ใช้ 2026-12-04, รัศมีดัด main 12d, tie/stirrup 2d) Tekla ใช้ `rebar_database.inp` ไฟล์แรกที่เจอตามลำดับ โฟลเดอร์โมเดล → `XS_PROJECT` → `XS_FIRM` → `XS_PROFDB` โมเดลที่มีไฟล์ของตัวเองจึงไม่เห็นแถวที่เพิ่มใน SE_Asia

Claude Code ลงทะเบียนแบบ user scope (`claude mcp add --scope user tekla -- "<path>\TeklaMcp.exe"`)

## Log

- Log: `%LOCALAPPDATA%\TeklaMcp\logs\`
- Audit log ของทุกการเปลี่ยนโมเดล: `%LOCALAPPDATA%\TeklaMcp\logs\audit-yyyyMM.jsonl` (1 บรรทัดต่อ 1 ครั้ง: เวลา, tool, argument, ผล)

## ถอนการติดตั้ง

Settings → Apps → Installed apps → **Tekla MCP Server** → Uninstall
จะเอา entry `tekla` ออกจาก Claude Desktop (เฉพาะ entry ที่ชี้มาที่ตัวที่ติดตั้งนี้) และ Claude Code (user scope)
ไฟล์ settings และ log ใน `%LOCALAPPDATA%\TeklaMcp\` ยังเก็บไว้ ลบเองได้
แถวเหล็ก SD40 / SR24 ที่เพิ่มใน catalog ของ SE_Asia ไม่ถูกลบ (โมเดลอาจใช้อยู่) ถ้าต้องการเอาออก ให้คืนไฟล์จาก `rebar_database.inp.TeklaMcp-backup-<วันเวลา>`

## แก้ปัญหา

| อาการ | วิธีแก้ |
|---|---|
| Claude ไม่เห็น tool `tekla_*` | Quit Claude Desktop จาก tray แล้วเปิดใหม่; รัน `--doctor` ดูว่ามี entry ใน config |
| `not_connected` | เปิด Tekla Structures 2026 และเปิดโมเดล; โปรแกรมเชื่อมต่อใหม่ให้เองในคำสั่งถัดไป |
| `tekla_timeout` | Tekla ไม่ว่าง (มีหน้าต่าง dialog ค้าง หรือโมเดลใหญ่) ปิด dialog แล้วลองใหม่ หรือเพิ่ม `teklaTimeoutSeconds` ถ้าเป็นคำสั่งเปลี่ยนโมเดล Tekla อาจยังทำอยู่ ให้ตรวจโมเดลก่อนลองใหม่ (สั่งซ้ำอาจได้ชิ้นซ้ำ) |
| `tekla_busy` | มีคำสั่งอื่นใช้ Tekla อยู่จนหมดเวลา คำสั่งนี้**ยังไม่ได้เริ่มและจะไม่รันทีหลัง** รอให้ Tekla ว่างแล้วสั่งใหม่ |
| `read_only` | ตั้ง `readOnly` ไว้ รัน `--readonly off` แล้ว restart Claude |
| `confirm_token_*` | token หมดอายุ ใช้ไปแล้ว หรือ argument เปลี่ยน ให้ Claude ทำ preview ใหม่ |
| Claude Desktop แบบ Microsoft Store | config จริงอยู่ที่ `%LOCALAPPDATA%\Claude-Data\claude_*\claude_desktop_config.json` (โปรแกรมหาให้เอง) |

## ข้อจำกัดที่รู้แล้ว

- แก้ bolt group ด้วย `tekla_modify_objects` ไม่ได้ (เปลี่ยนได้เฉพาะ uda) ให้ลบแล้วสร้างใหม่
- `tekla_create_assembly` ไม่ย้ายชิ้นที่เป็น secondary ของ assembly อื่นอยู่แล้ว (เช่น เชื่อมแบบ shop weld) Tekla ไม่ยอมย้าย โปรแกรมจะแจ้งตั้งแต่ preview
- โมเดลใหญ่: คำสั่งแรกที่อ่าน catalog profile ใช้ราว 13 วินาที (ครั้งต่อไปใช้ cache); สรุปเหล็กเสริมหมื่นเส้นใช้ราว 30 วินาที
- `tekla_clash_check` ได้ 0 clash ไม่ได้แปลว่าไม่มีชิ้นซ้อนกัน Tekla ไม่รายงานคอนกรีตหล่อในที่วัสดุเดียวกันที่ซ้อนกัน (ทดสอบเมื่อเปิด pour management) และไม่รายงานเหล็กที่เข้าไปในคอนกรีตของชิ้นอื่น ใช้ `tekla_validate_model` หาชิ้นงานที่ซ้อนกันแทนได้ ส่วนการตรวจเหล็กรับได้ไม่เกิน 1,000 เส้นต่อครั้ง เพราะถ้ามากกว่านี้ Tekla อาจไม่ตอบสนองหลายนาที
- `tekla_clash_check` ใช้ selection ใน Tekla ระหว่างตรวจ (คืน selection เดิมให้หลังตรวจ) และหยุดเมื่อเกิน `teklaTimeoutSeconds` - 5 วินาที
- Drawing ไม่มี GUID ใน Open API จึงอ้างด้วย `drawing_id` = "ชนิด|mark|เวลาสร้าง" จาก `tekla_list_drawings`
- ถ้าสร้าง view โดยส่งชื่อ view settings ให้ Open API ไปพร้อมกัน view จะไม่ได้ view filter และ object level settings ไปด้วย โปรแกรมจึงสร้าง view ก่อน แล้วค่อยโหลด settings ใส่ view นั้น (`tekla_create_drawing_view`, `tekla_modify_drawing_view`, `tekla_create_sequence_drawing`) API อ่านค่า filter กลับมาไม่ได้ ผลลัพธ์จึงแสดงแค่จำนวนเหล็กในแต่ละ view และสีของเหล็ก (`rebar_shown`)
- `tekla_deploy_drawing_template` คัดลอก drawing template ที่มากับโปรแกรม (`templates\drawing\<ชื่อ>`) ลงโฟลเดอร์ `attributes` และ `templates` ของโมเดล ไฟล์ที่มีอยู่แล้วจะถูกข้าม ไม่เขียนทับ รายละเอียดของ template `REBAR_sequence` อยู่ใน `templates\drawing\REBAR_sequence\README.md`
  - ⚠️ ถ้าคัดลอกไฟล์ลงโมเดลที่เปิดอยู่ Tekla จะยังไม่ใช้ไฟล์ทั้งหมดจนกว่าจะเปิดโมเดลใหม่ (save → ปิด → เปิด) ทดสอบ 2026-12-04: drawing ที่ทำทันทีหลัง deploy ได้เหล็กแดงทุกเส้น หลังเปิดโมเดลใหม่ได้น้ำเงิน + แดง ผล apply จึงมี `reopen_required`
  - `tekla_create_sequence_drawing` ตรวจสีเหล็กตามลำดับ (`rebar_by_step`): ถ้า view ของขั้น N แสดงเหล็กขั้นหลัง หรือเหล็กขั้นปัจจุบันกับขั้นก่อนหน้ามีสีเดียวกัน จะรายงานเป็น mismatch (มักเกิดเพราะยังไม่ได้เปิดโมเดลใหม่หลัง deploy)
- ขนาด view และการวาง view: Tekla ให้ขนาดจริงของ view เฉพาะตอน drawing เปิดอยู่ โปรแกรมจึงเปิด drawing แบบไม่แสดงบนจอเพื่ออ่าน (ใช้เวลาเพิ่มราว 1–4 วินาที) แล้วปิดโดยไม่ save ผลอยู่ใน `width_mm`, `height_mm`, `frame_mm` และ `layout` (`tekla_get_drawing`, `tekla_get_drawing_objects`, สร้าง/แก้ view, จัด view, ใส่ mark อัตโนมัติ) `layout.warnings` เตือน view ที่ซ้อนกันหรือล้นแผ่น
  - ตาราง layout (เช่น REBAR BENDING SCHEDULE) ไม่มีใน Open API (ไม่มี class ของตาราง มีแค่ `LayoutAttributes.InternalTableLayoutId`) จึงตรวจ view ที่ทับตารางไม่ได้ ต้องดูจากภาพ (`tekla_export_drawings format: "png"`)
- `tekla_add_drawing_marks` ไม่ส่งจุด + `unmarked_rebar: true`: ใส่ mark ให้เหล็กทุกชุดใน view ที่ยังไม่มี mark (สูงสุด 100) เส้นชี้เริ่มที่เหล็กเส้นกลางที่อยู่ใน view; Tekla บอกขนาด mark ได้หลังใส่แล้วเท่านั้น โปรแกรมจึงใส่ mark ก่อน อ่านขนาดจริง แล้วย้ายไปเรียงเป็นแถวตั้งข้างกรอบ view (`mark_side` right/left, ห่างกัน `mark_gap_mm` มม. บนกระดาษ ค่าเริ่มต้น 5) เรียงบนลงล่างตามความสูงของจุดเริ่มเส้นชี้ เส้นชี้จึงไม่ตัดกันในกรณีทั่วไป mark ที่มีรูปดัดเหล็กใหญ่ (ราว 53 x 30 มม. บนกระดาษ) แถวจึงอาจยาวเกิน view และทับ view อื่น ซึ่งจะอยู่ใน `layout.warnings`
  - mark ว่าง (ไม่มีข้อความ เช่น MOS-None ของขั้นก่อนใน view ลำดับ หรือ mark เริ่มต้นของ front view) ไม่นับเป็น mark: `tekla_check_drawing_marks` แยกเป็น `only_empty_marks` / `empty_marks` และ `tekla_add_drawing_marks` ข้ามชิ้นเหล่านี้ เว้นแต่ส่ง `mark_empty_marked: true`
  - mark ที่ใส่ผ่าน Open API เป็น associative note ไม่ใช่ reinforcement mark ของ Tekla และ `attributes` โหลดไฟล์ `<ชื่อ>.note` ไม่ใช่ `.rm` จึงใช้ `MOS` ไม่ได้ (spike S22, 2026-12-05) ถ้าต้องการ reinforcement mark แบบ MOS ให้โหลด view settings `MOS_marks` (template `REBAR_sequence`) ใส่ view: `tekla_modify_drawing_view` `set: {view_attributes: "MOS_marks", scale: <scale ของ view>}` หรือ `view_attributes: "MOS_marks"` + `scale` ใน `tekla_create_drawing_view` แล้ว Tekla จะใส่ mark ของตัวเองให้เหล็กทุกชุดใน view นั้นและจัดตำแหน่งเอง ไฟล์นี้มี scale 1:20 จึงควรส่ง scale ไปด้วย
- front view ของ cast unit อาจหมุน (ฐานรากแสดงแกน z ตามแนวนอน) จึงควรส่งตำแหน่งเป็นพิกัดโมเดล: `start_model_mm` / `end_model_mm` ของรูปตัดใน `tekla_create_drawing_view`, `points_model_mm` และ `direction_model` ใน `tekla_add_drawing_dimensions` (ทิศที่ขนานกับแนวจุดวัดจะถูกปฏิเสธตั้งแต่ preview)
- เมื่อ Tekla ไม่ยอมสร้าง drawing จะไม่บอกเหตุผล `tekla_create_drawing` จึงแสดง drawing ที่มีอยู่แล้วซึ่งเป็นชนิดเดียวกันและ mark เดียวกัน (เช่น drawing ที่มีสถานะ `DrawingWasCloned`) ว่าเป็นสาเหตุที่เป็นไปได้ แต่เป็นการเดา
- `tekla_run_numbering` ไม่มี API ตรง จึงเขียน macro ชั่วคราวลงโฟลเดอร์ `XS_MACRO_DIRECTORY\modeling` แล้วลบทิ้งหลังรัน
- Export IFC (2x3 / 4 / 4.3) และ NC (DSTV) เขียนลงโฟลเดอร์ใหม่ใน `exportDir` หรือ `output_dir` ทุกครั้ง (ไม่เขียนทับ)
- `output_dir` ใช้ได้เฉพาะ `exportDir` และโฟลเดอร์ใน `allowedExportDirs` (รวมโฟลเดอร์ย่อย) โปรแกรมไม่ได้ตรวจ junction ในโฟลเดอร์ที่อนุญาต
- Export SketchUp (`tekla_export_skp`) ไม่มี API จึงใช้ `ExportSketchUp.exe` ของ Tekla ผ่าน argument ที่ไม่มีเอกสาร เวอร์ชันถัดไปของ Tekla อาจเปลี่ยนได้
  - ระบุรูปแบบ SketchUp 2021 ให้โปรแกรมของ Tekla แต่ยังไม่ได้ลองเปิดไฟล์ใน SketchUp
  - `selection=true` ส่งออกเฉพาะที่เลือก ถ้าเปิด `rebar` โปรแกรมจะเพิ่มเหล็กของชิ้นงานเข้าไปในการเลือกชั่วคราวแล้วคืนให้ ส่วน bolt, weld, surface treatment และ pour ต้องเลือกเอง
  - รับเหล็กไม่เกิน 1,000 เส้น (วัดได้ 990 เส้นใช้ราว 32 วินาที ไฟล์ 19 MB; เวลาและขนาดขึ้นกับรูปร่างเหล็ก)
  - หลังส่งออกจะอ่านไฟล์กลับมาตรวจว่ามีชิ้นงานและรายการเหล็กครบ แต่ไม่ได้ตรวจรูปทรง ตำแหน่ง และวัตถุชนิดอื่น
  - ถ้าเลือก assembly, cast unit หรือ component จะรวมชิ้นงานข้างในด้วย และเมื่อเปิด `rebar` จะรวมเหล็กของชิ้นงานเหล่านั้น
  - ส่งออกได้ครั้งละ 1 คำสั่ง แม้เปิด Claude หลายโปรแกรม ถ้าหน้าต่าง SketchUp export ของ Tekla เปิดค้าง ต้องปิดก่อน
  - ถ้านานเกิน 300 วินาทีจะแจ้ง `still_running` โดยไม่ปิดโปรแกรมส่งออก อย่าสั่งซ้ำและอย่าปิด Claude เพราะการเลือกใน Tekla จะถูกคืนเมื่อส่งออกเสร็จ
- Export drawing เป็น PDF / DWG / DXF (`tekla_export_drawings`, ครั้งละ 1–5 แผ่น): Open API ทำไม่ได้ จึงสั่งผ่าน Document manager ของ Tekla ด้วย macro ชั่วคราว
  - ระหว่าง export หน้าต่าง Document manager / Print / Export ของ Tekla จะเปิดขึ้นชั่วครู่แล้วปิดเอง และจะจำโฟลเดอร์/ตัวเลือกล่าสุดไว้
  - ห้ามเปิด drawing ค้างใน editor; โปรแกรมสลับ Document manager ไปหมวด "All drawings" และตรวจชื่อไฟล์กับ plot file name ของ drawing ทุกครั้ง ถ้าแถวที่เลือกเป็นแผ่นอื่น (เช่น list ถูก sort ไว้) จะลบไฟล์นั้นแล้วลองแถวถัดไป (สูงสุด 10 แถวต่อแผ่น)
  - โปรแกรมตรวจเวอร์ชันไฟล์เทียบกับ `settings` ถ้าไม่ตรงจะแจ้งว่าไม่สำเร็จแต่เก็บไฟล์ไว้ ส่วน layer และตัวเลือกอื่นตรวจไม่ได้ (ดู `settings_check`)
  - `settings` เลือกไฟล์ตั้งค่า DWG/DXF (`*.dwgsetting`) ได้ และรองรับ prefix/suffix ของไฟล์นั้น ควรระบุทุกครั้ง เพราะถ้าไม่ระบุ Tekla จะใช้ค่าล่าสุด และถ้าค่านั้นมี prefix/suffix โปรแกรมจะหาไฟล์ไม่เจอและลบทิ้ง
  - license Educational ใส่ลายน้ำใน PDF
  - `format: "png"` ส่งออก PDF แล้วแปลงทุกหน้าเป็น PNG ด้วยตัวแปลง PDF ของ Windows (`image_width_px` ค่าเริ่มต้น 2000) และส่งภาพกลับให้ Claude ดูได้ไม่เกิน 5 ภาพ (`include_images: false` ถ้าไม่ต้องการ) PDF ยังเก็บไว้
- `tekla_capture_model_view` จับภาพ view ของโมเดลที่เปิดอยู่บนจอ (มุมมองและ zoom ตามที่ผู้ใช้ตั้งไว้) แล้วส่งภาพกลับให้ Claude ไม่มี Open API จึงใช้การจับภาพหน้าต่างของ Windows; หน้าต่าง Tekla ต้องไม่ถูกย่อ ไม่แก้อะไรใน Tekla; `folder_name` บันทึก PNG ลงโฟลเดอร์ใหม่ด้วย
- `tekla_batch_execute`: รวมคำสั่งแก้โมเดลได้ถึง 100 ขั้นในการเรียกครั้งเดียว (มีขั้นลบจึงต้องอนุมัติ 1 ครั้ง) ขั้นหลังอ้าง object ที่ขั้นก่อนสร้างได้ด้วย `{{stepN.guid}}` หรือ `{{stepN.guids[K]}}` (ขั้นที่อ้างจะถูกตรวจแค่ argument ตอน preview และตรวจเต็มตอน apply) ถ้าขั้นใดล้มตอน apply จะหยุดทันที ขั้นที่ทำไปแล้วไม่ถูก undo
  - preview แบบสั้นเป็นค่าเริ่มต้น: นับของที่จะสร้างตาม tool / ชนิด / ชื่อ และยังแสดงทุกชิ้นที่จะถูกลบ (รวมของที่ติดอยู่) ใส่ `detail: true` ถ้าต้องการ preview เต็มของทุกขั้น (ค่า `detail` ตอน apply ต้องเหมือนตอน preview)
  - ขั้นแก้ drawing ใส่ใน batch ได้: สร้าง drawing / sequence drawing, สร้างและแก้ view (ลบ view ไม่ได้), มิติ, mark, แก้ object ใน drawing, จัด view (ลบ drawing และลบ object ใน drawing ใส่ไม่ได้) ขั้นหลังอ้าง `{{stepN.drawing_id}}` และ `{{stepN.view_key}}` ได้
- Rebar set (`tekla_create_rebar` kind=set) ตรวจหลัง apply จากรูปเหล็กจริงเทียบกับ solid ของชิ้นแม่: cover แบบมีเครื่องหมาย (ด้านข้างและขาขอ = ระยะ − รัศมีเหล็ก, ปลายเหล็กตรง = ระยะปลายถึงผิว) ต่ำกว่า cover ที่สั่ง หรือมีจุดอยู่นอกทุกชิ้น → `verification.ok` = false (`geometry_check` บอกจุดและหน้าที่ต่ำสุด) `tekla_create_rebar_end_detail` ตรวจแบบเดียวกันหลัง apply
  - `end_cover` (`start_mm`, `end_mm`, `start_type`/`end_type` = `bar_end` | `hook_leg`) ใช้ได้กับ set ที่มี leg face เดียว: โปรแกรมเลื่อนขอบ contour เป็น ผิว − cover (ปลายตรง) หรือ ผิว − (cover + d/2) (ขาขอที่จะใส่ภายหลัง) d = เส้นผ่านศูนย์กลางจริงจาก catalog; รองรับเฉพาะชิ้นที่ปลายตั้งฉากกับเหล็ก
  - preview ทำนายจำนวนเหล็กของ zone `target` (zone เดียว 100 % relative, offset exact) และเตือนเมื่อระยะจริงมากกว่าที่สั่ง (Tekla เพิ่มช่องเมื่อเศษของ span/s ≥ 0.1) และเตือนเมื่อปลอกงอไม่ได้ (W < 2R + d)
  - `tekla_create_rebar_end_detail`: เตือนเมื่อ `custom_hook` ใช้รัศมีไม่ตรงกับ catalog (spike S18: ขอทั้งสองปลายรัศมีอื่นได้ shape 99 ตาราง A/B/C ว่าง; รัศมี = รัศมีของ set หรือ `hook_90_degrees` ได้ shape 21) และหลัง apply ถ้าเหล็กไม่เปลี่ยนเลย (เส้น curve ไม่ตัดเหล็ก) จะแจ้ง ok:false
  - รัศมีดัดใช้แถว tie/stirrup ของ catalog เป็นค่าเริ่มต้น (SD40 20: R 40) ใส่ `usage: "main"` ถ้าต้องการแถว main (R 240) ผลแสดงใน `bend_radius_usage`
  - `tekla_create_footing_rebar`: เหล็ก U ของฐานราก (กล่องที่ผิวตั้งฉากแกน global) ชั้นล่างและชั้นบน ชั้นละ 2 แนว = rebar set 4 ชุด + end detail 8 ตัว (`custom_hook` +90° ทั้งสองปลาย) แนวนอก cover c แนวใน c + d `outer_direction` เลือกทิศของแนวนอก ส่วน cover, R, spacing, ระยะ modifier จากปลาย (`modifier_inset_mm`) ต้องส่งเอง ความยาวขอ ล่าง = (Zt − c) − (z + R + d/2) บน = (z − R − d/2) − (Zb + c) preview เตือนการชนที่คาดไว้ (ขาบนและล่างอยู่แนวเดียวกัน, ส่วนงอของแนวนอกชนเหล็กริมของแนวใน) apply หยุดที่ขั้นแรกที่ล้มและบอกของที่สร้างไปแล้ว และตรวจว่าเหล็กทุกเส้นมี cover ≥ c ชิ้นที่ไม่ใช่คอนกรีตถูกปฏิเสธ ถ้าส่ง `min_hook_length_mm` preview จะเตือนแนวที่ขาขอสั้นกว่าค่านั้น (ไม่มีค่าเริ่มต้น)
  - `tekla_set_rebar_set_covers`: ตั้ง UDA ของ "Concrete covers for rebar sets" ของชิ้นคอนกรีต (`__CovThick*` จาก `objects_rebar_set.inp`) `global` ใช้ top/bottom/sides, `local` ใช้ top/bottom/front/back/start/end rebar set ของชิ้นปรับตามทันที (leg face แบบ from concrete cover ใช้ค่านี้ และปลายเหล็กตามค่านี้ทุกแบบ ตาม spike S19) ค่าที่ไม่ส่งจะคงเดิม ⚠️ Tekla ตัดเหล็กที่ศูนย์กลางใกล้ผิวกว่า cover + d/2 ทิ้ง (ทดสอบ: sides 55 บนฐานที่เหล็กริมห่างผิว 61 ทำให้ 9 → 7 เส้น) preview จึงเตือน และ apply รายงานจำนวนเหล็กก่อน/หลังของทุก set
  - `tekla_create_column`: เสาคอนกรีตแนวดิ่งส่ง `size_x_mm` + `size_y_mm` แทน profile ได้ (ขนาดตามแกน X และ Y, ศูนย์กลางที่จุดฐาน) หลัง apply ตรวจขนาดและศูนย์กลางจาก solid
  - `tekla_list_catalog kind=rebar` และ `tekla_get_rebar_details` คืน `actual_diameter_mm` (SD40: 10→12, 12→14, 16→18, 20→22, 25→29, 28→32, 32→36) และ shape code ของเหล็ก (`shape_codes`, `shape_code`)
- แก้ตามรายงาน 0.4.2 (`Tekla MCP report.md`, 2026-12-05, ทดสอบบน Rebar-from-MCP ด้วย `tests\integration\report-fixes.ps1` และ `report-fixes2.ps1`):
  - view แบบกำหนดทิศมอง: `tekla_create_drawing_view` kind `model` + `look_direction_model` (เช่น `[0, 0, -1]` = plan) + กล่องในพิกัดโมเดล ใช้ได้ทั้ง GA และ cast unit; section บอกทิศมอง (`look_direction_model`) และอ่านความลึกกลับ (`depth_up_mm` / `depth_down_mm`)
  - view settings ที่มี `size_mode 1` (เช่น `step_N` ของ REBAR_sequence) ทำให้ section / model view ยาวเต็มชิ้นงาน ความลึกที่ขอหายไป และ Open API ตั้งค่านี้ไม่ได้ preview จะเตือน ใช้ `MOS_marks` (size_mode 0) แทน
  - drawing settings `general` / `general_vertical` (template REBAR_sequence): front, top และ section ไม่มี 3D view ใช้ `MOS_marks`; `general_vertical` สำหรับฐานรากหรือเสาที่โมเดลเป็นคานแนวดิ่ง
  - `tekla_open_drawing` `show: false` = drawing session: tool แก้ drawing ทำงานในใบที่เปิดอยู่ ปิดด้วย `tekla_close_drawing` (`save: true`)
  - `tekla_check_drawing_marks`: `marked_sets` / `unmarked_sets` ต่อ view และ `spacing_differs` เมื่อเลขหลัง "@" ใน mark ต่างจากระยะจริงของเหล็ก (MOS แสดงระยะเป้าหมาย)
  - `tekla_create_footing_rebar` เตือนเมื่อมีชิ้นงาน (ตอม่อ) ตั้งบนผิวบนของฐาน: กรณีนี้ Tekla วาง set ชั้นบนชุดหนึ่งไว้ด้านนอกของ leg face (เหนือฐาน) ทุก rebar set ที่สร้างจะตรวจหลังสร้าง ถ้าไม่มีเหล็กอยู่ในชิ้นแม่เลยจะกลับด้าน leg face ให้ครั้งเดียวและแจ้งเตือน
  - `tekla_set_rebar_set_covers` preview แสดง set ที่ leg face วางจากผิว leg face (`rebar_sets_with_fixed_leg_faces`) ซึ่งจะไม่ขยับตาม cover ใหม่ (ขยับแค่ปลายเหล็ก)
  - ปลอก 4 ด้าน: Tekla วางขาแรกและขาสุดท้ายชิดผิวกว่าที่ขอราว d/2 (ทดสอบ SD40 10, d จริง 12: ขาด 6 mm) โปรแกรมวัดแล้วแก้ offset (46 แทน 40) ผลอ่านกลับ cover 40 ทุกด้าน
  - `tekla_check_rebar` รับ cover ขั้นต่ำแยก top / bottom / side และคืน `cover_by_direction_mm`; `tekla_get_report_properties` ของ rebar set คืน `from_bars` (COG_X/Y/Z คำนวณจากเส้นศูนย์กลางเหล็ก เพราะ Tekla ไม่ให้ทั้ง set และเหล็กลูก)
  - `tekla_create_rebar` preview เตือนเมื่อ set ใหม่ซ้ำกับ set เดิมในชิ้นเดียวกัน; `tekla_copy_objects` คืนคู่ต้นฉบับ / สำเนา พร้อม rebar set ที่ติดไป
  - `tekla_batch_execute` `clash_check_after: true`: ตรวจ clash ของที่สร้างกับชิ้นงานรอบ ๆ (`tekla_clash_check` `with_neighbour_parts`) Tekla ตรวจเฉพาะของที่เลือกด้วยกันเอง และเพิ่มเหล็กเสริมรอบ ๆ ด้วย (นับรวมในขีดจำกัด 1000 เส้น)
  - ทำไม่ได้ด้วย Open API: ตารางใน layout (ไม่มี class), export drawing โดยตรง (ใช้ Document manager แทน), ใส่ reinforcement mark (mark ที่ใส่เป็น associative note), ตั้ง size mode ของ view
- แก้ตามรายงาน 0.4.5 (`รายงานถึงผู้พัฒนา Tekla MCP ข้อที่ควรแก้ (0.4.5)`, ทดสอบด้วย `tests\integration\report045.ps1`):
  - `tekla_create_rebar` / `tekla_create_rebar_set_addition`: `leg_faces[].offset_type` = `from_concrete_cover` ให้ขาเหล็กตาม cover ของชิ้น (`tekla_set_rebar_set_covers`) + `additional_offset_mm` แบบเดียวกับใน Tekla; `cover_mm` ไม่บังคับ (ใช้ตรวจเท่านั้น) preview คาด cover จาก cover ของชิ้นแบบ global (ไม่มีค่า = 25 ของ Tekla) ค่าเริ่มต้นยังเป็น `from_legface_bar_edge` เหมือนเดิม
  - cover เกิน 4–5.5 mm ที่ขาแรกและขาสุดท้ายของปลอกเปิด: สาเหตุคือการวัด cover ของโปรแกรมเอง (ปลายตรงของขาถัดไปซึ่งยื่นถึงผิวนั้นถูกนับเป็นขาของผิวนั้น จึงอ่านได้น้อยไป d/2 แล้วโปรแกรม "ชดเชย" AdditonalOffset เพิ่ม d/2) แก้แล้ว: วัดเฉพาะช่วงเหล็กที่ขนานกับผิว ขาทุกขาอยู่ที่ cover ที่ขอทั้งก่อนและหลังใส่ขอ 135° และเหล็กหลักที่ cover + d ไม่ชนปลอก
  - `tekla_create_rebar_end_detail`: วัด cover ของทุกขาก่อนและหลังใส่ขอ (`leg_cover_check`) ถ้ามีขาเลื่อน (หลังแก้การวัดยังไม่พบ) จะถูกตั้งกลับให้ได้ cover เดิม เมื่อ `bars_affected` เป็น `all_bars`
  - `tekla_get_rebar_details` รับ `guids` (1-100) คืน `items` + `not_found`; `father_part_guid` ของ set ที่สร้างจาก UI อ่านจากเหล็กลูก
  - `tekla_find_objects`: แถว rebar / rebar set มี `father_guid` และ `bounding_box_mm`; `father_part_guids` คืนเฉพาะเหล็กของชิ้นที่ระบุ (ค่าเริ่มต้น types `rebar_set`)
  - `tekla_clash_check`: `same_father` ต่อคู่, `summary.by_pair` นับตามชนิด/class/ชื่อของสองฝั่ง, `summary_only`, `auto_split` แบ่งรอบละไม่เกิน 1000 เส้น (ชิ้นที่ชนกันอยู่รอบเดียวกันถ้าใส่ได้ คู่ที่แยกรอบอยู่ใน `auto_split.pairs_not_checked_together`) หยุดเมื่อถึงเวลาที่กำหนด

## Build จาก source

ต้องมี .NET SDK (ทดสอบกับ 10.0.404) และ Inno Setup 6

```powershell
powershell -ExecutionPolicy Bypass -File build.ps1 -Installer
```

ได้ `src\TeklaMcp\bin\Release\net48\TeklaMcp.exe` และ `dist\TeklaMcp-Setup-<version>.exe`
`-Smoke` รัน stdio smoke test เพิ่ม (ต้องเปิด Tekla) ถ้า build ล้มเพราะไฟล์ถูกล็อก ให้ปิด process `TeklaMcp` ก่อน
