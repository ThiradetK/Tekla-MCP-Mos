# Tekla MCP Server

เชื่อม **Claude Desktop** และ **Claude Code** เข้ากับ **Tekla Structures 2026** ผ่าน Tekla Open API
ให้ Claude ค้นหา อ่านข้อมูล สรุปปริมาณ ส่งออกตาราง และสร้าง/แก้ไขชิ้นงานในโมเดลได้ โดยทุกคำสั่งที่เปลี่ยนโมเดลต้องให้ผู้ใช้อนุมัติก่อนเสมอ

- 76 tools: อ่านอย่างเดียว 29 ตัว (รวม validate, clash check, รายการ drawing, export IFC/NC/SKP/PDF/DWG/DXF), เปลี่ยนโมเดล/drawing 47 ตัว (รวมติดตั้ง drawing template และสร้าง drawing ลำดับผูกเหล็ก) รวม `tekla_batch_execute` (รายละเอียดใน [TOOLS.md](TOOLS.md))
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
4. ติดตั้งแบบรายผู้ใช้ ไม่ต้องใช้สิทธิ์ admin ไฟล์อยู่ที่ `%LOCALAPPDATA%\Programs\TeklaMcp\`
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

เปลี่ยนโมเดล (Claude จะแสดง preview ก่อน แล้วรอให้คุณอนุมัติ):
- "สร้างคาน WF400X200X8X13 SS400 จาก (0,0,3000) ถึง (6000,0,3000)"
- "เปลี่ยน class ของชิ้นที่เลือกเป็น 5"
- "ลบชิ้นที่เลือก" → preview จะแสดงรายการทุกชิ้นที่จะถูกลบ รวม bolt/weld/rebar ที่ติดอยู่
- "save โมเดล"

## การอนุมัติก่อนเปลี่ยนโมเดล

ทุก tool ที่เปลี่ยนโมเดลทำงาน 2 ขั้น:
1. **preview**: Claude ส่งคำขอแบบ preview → ได้รายการสิ่งที่จะเปลี่ยน + `confirm_token` โมเดลยังไม่เปลี่ยน
2. **apply**: ทำเมื่อคุณพิมพ์อนุมัติในแชตเท่านั้น ต้องใช้ token เดิม และ argument ต้องเหมือนตอน preview ทุกตัว

หลัง apply โปรแกรม commit แล้วอ่านค่ากลับจากโมเดลมาเทียบกับที่ขอ ถ้าไม่ตรงจะแจ้งใน `verification`
**Open API ไม่มี undo** ให้ save โมเดลก่อนเปลี่ยนแปลงจำนวนมาก (มีคำเตือนอัตโนมัติเมื่อเกิน 50 ชิ้น)

## ตั้งค่า (`%LOCALAPPDATA%\TeklaMcp\settings.json`)

ไม่มีไฟล์ = ใช้ค่าเริ่มต้น แก้แล้วต้อง restart Claude

```json
{
  "readOnly": false,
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
| `TeklaMcp.exe --doctor` | ตรวจปัญหา |

Claude Code ลงทะเบียนแบบ user scope (`claude mcp add --scope user tekla -- "<path>\TeklaMcp.exe"`)

## Log

- Log: `%LOCALAPPDATA%\TeklaMcp\logs\`
- Audit log ของทุกการเปลี่ยนโมเดล: `%LOCALAPPDATA%\TeklaMcp\logs\audit-yyyyMM.jsonl` (1 บรรทัดต่อ 1 ครั้ง: เวลา, tool, argument, ผล)

## ถอนการติดตั้ง

Settings → Apps → Installed apps → **Tekla MCP Server** → Uninstall
จะเอา entry `tekla` ออกจาก Claude Desktop (เฉพาะ entry ที่ชี้มาที่ตัวที่ติดตั้งนี้) และ Claude Code (user scope)
ไฟล์ settings และ log ใน `%LOCALAPPDATA%\TeklaMcp\` ยังเก็บไว้ ลบเองได้

## แก้ปัญหา

| อาการ | วิธีแก้ |
|---|---|
| Claude ไม่เห็น tool `tekla_*` | Quit Claude Desktop จาก tray แล้วเปิดใหม่; รัน `--doctor` ดูว่ามี entry ใน config |
| `not_connected` | เปิด Tekla Structures 2026 และเปิดโมเดล; โปรแกรมเชื่อมต่อใหม่ให้เองในคำสั่งถัดไป |
| `tekla_timeout` | Tekla ไม่ว่าง (มีหน้าต่าง dialog ค้าง หรือโมเดลใหญ่) ปิด dialog แล้วลองใหม่ หรือเพิ่ม `teklaTimeoutSeconds` |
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
- `tekla_batch_execute`: รวมคำสั่งแก้โมเดลได้ถึง 100 ขั้นใน preview + อนุมัติครั้งเดียว ขั้นหลังอ้าง object ที่ขั้นก่อนสร้างได้ด้วย `{{stepN.guid}}` หรือ `{{stepN.guids[K]}}` (ขั้นที่อ้างจะถูกตรวจแค่ argument ตอน preview และตรวจเต็มตอน apply) ถ้าขั้นใดล้มตอน apply จะหยุดทันที ขั้นที่ทำไปแล้วไม่ถูก undo
  - preview แบบสั้นเป็นค่าเริ่มต้น: นับของที่จะสร้างตาม tool / ชนิด / ชื่อ และยังแสดงทุกชิ้นที่จะถูกลบ (รวมของที่ติดอยู่) ใส่ `detail: true` ถ้าต้องการ preview เต็มของทุกขั้น (ค่า `detail` ตอน apply ต้องเหมือนตอน preview)
- Rebar set (`tekla_create_rebar` kind=set) ตรวจหลัง apply จากรูปเหล็กจริงเทียบกับ solid ของชิ้นแม่: cover แบบมีเครื่องหมาย (ด้านข้างและขาขอ = ระยะ − รัศมีเหล็ก, ปลายเหล็กตรง = ระยะปลายถึงผิว) ต่ำกว่า cover ที่สั่ง หรือมีจุดอยู่นอกทุกชิ้น → `verification.ok` = false (`geometry_check` บอกจุดและหน้าที่ต่ำสุด) `tekla_create_rebar_end_detail` ตรวจแบบเดียวกันหลัง apply
  - `end_cover` (`start_mm`, `end_mm`, `start_type`/`end_type` = `bar_end` | `hook_leg`) ใช้ได้กับ set ที่มี leg face เดียว: โปรแกรมเลื่อนขอบ contour เป็น ผิว − cover (ปลายตรง) หรือ ผิว − (cover + d/2) (ขาขอที่จะใส่ภายหลัง) d = เส้นผ่านศูนย์กลางจริงจาก catalog; รองรับเฉพาะชิ้นที่ปลายตั้งฉากกับเหล็ก
  - preview ทำนายจำนวนเหล็กของ zone `target` (zone เดียว 100 % relative, offset exact) และเตือนเมื่อระยะจริงมากกว่าที่สั่ง (Tekla เพิ่มช่องเมื่อเศษของ span/s ≥ 0.1) และเตือนเมื่อปลอกงอไม่ได้ (W < 2R + d)
  - `tekla_create_rebar_end_detail`: เตือนเมื่อ `custom_hook` ใช้รัศมีไม่ตรงกับ catalog (spike S18: ขอทั้งสองปลายรัศมีอื่นได้ shape 99 ตาราง A/B/C ว่าง; รัศมี = รัศมีของ set หรือ `hook_90_degrees` ได้ shape 21) และหลัง apply ถ้าเหล็กไม่เปลี่ยนเลย (เส้น curve ไม่ตัดเหล็ก) จะแจ้ง ok:false
  - รัศมีดัดใช้แถว tie/stirrup ของ catalog เป็นค่าเริ่มต้น (SD40 20: R 40) ใส่ `usage: "main"` ถ้าต้องการแถว main (R 240) ผลแสดงใน `bend_radius_usage`
  - `tekla_create_footing_rebar`: เหล็ก U ของฐานราก (กล่องที่ผิวตั้งฉากแกน global) ชั้นล่างและชั้นบน ชั้นละ 2 แนว = rebar set 4 ชุด + end detail 8 ตัว (`custom_hook` +90° ทั้งสองปลาย) แนวนอก cover c แนวใน c + d `outer_direction` เลือกทิศของแนวนอก ส่วน cover, R, spacing, ระยะ modifier จากปลาย (`modifier_inset_mm`) ต้องส่งเอง ความยาวขอ ล่าง = (Zt − c) − (z + R + d/2) บน = (z − R − d/2) − (Zb + c) preview เตือนการชนที่คาดไว้ (ขาบนและล่างอยู่แนวเดียวกัน, ส่วนงอของแนวนอกชนเหล็กริมของแนวใน) apply หยุดที่ขั้นแรกที่ล้มและบอกของที่สร้างไปแล้ว และตรวจว่าเหล็กทุกเส้นมี cover ≥ c ชิ้นที่ไม่ใช่คอนกรีตถูกปฏิเสธ ถ้าส่ง `min_hook_length_mm` preview จะเตือนแนวที่ขาขอสั้นกว่าค่านั้น (ไม่มีค่าเริ่มต้น)
  - `tekla_set_rebar_set_covers`: ตั้ง UDA ของ "Concrete covers for rebar sets" ของชิ้นคอนกรีต (`__CovThick*` จาก `objects_rebar_set.inp`) `global` ใช้ top/bottom/sides, `local` ใช้ top/bottom/front/back/start/end rebar set ของชิ้นปรับตามทันที (leg face แบบ from concrete cover ใช้ค่านี้ และปลายเหล็กตามค่านี้ทุกแบบ ตาม spike S19) ค่าที่ไม่ส่งจะคงเดิม ⚠️ Tekla ตัดเหล็กที่ศูนย์กลางใกล้ผิวกว่า cover + d/2 ทิ้ง (ทดสอบ: sides 55 บนฐานที่เหล็กริมห่างผิว 61 ทำให้ 9 → 7 เส้น) preview จึงเตือน และ apply รายงานจำนวนเหล็กก่อน/หลังของทุก set
  - `tekla_create_column`: เสาคอนกรีตแนวดิ่งส่ง `size_x_mm` + `size_y_mm` แทน profile ได้ (ขนาดตามแกน X และ Y, ศูนย์กลางที่จุดฐาน) หลัง apply ตรวจขนาดและศูนย์กลางจาก solid
  - `tekla_list_catalog kind=rebar` และ `tekla_get_rebar_details` คืน `actual_diameter_mm` (SD40: 10→12, 12→14, 16→18, 20→22, 25→29, 28→32, 32→36) และ shape code ของเหล็ก (`shape_codes`, `shape_code`)

## Build จาก source

ต้องมี .NET SDK (ทดสอบกับ 10.0.404) และ Inno Setup 6

```powershell
powershell -ExecutionPolicy Bypass -File build.ps1 -Installer
```

ได้ `src\TeklaMcp\bin\Release\net48\TeklaMcp.exe` และ `dist\TeklaMcp-Setup-<version>.exe`
`-Smoke` รัน stdio smoke test เพิ่ม (ต้องเปิด Tekla) ถ้า build ล้มเพราะไฟล์ถูกล็อก ให้ปิด process `TeklaMcp` ก่อน
