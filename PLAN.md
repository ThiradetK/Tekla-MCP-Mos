# Tekla Structures MCP Server — โครงสร้างและแผนงาน (v0.3)

สถานะ: **รอบแรกเสร็จ (Phase 0–3, 7a, 8)**; **รอบสองเสร็จ (Phase 4, 5, 6, 7b)** (2026-11-26); **รอบสาม (Phase 9–16): อนุมัติแผน; Phase 9 เสร็จ (อนุมัติ 2026-11-28); Phase 10 เสร็จ (อนุมัติ 2026-11-28); Phase 11 เสร็จ (อนุมัติ 2026-11-29); Phase 12 เสร็จ (อนุมัติ 2026-11-29); Phase 13 เสร็จ (อนุมัติ 2026-11-29); Phase 14 เสร็จ (อนุมัติ 2026-11-29); Phase 15 เสร็จ (อนุมัติ 2026-11-29; ทดสอบแบบอ่านอย่างเดียวและผ่าน MCP ของ Claude, ยังไม่ทำ spike numbering settings); Phase 16 เสร็จ (อนุมัติ 2026-11-30; ทดสอบด้วยสคริปต์และผ่าน MCP, พบบั๊กเขียนทับไฟล์ แก้แล้ว และทดสอบจุดที่แก้ผ่าน MCP ซ้ำแล้ว)** (2026-11-28, §10)
เป้าหมาย: Tekla Structures 2026 (Open API NuGet 2026.0.3, .NET Framework 4.8)
Environment: SE_Asia
Client: Claude Desktop + Claude Code (server ตัวเดียวกัน)
ตัวติดตั้ง: `.exe` (ไม่เซ็น code)
ที่ build: บนคอม Windows ของผู้ใช้ (ทำงานผ่าน Claude Code ในโฟลเดอร์ `D:\0_Project\MCP\Tekla`)
ขอบเขตรอบแรก: **Phase 0–3 + installer**

---

## 1. สถาปัตยกรรม

```
Claude Desktop / Claude Code
        │  MCP (JSON-RPC 2.0 ผ่าน stdio)
        ▼
TeklaMcp.exe  (.NET Framework 4.8, x64, console)
 ├─ Mcp/        โปรโตคอล MCP: initialize, tools/list, tools/call, logging
 ├─ Core/       Tool registry, schema, validation, safety gate, audit log
 ├─ Tekla/      Adapter ห่อ Tekla Open API: รันใน process ลูก `TeklaMcp.exe --worker` (thread เดียว, serialize ทุก call);
 │              server เปลี่ยน worker ใหม่เมื่อ Tekla restart หรือยังไม่เปิด (connection ของ API รีเซ็ตเองไม่ได้)
 └─ Tools/      tool แยกตามหน้าที่ (Model, Inspect, Drawing, Export, Data)
        │  Tekla Open API (.NET remoting)
        ▼
TeklaStructures.exe 2026 (ต้องเปิดอยู่ + เปิดโมเดลแล้ว)
```

ทำไมเป็น exe ตัวเดียว:
- Open API ต้องใช้ .NET Framework 4.8 และต้องรันเครื่องเดียวกับ Tekla
- ไม่ต้องมี Node/Python เพิ่ม ติดตั้งง่าย
- stdio ใช้ได้ทั้ง Claude Desktop และ Claude Code

หลักการออกแบบ:
- **stdout ใช้กับ MCP เท่านั้น** log ทั้งหมดลงไฟล์ + stderr
- **Tekla call ทุกตัววิ่งใน worker process แยก (thread เดียว)** กัน race และกู้การเชื่อมต่อได้เมื่อ Tekla restart
- **หน่วย**: Open API ใช้ mm; tool รับ/คืนค่าเป็น mm, kg, degree ระบุหน่วยในทุก field
- **อ้างอิง object ด้วย GUID** (คงที่) และแสดง ID ประกอบ
- tool ทุกตัวคืน JSON มีโครงสร้าง + สรุปข้อความสั้น
- **Tekla DLL โหลดจาก Tekla ที่ติดตั้งในเครื่อง** (AssemblyResolve ชี้ไปโฟลเดอร์ bin ของ Tekla 2026) ไม่แจก DLL ของ Trimble ไปกับตัวติดตั้ง; NuGet ใช้ตอน compile เท่านั้น (CopyLocal=false)

## 2. โครงสร้าง Solution

```
TeklaMcp/
├─ TeklaMcp.sln
├─ src/
│  └─ TeklaMcp/                    # exe หลัก
│     ├─ Program.cs                # args: (ไม่ใส่)=stdio, --register, --unregister, --doctor
│     ├─ Mcp/ JsonRpc.cs, McpServer.cs, Protocol.cs
│     ├─ Core/ ToolRegistry.cs, ITool.cs, SchemaBuilder.cs,
│     │        SafetyGate.cs, ConfirmTokenStore.cs, AuditLog.cs, Settings.cs
│     ├─ Tekla/ TeklaSession.cs, TeklaThread.cs, AssemblyResolver.cs,
│     │         Serializers.cs (ModelObject → JSON), Geometry.cs
│     ├─ Registrar/ ClaudeDesktopConfig.cs, ClaudeCodeConfig.cs
│     └─ Tools/
│        ├─ Session/   connection, model info, save
│        ├─ Query/     find, get, selection
│        ├─ Create/    beam, column, plate, bolt, weld, rebar, grid, assembly
│        ├─ Modify/    modify, move/copy, delete, UDA
│        ├─ Data/      quantity, BOQ, part/assembly list, CSV/XLSX/JSON
│        ├─ Inspect/   (Phase 4)
│        ├─ Drawing/   (Phase 5)
│        ├─ Export/    (Phase 6)
│        └─ Batch/     (Phase 7)
├─ tests/
│  ├─ TeklaMcp.Tests/              # unit test: protocol, schema, safety (ไม่ต้องมี Tekla)
│  └─ integration/                  # สคริปต์ทดสอบกับ Tekla จริง (สำเนาโมเดล)
├─ installer/
│  └─ TeklaMcp.iss                 # Inno Setup 6
├─ docs/ README.th.md, TOOLS.md, SAFETY.md
└─ build.ps1                        # restore → build → test → pack installer
```

Dependencies (ยืนยันตอน Phase 0):
- `Tekla.Structures`, `.Model`, `.Drawing`, `.Catalogs`, `.Datatype` 2026.0.3 (compile only)
- `Newtonsoft.Json`
- `ClosedXML` (สำหรับ .xlsx)
- MCP layer: ตาม D2

## 3. ระบบความปลอดภัย (ตามข้อกำหนด "ไม่แก้/ลบโดยไม่ได้รับอนุญาต")

ระดับ tool:
| ระดับ | ตัวอย่าง | เงื่อนไข |
|---|---|---|
| READ | find, get, report | รันได้ทันที |
| WRITE | create, modify, move | ต้องผ่าน 2 ขั้น |
| DESTRUCTIVE | delete, overwrite file | 2 ขั้น + แสดงรายการ object ครบ |

**2026-12-23 (ผู้ใช้สั่ง "ไม่ต้องขอคำยืนยัน ถ้ามีก็ขอให้น้อยที่สุด"):** WRITE ทำในการเรียกครั้งเดียว (preview ภายใน → apply); ใช้ 2 ขั้นเฉพาะการลบ หรือเมื่อ `confirmWrites: true`

Flow 2 ขั้น:
1. เรียก tool ด้วย `mode: "preview"` → server ตรวจ input, ตรวจ profile/material ใน catalog, คำนวณผล → คืน **รายการสิ่งที่จะเปลี่ยน + `confirm_token`** (หมดอายุ 10 นาที, ผูกกับ input ชุดนั้น)
2. Claude แสดงให้ผู้ใช้ดู → ผู้ใช้อนุญาต → เรียกซ้ำด้วย `mode: "apply"` + token
3. หลัง apply: `CommitChanges()` → **อ่านค่ากลับจากโมเดลจริง** → เทียบกับที่ขอ → คืนผลตรวจ

เพิ่มเติม:
- Settings `readOnly: true` ปิด WRITE/DESTRUCTIVE ทั้งหมด
- Audit log ทุก WRITE: เวลา, tool, input, GUID ที่กระทบ, ผล → `%LOCALAPPDATA%\TeklaMcp\logs\`
- Open API ไม่มี undo → แนะนำ `save_model` ก่อน batch ใหญ่ (tool เตือนเมื่อจำนวน object > ค่ากำหนด)
- Export: ห้ามเขียนทับไฟล์เดิมถ้าไม่ได้ขอ; จำกัด output path ไว้ใต้โฟลเดอร์ที่อนุญาต
- ทดสอบกับ **สำเนา** โมเดลจริงเท่านั้น ไม่แตะต้นฉบับ

## 4. รายการ MCP Tools

ชื่อขึ้นต้น `tekla_` ทุกตัว

### รอบแรก (Phase 1–3)

**Session**
- `tekla_status` — เชื่อมต่อได้ไหม, เวอร์ชัน, โมเดลที่เปิด, environment, หน่วย
- `tekla_model_info` — ชื่อ/path/project properties/phase
- `tekla_save_model` (WRITE)

**Query**
- `tekla_find_objects` — filter ตามชนิด, profile, material, name, class, phase, UDA, bounding box; มี paging
- `tekla_get_objects` — รายละเอียดเต็มตาม GUID (geometry, report properties, UDA)
- `tekla_get_selection` / `tekla_select_objects`
- `tekla_get_assembly` — main part, secondary, bolts, welds
- `tekla_list_grids`, `tekla_get_workplane`
- `tekla_get_report_properties` — อ่าน property ใดๆ (WEIGHT, LENGTH, AREA …)
- `tekla_list_catalog` — profile / material / bolt ที่มีใน environment Asia/Thailand

**Data**
- `tekla_quantity_summary` — รวมตาม profile/material/assembly: จำนวน, ความยาว, น้ำหนัก, พื้นที่
- `tekla_export_data` — part list / assembly list / BOQ / material list → CSV / XLSX / JSON
- `tekla_run_report` — ใช้ report template ของ Tekla

**Create (WRITE)**
- `tekla_create_beam`, `tekla_create_column`, `tekla_create_plate` (contour)
- `tekla_create_bolts` (array/xy list/circle), `tekla_create_weld`
- `tekla_create_rebar` (single / group), `tekla_create_grid`
- `tekla_create_assembly` / `tekla_add_to_assembly`

**Modify (WRITE / DESTRUCTIVE)**
- `tekla_modify_objects` — profile, material, class, name, position, offset, UDA
- `tekla_move_objects`, `tekla_copy_objects`
- `tekla_delete_objects` (DESTRUCTIVE)
- `tekla_set_workplane`

### รอบถัดไป (Phase 4–7, ยังไม่ทำในรอบแรก)
- Validation: `tekla_validate_model`, `tekla_clash_check`, `tekla_check_geometry`
- Drawing: list / create GA-A-W / open / close / update / issue / content / annotation / properties
- Export: IFC, PDF, DWG/DXF, NC/DSTV
- Batch: `tekla_batch_execute`

## 5. ตัวติดตั้ง (.exe)

เครื่องมือ: Inno Setup 6
- ติดตั้งแบบ per-user ที่ `%LOCALAPPDATA%\Programs\TeklaMcp\` (ไม่ต้องใช้ admin)
- ตรวจก่อนติดตั้ง: Windows x64, .NET Framework 4.8, Tekla Structures 2026 (ถ้าไม่พบ เตือนแต่ให้ติดตั้งต่อได้)
- หน้าเลือก:
  - ☑ ลงทะเบียนกับ Claude Desktop → `TeklaMcp.exe --register desktop`: สำรอง `claude_desktop_config.json` แล้ว merge entry `tekla` (ไม่ลบ server อื่น)
    - path ที่ Desktop (MS Store) อ่านจริง: `%LOCALAPPDATA%\Claude-Data\claude_pzs8sxrjxfjjc\claude_desktop_config.json` (ยืนยันแล้ว 2026-11-25); ไฟล์ใน `%APPDATA%\Claude\` และ `Packages\...\LocalCache\Roaming\Claude\` Desktop ไม่อ่าน
    - ชื่อ package (`claude_pzs8sxrjxfjjc`) อาจต่างกันในแต่ละเครื่อง → registrar ต้องค้นหาโฟลเดอร์ `Claude-Data\claude_*` ไม่ hard-code
  - ☐ ลงทะเบียนกับ Claude Code → ถ้าพบคำสั่ง `claude`: `claude mcp add --scope user tekla -- "<path>\TeklaMcp.exe"`
  - Uninstall เอา entry Desktop ออกเฉพาะเมื่อชี้ไปที่ exe ตัวนี้ (หรือไฟล์ที่ไม่มีแล้ว) เพื่อไม่ลบ entry ของ copy อื่น เช่น dev build
  - ☐ โหมดอ่านอย่างเดียว
- Uninstall: เอา entry ออกจาก config (เก็บ backup ไว้)
- `TeklaMcp.exe --doctor` ตรวจปัญหา: หา Tekla, โหลด API, เชื่อมต่อ, path config
- ไม่มี code-signing cert → SmartScreen จะเตือนตอนติดตั้ง; README จะบอกวิธีกด "More info → Run anyway"

## 6. ลำดับงาน (Phases)

| Phase | งาน | ผลลัพธ์ / เกณฑ์ผ่าน | รอบแรก |
|---|---|---|---|
| 0 | เตรียมเครื่อง + API spike | .NET SDK, Inno Setup พร้อม; restore NuGet 2026.0.3 ได้; ยืนยัน API ในข้อ 7 | ✅ เสร็จ |
| 1 | แกนหลัก | MCP handshake ผ่านใน Claude Desktop และ Claude Code; `tekla_status` เชื่อมต่อ Tekla จริงได้; log + safety gate + audit | ✅ เสร็จ |
| 2 | Query + Data | find/get/selection/quantity/export CSV-XLSX-JSON; ตัวเลขตรงกับ report ของ Tekla | ✅ เสร็จ |
| 3 | Create/Modify | สร้าง/แก้/ลบ ทุกชนิดในข้อ 4 ผ่าน preview→apply; อ่านค่ากลับตรง | ✅ เสร็จ (2026-11-26) |
| 7a | Installer | `.exe` ติดตั้งได้; register/unregister Claude Desktop + Code ทำงาน | ✅ เสร็จ (2026-11-26) |
| 4 | Validation | validate + clash + geometry check | ✅ เสร็จ (รอบ 2) — validate (numbering/assembly) + clash; geometry ตัดออก (D11) |
| 5 | Drawing | GA/A/W, update, issue, annotation | ✅ เสร็จ (รอบ 2) — + numbering (D10) |
| 6 | Export | IFC, PDF, DWG/DXF, NC | ✅ เสร็จ (รอบ 2) — PDF/DWG/DXF ผ่าน macro (D9, D13) |
| 7b | Batch | batch_execute | ✅ เสร็จ (รอบ 2) — D15 |
| 8 | ทดสอบรวม + เอกสาร | test checklist ผ่าน; README ภาษาไทย | ✅ เสร็จ (2026-11-26) — `tests\CHECKLIST.md` |

แต่ละ phase จบด้วย: build ผ่าน → ทดสอบกับสำเนาโมเดล → รายงานผลให้ผู้ใช้ก่อนไป phase ถัดไป

## 7. API ที่ต้องยืนยันใน Phase 0 (ยังไม่ยืนยัน ห้ามสมมติ)

ยืนยันแล้วจากเอกสาร Tekla (ใช้ใน phase หลัง):
- IFC4 export ผ่าน `Operation.CreateIFC4ExportFromAll` / `FromSelected`; 2026 ใช้ Open API แบบเดียวกันได้ทั้ง IFC2x3 และ IFC4
- PDF ผ่าน `DrawingHandler.PrintDrawing(s)` + `DPMPrinterAttributes`

ผล Phase 0 (ตรวจกับ DLL 2026.0.3 และ Tekla ที่ติดตั้ง, 2026-11-25):
- bin: `C:\Program Files\Tekla Structures\2026.0\bin` จาก registry `HKLM\SOFTWARE\Trimble\Tekla Structures\2026.0\setup` (MainDir + TSVersionDir); `Tekla.Structures.dll` อยู่ใน `bin\Net48Runtime\` → resolver ค้นทั้งสองโฟลเดอร์
- NuGet: Model/Drawing/Catalogs/Datatype เป็น netstandard2.0, Tekla.Structures เป็น net48; `ExcludeAssets=runtime` ไม่คัดลอก DLL ของ Tekla/Trimble; binding redirect ที่สร้างตรงกับเวอร์ชันใน Tekla bin
- save: `ModelHandler.Save(Comment, User[, Reason])`; ไม่มี `ModelHandler.IsModelOpen` และ `Operation.SaveModel`
- catalog (SE_Asia): profile 3,952 (เช่น `WF400X200X8X13`, `H600X300X170`), material 167 (มี SS400, SM490, SN400), bolt 193 (8.8XOX, A325…), rebar grade มี SD40, SR24; ชื่อ profile ต้องใช้ `GetLibraryProfileItems()` → `LibraryProfileItem.ProfileName`
- environment: ไม่มี API ตรง → อ่านจาก path ใน `XS_SYSTEM`
- Claude Desktop config: ดูข้อ 5
- `claude mcp add -s user|local <name> -- <exe>` ใช้ได้บน Windows (Claude Code 2.1.332)
- ข้อควรระวัง: API เขียน "Connection failed" ลง stdout เมื่อ Tekla ปิด; static ctor ของ `TeklaStructuresInfo` พังถาวรถ้าเรียกตอน Tekla ปิด

ต้องตรวจ (phase หลัง):
- DWG/DXF และ NC/DSTV export — API ตรงหรือ macro (`Operation.RunMacro`)
- ClashCheckHandler + events จาก process ภายนอก
- การสร้าง drawing แต่ละชนิด + attribute file

ถ้า API ตัวไหนใช้ไม่ได้ → แจ้งผู้ใช้พร้อมทางเลือก ไม่ทำแทนเอง

## 8. การตัดสินใจ

| # | เรื่อง | ผล |
|---|---|---|
| D1 | ขอบเขตรอบแรก | Phase 0–3 + installer |
| D2 | MCP layer | อนุมัติ: เขียนเองบน Newtonsoft.Json 13.0.4 |
| D3 | Tekla DLL | โหลดจาก Tekla ในเครื่อง |
| D4 | Code signing | ไม่มี cert |
| D5 | โมเดลทดสอบ | `C:\TeklaStructuresModels\SSMC_Tekla` |
| D6 | Environment | อนุมัติ: SE_Asia |
| D7 | ภาษาข้อความใน tool | อนุมัติ: อังกฤษ |
| D8 | รอบสอง (2026-11-26) | อนุมัติ Phase 4–7b; แต่ละ phase ยังต้องรายงาน + รออนุมัติ |
| D9 | DWG/DXF export | ไม่มี API → ใช้ macro ผ่าน `Operation.RunMacro` (ต้อง spike ยืนยัน) |
| D10 | Numbering | ไม่มี API สั่ง numbering → เพิ่ม `tekla_run_numbering` (WRITE, ผ่าน macro) |
| D11 | Validation | `tekla_validate_model` ตรวจเฉพาะ numbering / assembly; ตัด `tekla_check_geometry` ออก |
| D12 | โมเดลทดสอบ Phase 4–6 | ใช้ SSMC_Tekla ตามเดิม (drawing/numbering ที่ทดสอบสร้างจะอยู่ในโมเดล ถ้าไม่ลบ) |
| D13 | PDF ของ drawing | `PrintDrawing` ผ่าน API ไม่เขียนไฟล์ (Educational) → ผู้ใช้เลือกใช้ macro ผ่าน UI: Document manager → Print (WPF macro) |
| D14 | IFC2x3 | ใช้ `CreateIFC2x3Export` (API IFC4 ที่ระบุเวอร์ชัน 2x3 ยังได้ IFC4) |
| D15 | Batch (7b) | `tekla_batch_execute`: เฉพาะ tool เขียนโมเดล (create/assembly/modify/move/copy/delete); อ้างผลขั้นก่อนได้ (`{{stepN.guid}}`); apply ล้มกลางทาง → หยุด เก็บขั้นที่ทำแล้ว ไม่ undo; สูงสุด 100 ขั้น; preview + confirm_token เดียวทั้ง batch |
| D16 | รอบสาม (2026-11-28) | อนุมัติแผน Phase 9–16 (§10); แต่ละ phase ยังต้องรายงาน + รออนุมัติ |
| D17 | CastUnitType | ชิ้น RC ที่สร้างใหม่ใช้ `CAST_IN_PLACE` เป็นค่าเริ่มต้น (ผู้เรียกเปลี่ยนได้) |
| D18 | Drawing revision | ตัดออกจาก Phase 14 (ไม่มี API สาธารณะ) |

## 9. ความเสี่ยง

- Open API ต้องให้ Tekla เปิดอยู่ ถ้า Tekla ปิด/ค้าง tool จะคืน error ชัดเจน ไม่ค้าง
- โมเดลใหญ่: query ต้องมี paging/limit กันข้อมูลล้น context
- ไม่มี undo ผ่าน API → พึ่ง preview + save ก่อนแก้
- ไม่มี cert → บางองค์กรอาจบล็อกการติดตั้ง exe ที่ไม่เซ็น

## 10. รอบสาม (Phase 9–16): อนุมัติ 2026-11-28 (D16–D18)

รอบนี้ยังไม่มีโค้ด tool ทุกรายการด้านล่างตรวจด้วย reflection กับ DLL ของ Tekla 2026 ในเครื่อง ซึ่งเป็นรุ่นเดียวกับ NuGet 2026.0.3: `bin\Net48Runtime\Tekla.Structures.dll`, `bin\Tekla.Structures.Model.dll`, `bin\Tekla.Structures.Drawing.dll` และ `bin\Tekla.Structures.Catalogs.dll`

สัญลักษณ์:
- ✅ พบตามชื่อในสเปก
- ⚠️ พบ แต่ชื่อหรือตำแหน่งต่างจากสเปก
- ❌ ไม่มีใน API
- 🧪 ต้อง spike ก่อนออกแบบ tool

### 10.1 ผลตรวจ API

**Phase 9: Rebar Set**
- ✅ `RebarSet` มีครบ: ctor(), `RebarProperties`, `LegFaces`, `Guidelines`, `LayerOrderNumber`, `FatherPart`, `BarOrientation` (LineSegment), `CloseShape`, `Insert/Modify/Delete/Select`, `GetReinforcements`, `GetRebarLegSurfaces`, `GetRebarModifiers`, `GetRebarSetAdditions`, `FrozenState` (`FrozenStateEnum`: NOT_FROZEN, FULLY_FROZEN, PARTIALLY_FROZEN)
- ⚠️ `RebarSet` ไม่มี `GetRebarGeometries`, `GetNumberOfRebars`, Name, Grade, Size และ Class
  - Name, Grade, Size, Class, BendingRadius และ NumberingSeries อยู่ใน `RebarSet.RebarProperties`
  - geometry และจำนวนเหล็กต้องรวมจากเหล็กลูกที่ `GetReinforcements()` คืนมา เหล็กลูกเป็น `Reinforcement` ซึ่งมี `GetRebarGeometries` และ `GetNumberOfRebars`
  - `SingleRebar.GetRebarSet()` ชี้กลับไปหา set ได้
- ✅ `RebarLegFace`: ctor()/ctor(Contour), `Contour`, `Reversed`, `AdditonalOffset` (API สะกดแบบนี้จริง), `LayerOrderNumber`
- ✅ `RebarLegSurfaceObject` (สิ่งที่ `GetRebarLegSurfaces` คืนมา): `AdditionalOffset`, `Offset`, `OffsetType`, `LayerNumber`, `Frozen`, `RebarSet`, `Modify`
- ✅ `RebarGuideline`: `Curve` (Contour), `Spacing`, `Id`
- ✅ `RebarSpacing`: `Zones`, `StartOffset`, `EndOffset`, `StartOffsetType`, `EndOffsetType` (`OffsetEnum`), `InheritFromPrimary`
  - ⚠️ `Offset` และ `SpacingType` เป็น nested type ไม่ใช่ property
- ✅ `RebarSpacingZone`: `Spacing`, `SpacingType` (`SpacingEnum`), `Length`, `LengthType`, `NumberOfSpaces`, `NumberOfSpacesType`
- ✅ `RebarEndDetailModifier`: `Father` (RebarSet), `Curve`, `RebarHook`, `RebarCranking`, `RebarThreading` (สามตัวหลังเป็นชนิด *Nullable*)
- ✅ `RebarSplitter`: `Lapping`, `Cranking`, `SplitType`, `SplitOffset`, `StaggerType`, `StaggerOffset`, `BarsAffected`, `GetAffectedBars`
- ✅ `RebarLapping`: `LappingType`, `LapLength`, `LapSide`, `LapPlacement`
- ⚠️ `RebarCranking` ไม่มี `CrankDistance` และ `CrankOffset`
  - ชื่อจริงคือ `CrankedDistance` และ `CrankedOffset`
  - property อื่น: `CrankedRatio`, `CrankedLengthType`, `CrankRotation`, `CrankSide`, `CrankStraightLength`, `CrankingType`
- ✅ `RebarPropertyModifier`: `RebarProperties` (Nullable), `GroupingType`, `BarsAffected`, `Curve`, `Father`
- ✅ `BaseRebarModifier` เป็นคลาสฐานของ modifier ทั้งสามตัว: `Curve`, `Father`, `BarsAffected`, `FirstAffectedBar`, `FollowEdges`
- ✅ `RebarSetAddition`: `Father`, `LegFaces`, `Insert`
- 🧪 Spike S9 ต้องตอบ:
  1. set รับ cover จาก part หรือไม่
  2. เหล็กลูกเกิดทันทีหลัง `CommitChanges` หรือไม่ และจำนวนตรงกับ UI หรือไม่
  3. รูปแบบมาตรฐานสร้างได้หรือไม่: เหล็กยืนเสา, ปลอก, เหล็กบนและล่างของคาน, ตะแกรงพื้นและผนัง, ตะแกรงฐานราก

**Phase 10: Part, polybeam, transform, project info**
- ✅ `Part.CastUnitType` (`CastUnitTypeEnum`: PRECAST = 0, CAST_IN_PLACE), `PartNumber`, `AssemblyNumber` (NumberingSeries: Prefix, StartNumber), `PourPhase` (int)
- ✅ `ModelObject.SetPhase(Phase)` / `GetPhase(out Phase)`, `Model.GetPhases()`
- ✅ `Beam.StartPointOffset` / `EndPointOffset` (Offset: Dx, Dy, Dz)
- ✅ `PolyBeam` (ctor, ctor(PolyBeamTypeEnum), `AddContourPoint`, `Contour`), `ContourPoint(Point, Chamfer)`, `Chamfer` (Type, X, Y, DZ1, DZ2; มี 8 ชนิด)
- ✅ หมุนด้วย `Operation.MoveObject/CopyObject(obj, CoordinateSystem, CoordinateSystem)` และมิเรอร์ด้วย `MoveObjectMirror/CopyObjectMirror(obj, x, y, angle)`
- ⚠️ `ProjectInfo`
  - ไม่มี ctor สาธารณะ → ใช้ `Model.GetProjectInfo()`
  - ไม่มี `Number` → ใช้ `ProjectNumber`
  - property ที่มี: Name, Builder, Object, Address, Designer, Description, StartDate, EndDate, Info1, Info2, Location, Town, Region, Country, PostalCode, PostalBox
  - มี `Modify` และ get/set user property
- ✅ `Grid.Modify`, `CoordinateX/Y/Z`, `LabelX/Y/Z`, `Origin`
- 🧪 **เร่งด่วน**: โค้ดปัจจุบันไม่ได้ตั้ง `CastUnitType` และค่าเริ่มต้นของ enum คือ PRECAST จึงเป็นไปได้ว่าชิ้น RC ที่ MCP สร้างเป็น PRECAST ทั้งหมด ต้องอ่านค่าจากโมเดลจริงเพื่อยืนยัน

**Phase 11: rebar group, single, mesh, splice**
- ✅ `Reinforcement`: `OnPlaneOffsets`, `FromPlaneOffset`, `StartPointOffsetType/Value`, `EndPointOffsetType/Value` (`RebarOffsetTypeEnum`: COVER_THICKNESS, LEG_LENGTH), `NumberingSeries`, `GetRebarGeometries`, `GetRebarComplexGeometries`, `GetNumberOfRebars`, `GetSolid`, `IsGeometryValid`
- ⚠️ `StartHook/EndHook` และ `StartFromPlaneOffset/EndFromPlaneOffset` ไม่ได้อยู่ใน `Reinforcement` แต่อยู่ใน `BaseRebarGroup`, `SingleRebar` และ `RebarMesh`
- ✅ `RebarHookData`: Shape (NO_HOOK, 90, 135, 180, CUSTOM), Angle, Length, Radius
- ✅ `RebarGroup.ExcludeType`, `Spacings`, `SpacingType`, `StirrupType`
- ⚠️ `RebarMesh` ไม่มี `LongitudinalSpacing` และ `CrossSpacing`
  - ใช้ `LongitudinalDistances` / `CrossDistances` คู่กับ `LongitudinalSpacingMethod` แทน
  - property อื่น: `Polygon`, `LongitudinalSize`, `CrossSize`, `MeshType`, `CatalogName`, overhang 4 ค่า, `CrossBarLocation`, `Length`, `Width`, hooks, from-plane offsets
  - catalog ของ mesh: `CatalogHandler.GetMeshItems()`
- ✅ `RebarSplice`: ctor(RebarGroup, RebarGroup), `RebarGroup1/2`, `Type`, `LapLength`, `Offset`, `BarPositions`
- ✅ `tekla_check_rebar` คำนวณจาก `GetRebarGeometries` และ `Part.GetSolid()` ได้ (ไม่มี API ตรวจ cover สำเร็จรูป)
  - 🧪 ต้องทดสอบความแม่นของการวัด cover จาก solid

**Phase 12: รายละเอียดชิ้น**
- ✅ `BooleanPart` (`Father`, `SetOperativePart`, `Type`: ADD/CUT/WELDPREP), `CutPlane` (`Father`, `Plane`), `Fitting` (`Father`, `Plane`), `EdgeChamfer` (FirstEnd, SecondEnd, Chamfer, FirstBevelDimension), `Part.GetBooleans()`
- ✅ chamfer ของ plate คือ `Chamfer` บน `ContourPoint` ของ `ContourPlate.Contour`
- ✅ `Assembly.Remove(ModelObject)`, `SetMainPart`, `GetSecondaries`
- ⚠️ `Assembly` ไม่มี property `AssemblyType` → ใช้ `GetAssemblyType()` (PRECAST/IN_SITU/STEEL/…)

**Phase 13: components, bolts, welds**
- ✅ `Component`: ctor(ComponentInput), Name, Number, `LoadAttributesFromFile`, `SetAttribute`, `GetAttribute`, `GetComponentInput`, `SetComponentInput`, `GetChildren`
- ✅ `ComponentInput`: `AddInputObject`, `AddOneInputPosition`, `AddTwoInputPositions`, `AddInputPolygon`
- ✅ `Detail` (`SetPrimaryObject`, `SetReferencePoint`) และ `Seam` (`SetPrimaryObject`, `SetInputPositions`)
- ⚠️ `Connection` ไม่มี property `PrimaryObject/SecondaryObjects`
  - ใช้ method `SetPrimaryObject`, `SetSecondaryObject(s)`, `GetPrimaryObject`, `GetSecondaryObjects` แทน
  - มี `UpVector`, `AutoDirectionType`, `Status`, `Code`, `Class`
- ⚠️ `BaseComponent` ไม่มี `GetStringAttribute` → ใช้ `GetAttribute(name, out string|int|double)` ซึ่งอ่านได้เฉพาะชื่อ attribute ที่รู้อยู่แล้ว (ไม่มี API สำหรับ list ชื่อ attribute)
- ✅ catalog: `CatalogHandler.GetComponentItems()` คืน `ComponentItem` (Name, UIName, Number, Type: CONNECTION/COMPONENT/SEAM/DETAIL/…, AttributeFileExtension)
- ✅ `BoltGroup.Modify` พร้อมฟิลด์ BoltStandard, BoltSize, Length, Tolerance, Bolt/Nut/Washer/Hole, ThreadInMaterial, CutLength, BoltPositions
- ✅ `BaseWeld.Modify` พร้อมฟิลด์ SizeAbove, TypeAbove, ShopWeld, LengthAbove, AroundWeld, Placement
- 🧪 Spike S13 ต้องตอบ:
  1. รายชื่อ component และไฟล์ attribute ที่มีใน SE_Asia
  2. `Insert` คืนอะไรเมื่อ input ผิด
  3. component สร้างวัตถุลูกทันทีหลัง commit หรือไม่

**Phase 14: drawing**
- ✅ `ViewBase.GetAllObjects/GetObjects/GetModelObjects(Identifier)`, `DrawingObject.GetRelatedObjects/Modify/Delete`, `Drawing.ModelObject.ModelIdentifier`
- ✅ `View.CreateFrontView/CreateTopView/CreateSectionView/CreateDetailView/Create3dView/CreateModelView`, `View.Attributes` (`ViewAttributes.Scale`, `Shortening`, `LoadAttributes`)
- ✅ `StraightDimensionSetHandler.CreateDimensionSet` (3 overload), `StraightDimensionSet.Distance/Modify/Delete`
- ✅ `Mark(ModelObject)` + `MarkAttributes.Content/Frame/LoadAttributes`, `MarkSet`, `PropertyElement`, `TextElement`, `ContainerElement`
- ✅ `Drawing.PlaceViews()`, `Drawing.Layout` (`LayoutAttributes.SheetSize`, `SizeDefinitionMode`, `LoadAttributes`) และ get/set UDA ของ drawing
- ❌ `LayoutAttributes.Table/TableLayout` ไม่มี → แก้ layout ได้แค่ `LoadAttributes(file)` กับ SheetSize
- ❌ drawing revision ไม่มี API สาธารณะ (มีแค่ `DrawingInternal.RevisionMark` ซึ่งเป็น internal) → ต้องใช้ macro หรือตัดออก
- 🧪 Spike S14: คำสั่งไหนต้องเปิด drawing ก่อน และค่าที่เขียนยังอยู่หลัง save + reopen หรือไม่ (วิธีเดียวกับ probe6 ใน Phase 5)

**Phase 15: validate, clash, export, quantity**
- ✅ ข้อมูลที่ validate ต้องใช้ (rebar mark, ชิ้นซ้ำ, `CastUnitType`) อ่านได้ด้วย API ที่ใช้อยู่แล้ว
- ❌ `ClashCheckHandler.RunClashCheckWithOptions` ไม่มีตัวเลือก rebar/bolt (มีแค่ reference model, components, min distance, between parts)
  - 🧪 ทดสอบว่าถ้าเลือก rebar/bolt ใน view แล้ว clash check จะรวมให้หรือไม่
  - ทางเลือก: คำนวณเองจาก `GetRebarGeometries` และ `GetSolid`
- ✅ rebar schedule และ drawing list ทำได้จาก API ที่ใช้อยู่แล้ว
- 🧪 พื้นที่แบบหล่อ: ยังไม่พบ report property ที่ยืนยันแล้ว ต้องหาชื่อ property หรือคำนวณจาก solid
- ❌ numbering settings ไม่มี API (มีแค่ `IsNumberingUpToDate*` และ `IsNumberingAllowed`)
  - 🧪 ลองผ่าน macro หรือไฟล์ settings

ผลตรวจเพิ่มก่อน spike S15 (2026-11-29, อ่านอย่างเดียว):
- พื้นที่แบบหล่อ: มี report property แล้ว
  - ❌ อย่าใช้ `AREA_FORM_TOP/BOTTOM/SIDE` ของ part เพราะค่าไม่ตรงกับแนวบนล่างจริง (SLAB: TOP และ BOTTOM อ่านได้ 17.05 m² ต่อด้าน ซึ่งเป็นพื้นที่ขอบ ค่าจริงคือ 4529.39 m²)
  - ✅ `CAST_UNIT.AREA_FORM_TOP_GLOBAL/BOTTOM_GLOBAL/SIDE_GLOBAL` ตรงกับค่าที่คำนวณเองในตัวอย่าง 5 ประเภท (TB, SLAB, C1, F2, PEDESTAL ประเภทละ 1 ชิ้น)
  - ✅ ค่าราย part ตรงกันในตัวอย่างเดียวกัน: บน `AREA_PGZ`, ล่าง `AREA_NGZ`, ข้าง `AREA_PGX + AREA_NGX + AREA_PGY + AREA_NGY` ค่าราย part ไม่นับซ้ำเมื่อ cast unit มีหลายชิ้น
  - 🧪 ยังไม่ได้ตรวจ: ชิ้นเอียงหรือเฉียง รูเปิด และผิวที่ชิ้นอื่นสัมผัส
- rebar schedule: อ่านได้จากเหล็ก 2 เส้นที่ลอง (shape 52 และ 11) ได้แก่ `REBAR_POS`, `SHAPE`, `DIM_*`, `NUMBER`, `LENGTH`, `WEIGHT_TOTAL` (เส้น shape 52 อ่าน `GRADE`, `SIZE`, `PART.PART_POS` ได้ด้วย ส่วนเส้น shape 11 อ่าน `PART.GUID`, `PART.NAME`, `DIM_R_ALL` ได้) `DIM_*` ที่ shape นั้นไม่ใช้เป็น null
- ชั้น: `LBS_FLOOR` และ `STOREY` เป็น null ในคานและพื้นที่ลอง ส่วน `TOP_LEVEL_UNFORMATTED` / `BOTTOM_LEVEL_UNFORMATTED` อ่านได้เป็น mm → ต้องให้ผู้ใช้เลือกวิธีแบ่งชั้น
- clash: overload 5 ค่าเพิ่มแค่ `betweenReferenceModelsAndComponents` ไม่มีตัวเลือก rebar/bolt
- numbering settings: ไม่มี API สาธารณะ (`ModelInternal.Operation.GetNumberingSettings` เป็น namespace ภายใน จึงไม่ใช้) แต่มีไฟล์ `.num` (SE_Asia: `General\model_settings\standard.num`) และ macro ที่มากับ Tekla (`CleanUpNumberingBeforeCreatingDrawings.cs`) ใช้หน้าต่าง `m3_dialog`: บันทึกเป็นไฟล์ด้วย `saveas_file` + `attrib_saveas`, โหลดด้วย `get_menu` + `attrib_get`, ใช้ค่าด้วย `m3_apply` และปิดด้วย `m3_ok`

ผล spike S15 ส่วน A+B (2026-11-29, `Probe22`; รายละเอียดใน `CLAUDE.md`):
- A: ค่าไม้แบบตรงกับผิวของ solid ทั้ง 765 ชิ้น และตรงกับค่า global ของ cast unit ทั้ง 765 หน่วย ค่าที่ได้คือพื้นที่ผิวเต็มของชิ้น ไม่หักผิวที่ชิ้นอื่นสัมผัส
- A: ยังไม่ได้ตรวจผิวเฉียง ผิวเอียง รูเปิด และ cast unit หลายชิ้น เพราะไม่มีในโมเดล
- A: เหล็ก shape 99 (9,782 จาก 11,049 รายการ; ทั้งหมด 20,949 เส้น) ไม่มี `DIM_*` ส่วนข้อมูลชั้นเป็นค่าว่างทุกชิ้น
- B: clash check รวมเหล็กและ bolt ได้เมื่อเลือกวัตถุเหล่านั้น (เหล็ก x เหล็ก และ bolt x แผ่นเหล็ก) แต่ไม่พบเหล็กของ P1 ที่ปลายเข้าไปใน P2 เมื่อทั้งสองชิ้นเป็นคอนกรีตหล่อในที่
- B: ⚠️ clash check ไม่พบคอนกรีตหล่อในที่ที่ซ้อนกัน (คานทดสอบที่ตัดกัน และ B19 กับ SLAB ในโมเดลจริง)
- S15b (`Probe22b`, ลบชิ้นทดสอบครบ 31 ชิ้น): clash check ไม่รายงานเฉพาะคู่ที่**หล่อในที่ทั้งคู่และวัสดุเดียวกัน** อีก 6 แบบที่ทดสอบพบทั้งหมด (ทดสอบเมื่อเปิด pour management เท่านั้น)
- S15b: เหล็กที่เข้าไปในคอนกรีตชิ้นอื่นไม่ถูกรายงาน (ทั้งหล่อในที่และ PRECAST) แต่ถ้าเข้าไปในชิ้นเหล็กจะถูกรายงาน
- S15b: หาปริมาตรซ้อนจาก solid ได้ (`GetCutPart`) ค่าที่คิดมือได้ตรงกันทุกกรณี ในโมเดลมี 165 คู่ รวม 21.088 m³ ซ้อนกับ SLAB ทั้งหมด ขั้นเทียบคู่และตัด solid ใช้ 0.3 วินาที (อ่านชิ้นงานและ solid อีก 1.4 วินาที)
- C: ยังไม่ได้รับอนุญาต ยังไม่รัน
- ผู้ใช้เลือก (2026-11-29): หาชิ้นซ้อนจาก solid ใน validate, แจ้งช่องโหว่ใน clash check, ใช้ปริมาตรของ Tekla และแสดงส่วนซ้อนแยกโดยไม่หัก, ผู้เรียกส่งชื่อชั้นและช่วงระดับ (ใช้ระดับบนของชิ้น), แยกไม้แบบบน/ล่าง/ข้างโดยไม่หักผิวสัมผัส, เว้นระยะดัดของ shape 99 พร้อมหมายเหตุ, ผู้เรียกระบุ cast unit type ที่ถูกต้อง
- clash ที่รวมเหล็กจำกัดไม่เกิน 1,000 เส้น เพราะการตรวจทั้งโมเดลทำให้ Tekla ไม่ตอบราว 8 นาที

**Phase 16: SKP, output path, DWG settings**
- ❌ SKP ไม่มี API (`Operation` export ได้แค่ IFC, DGNv8, NC, MIS, web model)
  - 🧪 ลอง macro ของหน้าต่าง export SketchUp
  - ตรวจแบบอ่านอย่างเดียว (2026-11-29): Tekla มี `bin\applications\Tekla\Model\ExportSketchUp.exe` ที่รับ argument 10 ตัวได้โดยไม่เปิดหน้าต่างหลัก แต่ไม่มีเอกสาร วิธีนี้ไม่ใช่ API และไม่ใช่ macro ผู้ใช้อนุมัติ spike แล้ว (A+B) รายละเอียดอยู่ใน `CLAUDE.md`
- ✅ output path และการห้ามเขียนทับเป็นโค้ดฝั่ง server (`TableExport.ResolveFolder`)
- 🧪 การเลือกไฟล์ settings ของ DWG/DXF ในหน้าต่าง export (Automation ID อยู่ใน `DrawingExport.UIFeature.dll`)
  - ช่องเลือกไฟล์ settings คือ `AID_SettingName` (ไฟล์ `.dwgsetting`) SE_Asia มีแค่ `Standard` ไฟล์นี้กำหนด prefix/suffix ของชื่อไฟล์ได้ด้วย จึงกระทบวิธีที่ tool ใช้ระบุว่าไฟล์เป็นของแบบใบไหน
- Spike S16 (2026-11-30, `Probe23`, รันครบ A และ B โดยไม่แก้โมเดล):
  - A ผ่าน: F1 และชิ้นงานทั้ง 765 ชิ้นได้ขอบเขตและพื้นที่ผิวตรงกับ Tekla (ทั้งโมเดลแบบไม่มีเหล็ก 3.9 วินาที) ⚠️ โหมดเฉพาะที่เลือกไม่ส่งออกเหล็กของชิ้นงาน ต้องเลือกชุดเหล็กด้วย ยังไม่ได้เปิดใน SketchUp
  - B ผ่าน: macro เลือกไฟล์ `.dwgsetting` ได้ และ prefix/suffix ทำให้ชื่อไฟล์เปลี่ยนจริง tool จึงต้องเทียบชื่อโดยรวม prefix/suffix ด้วย
- ผู้ใช้อนุมัติ (2026-11-30, "เขียนตามที่แนะนำ"): ใช้ `ExportSketchUp.exe`; เพิ่มเหล็กเข้าการเลือกชั่วคราว (ไม่เกิน 1,000 เส้น); อ่านไฟล์กลับมาเทียบด้วย GUID; ไม่บังคับปิดโปรแกรมและไม่เริ่มซ้ำ; `settings` ของ DWG/DXF; `allowedExportDirs` + `output_dir` ในคำสั่งส่งออกทุกตัวรวม `tekla_run_report`

### 10.2 ลำดับงานและความเสี่ยง

| Phase | ขั้นแรก | งานหลัก | ความเสี่ยง |
|---|---|---|---|
| 9 | spike S9: set, เหล็กลูก, cover, 6 รูปแบบ | `kind` default `set`; tool modifier/addition 4 ตัว; `tekla_get_rebar_details`; modify/move/copy/delete/quantity/export รองรับ set | สูง: เป็นครั้งแรกที่สร้าง set ผ่าน API; ถ้าเหล็กลูกไม่เกิดหลัง commit จะ read-back ไม่ได้; ปริมาณอาจนับซ้ำ (set + เหล็กลูก) |
| 10 | spike S10: CastUnitType ของชิ้นที่ MCP สร้างไปแล้ว | ฟิลด์ของ part; polybeam; แก้ geometry และ grid; transform; project info | กลาง: ถ้าเปลี่ยนค่าเริ่มต้นของ CastUnitType จะกระทบผู้ใช้เดิม ต้องให้ผู้ใช้เลือก |
| 11 | ไม่มี | ฟิลด์ของ group/single; mesh; splice; `tekla_check_rebar`; แก้ read-back ของ create เดิมให้เทียบทุกค่า | กลาง: วัด cover จาก solid ได้เฉพาะกรณีง่าย |
| 12 | ไม่มี | cut, fitting, chamfer, part features, ถอดชิ้นออกจาก assembly | ต่ำ |
| 13 | spike S13: รายชื่อ component และ attribute ใน SE_Asia | สร้าง/อ่าน component; แก้ bolt, weld, component | กลาง: ไม่มี API list ชื่อ attribute; ผลลัพธ์ขึ้นกับ plugin ของ component |
| 14 | spike S14: open/save/reopen | drawing objects, marks, views, dimensions, arrange | สูง: หลายคำสั่งอาจต้องเปิด drawing (ช้าและชนกับงานผู้ใช้); revision ไม่มี API |
| 15 | spike S15: clash rebar/bolt, แบบหล่อ, numbering settings | ขยาย validate, clash, export, quantity | กลาง |
| 16 | spike S16: SKP ผ่าน macro | SKP; output path; settings ของ DWG | สูง: SKP อาจทำไม่ได้เลย |

กติกาที่ใช้ทุก phase:
- ขั้นตอน: commit ก่อนเริ่ม → build → unit test → integration test บนโมเดลสำเนา (ขออนุญาตก่อน apply) → อัปเดต `docs/TOOLS.md` และ `docs/SAFETY.md` → รายงาน → รออนุมัติ
- ต้องถามก่อน push ทุกครั้ง
- tool เขียนโมเดลใหม่ทุกตัวใช้ใน `tekla_batch_execute` ได้ ตัวที่สร้างวัตถุใหม่ต้องอยู่ใน `CreatingTools` เพื่อให้อ้าง `{{stepN.guid}}` ได้
- cover, hook, spacing และ lap รับจากผู้เรียกเท่านั้น ไม่ฝังค่ามาตรฐานในโค้ด
- E1–E5 ไม่ทำจนกว่าผู้ใช้สั่ง

## 11. รอบสี่ (Phase 17–20): ร่าง ยังไม่อนุมัติ (2026-12-03)

เป้าหมายจากผู้ใช้: ย้ายสิ่งที่คำนวณได้แน่นอน ตรวจซ้ำได้ หรือเป็นทางแก้ข้อจำกัดของ Tekla/API ออกจาก skill `tekla-rc-direct-modeling` มาไว้ใน MCP ส่วนการตัดสินใจทางวิศวกรรม (ตาราง cover และรัศมีดัดตาม วสท. และนโยบายถาม-ยืนยัน) ยังอยู่ใน skill

ตรวจจากเอกสาร API ที่มากับ NuGet 2026.0.3 (`Tekla.Structures.Model.xml`, `Drawing.xml`, `Catalogs.xml`), ไฟล์ของ environment และโค้ดปัจจุบัน ยังไม่ได้รันอะไรใน Tekla สัญลักษณ์ใช้แบบเดียวกับ §10

### 11.1 ผลตรวจ API และโค้ด

**หมวด T: drawing template `REBAR_sequence`**
- ✅ T1: ไฟล์ใน SSMC_Tekla มีครบ 63 ไฟล์ใน `attributes` และ 1 ไฟล์ใน `templates` ใน `Rebar-from-MCP` มี 62 ไฟล์ที่เทียบได้ และตรงกับต้นฉบับทุกไบต์
- ✅ T2: งานนี้คัดลอกไฟล์อย่างเดียว ไม่ต้องใช้ Tekla API
- ⚠️ T2: ข้อจำกัดของไฟล์
  - `standard.cud`, `standard.vi` และ `standard.cud.more` ชนชื่อกับไฟล์ที่โมเดลมักมีอยู่แล้ว กติกาห้ามเขียนทับจะทำให้ข้ามไฟล์เหล่านี้ และ drawing จะไม่ใช้ layout `REBAR_sequence`
  - `PaperSizesForDrawings.dat` และ `MOS.PdfPrintOptions.xml` มีผลกับทุก drawing ของโมเดล
- ⚠️ T2: layout เรียก template ของ environment
  - `drawing_title_cu` และ `company_info` มีใน SE_Asia
  - `company_logo` และ `rebar_schedule` มีแค่ใน environment อื่น
  - `rebar_bending_shape_codes` ไม่พบในเครื่องนี้
  - `.lay` เป็นไฟล์ binary จึงบอกไม่ได้แน่ชัดว่า layout ไหนใช้ template ไหน
- ❌🧪 T3: `View.ViewAttributes` มีแค่ `LoadAttributes(name)` และ property ทั่วไป ไม่มี property ของ view filter หรือ object level settings
  - `step_N.vi` อ้างไฟล์อื่นตามชื่อ: `vfilter.in_file "step_N"` และ `Classifiers.aInFile "Step-N"`
  - `step_1.vi` อ้างแค่ช่องว่าง filter ของ step 1 จึงอยู่แค่ใน `step_1.vi.filter`
  - ผู้ใช้ทดลองแล้วว่า API โหลดแค่ไฟล์ `.vi` (เพื่อยืนยันว่าตรงกับ API นี้จริง ต้องทำ spike S17)
- ✅ T3 spike S17 (`Probe24`, 2026-12-03, โมเดล `Rebar-from-MCP`, F1 มี rebar set ลำดับ 1 = 2 set และลำดับ 2 = 2 set; วัดจำนวนเหล็กใน view และสีเส้นจาก `VisibleLines.TrueColor`; drawing ทดสอบถูกลบทุกครั้ง):
  - A1 `CreateFrontView(..., new ViewAttributes("step_1"))`: **ไม่โหลด filter และสี** (เห็น 4 set สีน้ำเงินทั้งหมด ต้องเป็น 2 set สีแดง)
  - A2 `view.Attributes.LoadAttributes("step_N")` + `view.Modify()` กับ view ที่มีอยู่: **โหลดทั้ง filter และสี** (step_1 → 2 set สีแดง; step_2 → 4 set: แดง 2 น้ำเงิน 2) และคงอยู่หลัง close(save) + เปิดใหม่
  - B: `.cud` ที่ `dv.aCreate3dViewAttrib "step_1"` → 3D view มี 2 set สีแดง (ใช้ได้) ส่วน `standard.cud` ของ template ให้แค่ 3D view (step_6) และ Tekla รายงาน `Incorrect aDrawingViews string ... converting it` ใน `DrawingAttributesConverter_ErrorLog.txt` แล้วเขียน `new_standard*` เอง ไฟล์ `new_standard*` ใน SSMC_Tekla จึงเป็นไฟล์ที่ Tekla สร้าง ไม่ต้องเก็บใน repo และ view ของ step 1–6 ใน `aDrawingViews` ไม่ถูกสร้าง
  - D: `ReinforcementBase.Attributes.LoadAttributes("Rebar-Red")` + `Modify` ต่อชิ้น: false ทั้ง 6 ชิ้น (`ReinforcementSetGroup`)
  - สรุป: T3 ทำด้วย API ได้ (สร้าง view แล้ว `LoadAttributes` + `Modify`) ไม่ต้องใช้ macro (วิธี C) สาเหตุที่สีแดงไม่ขึ้นคือวิธีสร้าง view ด้วย `ViewAttributes(name)`
- 🧪 T4: ใช้วิธี A2 สร้าง view ทีละ step เอง ส่วน section view และมิติใช้ API เดิมของ Phase 14 ได้
- ✅ T5: `DrawingUpToDateStatus` มี `DrawingWasCloned`, `DrawingWasClonedFromCloud` และสถานะอื่นอีก 13 ค่า ตรวจแบบเดิมของ mark เดียวกันก่อนสร้างได้ แต่ Tekla ไม่บอกเหตุผลเมื่อปฏิเสธ จึงทำได้แค่**เดาสาเหตุจากสถานะ** และต้องเขียนในผลลัพธ์ว่าเป็นการเดา
- ⚠️ T4: เรื่องสีแดง (ข้อ 4 ของคำขอแรก): หมายเลขสีและไฟล์ตรงกัน และ `used_custom_colors.clr` มีขนาด 0 ไบต์ทั้งสองโมเดล สาเหตุที่น่าจะเป็นคือไม่ได้โหลด object level settings (T3) ยังไม่ได้พิสูจน์

**หมวด A: ความถูกต้องของการตรวจ**
- ✅ A1: พบสาเหตุในโค้ด
  - `create_rebar` วัด cover ด้วย `RebarMath.Cover` ซึ่งใช้ `PlaneDistance` แบบ `Math.Abs` กับระนาบของ leg face ไม่ใช่ผิวของชิ้น จึงไม่รู้ว่าเหล็กอยู่ด้านในหรือนอก
  - `tekla_check_rebar` มี `CoverToFaces` ที่วัดแบบมีเครื่องหมายเทียบผิวของ solid และเช็กจุดในชิ้นด้วย `Inside` อยู่แล้ว ให้ใช้ตัวนี้ใน verification แทน
- ✅ A2: `RebarItem.ActualDiameter` และ `NominalDiameter` มีใน catalog และ `RebarGeometry.Diameter` มีต่อเส้น ส่วน shape code ใช้ report property `SHAPE` ที่ Phase 15 อ่านอยู่แล้ว (`RebarGeometry.Shape` ต้องตรวจว่าเป็นค่าเดียวกันไหม)

**หมวด B: preview ที่บอกผลจริง**
- 🧪 B1: `RebarSpacing.SpacingType.TARGET` และ `TargetSpace` มีใน API แต่สูตรปัดของ Tekla (ตัวอย่างจากผู้ใช้: 878/175 → 5 ช่อง, 1378/175 → 8 ช่อง) ต้องวัดหลายกรณีก่อน เช่นค่าครึ่งพอดี และ start/end offset
- 🧪 B2: ระยะ 25 mm จากผิวเป็นค่าเริ่มต้นของ Tekla ที่ spike S9 พบแล้ว ต้องวัดว่าสูตร `ผิว − (c + d_actual/2)` ให้ cover ปลายเส้นตรงทุกขนาด
- ✅ B3: คำนวณจากค่าที่รู้ได้ (`BendingRadius` ของ set และ `ActualDiameter`) ไม่ต้องใช้ API ใหม่
- 🧪 B4: ต้องทดลองว่า end detail แบบไหนให้ shape code อะไร และหาวิธีที่ได้ BS 8666 shape 21
- ✅ B5: แก้ใน `BatchTool` (ฝั่ง server) ไม่ต้องใช้ Tekla API

**หมวด C: tool ระดับสูง**
- ✅🧪 C1: ใช้ API ของ Phase 9 และ 11 ได้ทั้งหมด ค่า 100 mm ของ modifier, R, cover และทิศชั้นนอกต้องรับจากผู้เรียก (ตามกติกาไม่ฝังค่ามาตรฐาน) ต้องทำ A1 และ B2 ก่อน
- ✅🧪 C2: UDA ของ "Concrete covers for rebar sets" อยู่ใน `Environments\common\system\objects_rebar_set.inp` (ชื่อหัวข้อใน `bin\messages\joints.ail` คือ `albl_Concrete_covers_for_rebar_sets`): `__CovThickCoordSys` (option ที่มี `j_Global` และ `j_Local`; ไฟล์มี `value("", 2)` แต่ค่าตัวเลขที่ Tekla เก็บจริงต้องอ่านจากโมเดล), `__CovThickTop`, `__CovThickBottom`, `__CovThickSides`, `__CovThickFront`, `__CovThickBack`, `__CovThickStart`, `__CovThickEnd` (distance) ต้อง spike ว่า `SetUserProperty` กับชื่อที่ขึ้นต้นด้วย `__` ใช้ได้ และ set ที่มีอยู่ปรับตามทันทีไหม
- ✅ C3: แปลง `size_x_mm` และ `size_y_mm` เป็น profile และตำแหน่งในฝั่งโค้ด
- ✅ C4: ใช้ `settings.json` ที่มีอยู่ (`Settings`) แต่ค่า SD→DB และ SR→RB เป็นค่าของผู้ใช้ ไม่ใช่ค่าในโค้ด

**หมวด D: ภาพและไฟล์**
- ❌ D1: ไม่มีคำสั่ง public สำหรับจับภาพ พบแค่ `Model.UI.SnapshotSettings` (public) กับ `ModelInternal...CreateViewSnapshotToFile` (internal) และไม่พบ macro ที่มากับ Tekla ทางเลือก:
  - (a) เรียก internal API ด้วย reflection: อาจพังเมื่ออัปเดต Tekla
  - (b) จับภาพหน้าต่าง Tekla ด้วย Windows `PrintWindow`: ได้ภาพตามที่เห็นบนจอ ไม่ใช่ view ที่เลือก
  - (c) drawing: ส่งออก PDF ด้วย macro เดิม แล้วแปลงเป็น PNG ด้วย `Windows.Data.Pdf` ของ Windows (ไม่ต้องเพิ่ม dependency แต่ต้อง spike จาก .NET 4.8)
- 🧪 D2: MCP ส่งภาพ (`image`) และไฟล์ (`resource` แบบ blob) ในผลลัพธ์ได้ ตอนนี้ server ยังไม่มีชนิดนี้ ต้องตรวจว่า Claude Desktop แสดง PDF ที่ส่งมาแบบนี้ไหม และกำหนดขนาดสูงสุด

### 11.2 ลำดับงานที่เสนอ

| Phase | spike | งานหลัก | ความเสี่ยง |
|---|---|---|---|
| 17 | S17: T3 (A: `LoadAttributes` + `Modify` กับ view เดิม, B: สร้าง drawing ด้วย `.cud` ที่ใช้ `step_6`, C: macro หน้าต่าง view properties), T5 | T1, T2, T3, T5, T4 | สูง: ถ้า A และ B ไม่ได้ ต้องใช้ macro UI ซึ่งช้าและพังง่าย |
| 18 | S18: B1, B2, B4 | A1, A2, B1–B5 | กลาง: A1 อาจทำให้ create ที่เคยผ่านกลายเป็น ok:false |
| 19 | S19: C2 | C1–C4 | กลาง: C1 ขึ้นกับ A1 และ B2 |
| 20 | S20: D1 (b, c), D2 | D1, D2 | สูง: D1 ไม่มี public API |

### 11.2.1 Phase 17 (อนุมัติแผนและเริ่ม 2026-12-03; อนุมัติผลงาน 2026-12-03)

สร้างแล้ว (76 tools, 180 unit tests ผ่าน) `tests\integration\phase17.ps1 -Apply` ผ่านบน `Rebar-from-MCP` (ผู้ใช้อนุญาต 2026-12-03; drawing ทดสอบถูกลบหมด):
- deploy คัดลอก 2 ไฟล์ที่ขาด (`e3.vclassif*`) ข้าม 53 ไฟล์ที่เหมือนกัน และ preview ครั้งที่สองไม่มีไฟล์ต้องคัดลอก
- view 3D ที่โหลด `step_1` ได้ 2 set สีแดง จากนั้นโหลด `step_2` ได้สีแดง 2 set และน้ำเงิน 2 set
- ไฟล์ view settings ที่คัดลอกเข้าโมเดลขณะเปิดอยู่ (`mcp_p17.vi*` ลบแล้ว) ถูกใช้ทันที จึงไม่ต้องเปิดโมเดลใหม่ ไฟล์ชนิดอื่นยังไม่ได้ทดสอบ
- **Tekla ไม่ยอมสร้าง cast unit drawing ใบที่สองของ cast unit ที่มี drawing ที่ up to date อยู่แล้ว** (ไม่ใช่เฉพาะ drawing ที่ถูก clone) และไม่บอกเหตุผล
- mark ของ drawing เป็น `A.1` แต่ `ASSEMBLY_POS` อ่านได้ `A1` รอบแรกจึงหา drawing เดิมไม่เจอ แก้แล้วโดยเทียบทั้ง POS และ PREFIX.SERIAL_NUMBER
- sequence drawing ที่ 1:15 ได้ view `step_1` (2 แดง) และ `step_2` (2 แดง 2 น้ำเงิน) และลบ 3D view เดิมของ `standard.cud` ส่วน preview จะปฏิเสธเมื่อ cast unit มี drawing อยู่แล้ว
- ทดสอบเพิ่ม (`tests\integration\phase17-extra.ps1 [-Steel]`, 2026-12-03): คาน WF400X200X8X13 ทดสอบ `MCP_TEST_P17` ได้ assembly และ single part drawing ใบแรก และ preview ใบที่สองแสดง drawing เดิม Tekla ปฏิเสธใบที่สองทั้งสองชนิด ส่วน single part drawing ได้ mark `[A.3]` (ตำแหน่ง assembly) จึงเทียบ ASSEMBLY ด้วย สำหรับชิ้น คสล. ใน cast unit Tekla ปฏิเสธ assembly และ single part drawing ด้วยข้อความ "The given identifier was not of an existing part/assembly" หลังทดสอบได้ลบ drawing และคานแล้ว
- ⛔ drawing ที่ถูก clone: Open API ไม่มีคำสั่ง clone (`DrawingHandler` ไม่มี) จึงสร้างจาก tool ไม่ได้ และยังไม่ได้ทดสอบ (ต้อง clone ใน UI)
- เทียบภาพ: export sequence drawing เป็น PDF แล้วเปิดดู (หน้าต่าง Tekla ไม่ได้อยู่ด้านหน้า จึงไม่ได้ดูบนจอ Tekla) view `step_1` มีเหล็กสีแดงอย่างเดียว ส่วน `step_2` มีทั้งสีน้ำเงินและสีแดง ตรงกับ `rebar_shown` ทั้งสอง view อยู่ที่ 1:15 และตาราง bending schedule ของ layout แสดงที่มุมขวาบน ⚠️ mark เหล็กของ `step_2` เกินขอบแผ่นด้านขวา (ตำแหน่ง mark เป็นของ Tekla, tool ไม่ได้จัด) ได้ลบ drawing แล้ว ส่วน PDF อยู่ใน `exports\drawings_p17_seq_check`
- Installer (2026-12-03): build ผ่าน, unit tests 180 ข้อผ่าน และ smoke test ผ่าน จากการรัน ISCC ครั้งที่สองลงโฟลเดอร์ชั่วคราว installer แพ็ก 71 ไฟล์ คือ 15 ไฟล์เดิมและ 56 ไฟล์ใน `templates\` ⚠️ เลขเวอร์ชันยังเป็น 0.3.1 จึงเขียนทับ `dist\TeklaMcp-Setup-0.3.1.exe` ตัวเดิม ตัวที่ติดตั้งไว้และ backup ไม่ได้รับผลกระทบ ควรเปลี่ยนเวอร์ชันก่อนแจก ติดตั้งทับ 0.3.1 แล้วตามที่ผู้ใช้สั่ง (2026-12-03 13:44; backup อยู่ที่ `backup\0.3.1_20261203_134402`) และ restart Claude แล้ว
- ทดสอบผ่าน MCP ของ session นี้ด้วยตัวที่ติดตั้ง (worker เป็นลูกของ server ที่ติดตั้ง):
  - deploy preview: ทุกไฟล์เป็น skip_same 55 ไฟล์
  - sequence drawing 1:15: step_1 แดง 2, step_2 น้ำเงิน 2 แดง 2 และ read-back ตรง
  - preview ของ create_drawing ใบที่สองแสดง drawing เดิมพร้อมคำเตือน ส่วน preview ของ sequence drawing ถูกปฏิเสธ
  - ลบ drawing ทดสอบแล้ว และ audit log มีรายการครบ
- ทดสอบเพิ่มตามที่ผู้ใช้ขอ (ตัวที่ติดตั้ง):
  - deploy แบบ apply: ย้าย `e3.vclassif.copt` ไปไว้นอกโมเดลก่อน แล้ว deploy คัดลอกกลับมา 1 ไฟล์ (ข้าม 54 ไฟล์) และไฟล์ที่ได้ตรงกับไฟล์เดิม
  - create view ด้วย `step_1` ได้แดง 2 และเมื่อ modify view เป็น `step_2` ได้น้ำเงิน 2 แดง 2
  - **บนหน้าจอ Tekla** ตรงกับ `rebar_shown`: view เดิมเป็นสีน้ำเงินทั้งหมด, view `step_1` เป็นสีแดงอย่างเดียว และ view `step_2` เป็นสีน้ำเงินและแดง
  - ปิด drawing โดยไม่บันทึกและลบแล้ว
  - `skip_different`: วางไฟล์ทดสอบที่เนื้อหาต่างไว้แทน `e3.vclassif.copt` (ย้ายไฟล์เดิมออกไปก่อน) ผลคือ preview และ apply แสดง skip_different พร้อมคำเตือน คัดลอก 0 ไฟล์ และไม่เขียนทับไฟล์ทดสอบ จากนั้นคืนไฟล์เดิมแล้ว (hash ตรงกับ template) และ preview กลับเป็น skip_same 55 ไฟล์ หมายเหตุ: `bytes` ในแถว skip_different เป็นขนาดไฟล์ของ template ไม่ใช่ของไฟล์ในโมเดล
- T1: `templates\drawing\REBAR_sequence\{attributes,templates}` (54 + 1 ไฟล์จาก SSMC_Tekla, ไม่รวม `new_standard*` ที่ Tekla สร้างเอง) + `README.md`; build คัดลอกไปไว้ข้าง exe และ installer แพ็กด้วย ไม่พบชื่อผู้ใช้หรืออีเมลในไฟล์
- T2: `tekla_deploy_drawing_template` (`Core/DrawingTemplate.cs`): copy / skip_same / skip_different ไม่เขียนทับ (`File.Copy` แบบไม่ overwrite จึงไม่ทับไฟล์ที่เกิดขึ้นระหว่าง preview กับ apply)
- T3: `tekla_create_drawing_view` สร้าง view ด้วยค่าเริ่มต้น แล้ว `LoadAttributes` + `Modify`; `tekla_modify_drawing_view` มี `set.view_attributes`; ทุก view row มี `rebar_shown` (จำนวนเหล็กและสี)
- T4: `tekla_create_sequence_drawing`: 3D view ต่อ step ตาม REBAR_SEQ_NO ของ cast unit, ลบ view ที่ drawing settings สร้าง, วางเป็นตารางบนแผ่นหรือตาม `positions_mm`; **ไม่ได้ทำ** Section A และมิติ (ตำแหน่งตัดเป็นการตัดสินใจของผู้ใช้ ใช้ tool เดิมได้) และไม่ได้วางตามตำแหน่งต้นแบบ (ต้นแบบอยู่ใน SSMC_Tekla ซึ่งต้องเปิดเพื่ออ่าน)
- T5: `tekla_create_drawing` แสดง drawing ชนิดและ mark เดียวกัน (`MarkPosition` เทียบ POS และ PREFIX.SERIAL_NUMBER) พร้อมสถานะ และใส่เป็นสาเหตุที่เป็นไปได้ (เดา) เมื่อ Tekla ปฏิเสธ
- skill `tekla-rc-direct-modeling` อยู่ในโฟลเดอร์ plugin ของ Claude Desktop จึงไม่แก้ในที่เดิม ส่วนที่ควรตัดอยู่ในรายงาน phase

### 11.2.2 Phase 18: spike S18 (`Probe25`, 2026-12-03, ผู้ใช้อนุญาต)

การทดสอบ:
- โมเดล `Rebar-from-MCP` ชิ้นทดสอบ `MCP_S18_BEAM` ขนาด 1000 (x) x 1500 (y) x 800 (z) ที่ x 100 ม. เท่ากับ F1
- เหล็ก SD40 20 (และ 12) ส่วน rebar set เดิมในโมเดลใช้ R 240
- รัน 3 รอบ (`run`, `run2`, `run3`) แต่ละรอบลบของที่สร้างหมด และในพื้นที่ทดสอบไม่เหลือวัตถุ (0) โดยไม่ได้บันทึกโมเดล

ผล:
- ✅ A2: catalog มี `ActualDiameter` ของ SD40 ครบ คือ 10→12, 12→14, 16→18, 20→22, 25→29, 28→32, 32→36 และ `RebarGeometry.Diameter` ของเหล็กที่สร้างได้ 22 (ขนาด 20) ส่วน `RebarGeometry.Shape` เป็นรูปเส้น ไม่ใช่ shape code ซึ่งอ่านจาก `SHAPE`
- ✅ B1: กฎของ spacing แบบ target คือ จำนวนช่อง n = ceil(L/s − 0.1) ระยะจริง = L/n
  - ถ้าเศษน้อยกว่า 0.1 ปัดลง และที่ 0.1 พอดีปัดขึ้น (892.4/175 → 5, 892.5 → 6)
  - ตรงทุกกรณีที่วัด: s = 100, 175, 300; 3, 5, 8 ช่อง; ขนาด 12 และ 20 จึงไม่ขึ้นกับขนาดเหล็ก
  - ตัวอย่างของผู้ใช้: 878 → 5 ช่อง (175.6), 1378 → 8 ช่อง (172.25)
  - L คือระยะระหว่างศูนย์กลางเหล็กเส้นแรกและเส้นสุดท้าย (offset แบบ exact วัดถึงศูนย์กลาง)
  - ยังไม่ได้ทดสอบ: หลาย zone, offset แบบ minimum และ L < s
- ✅ B2: ปลายเหล็ก (bar ตรง ขนาด 20 ที่ contour ยื่นถึงผิวด้านปลาย)
  - contour ที่ผิวพอดี: ปลายเหล็กอยู่ห่างผิว 25 (ค่าเริ่มต้นของ Tekla)
  - contour เยื้องเข้า 25 ได้ 25, เยื้อง 50 ได้ 50 และเยื้อง 61 ได้ 61 คือปลายเหล็กอยู่ที่ขอบ contour
  - เหล็กตรง: cover ปลาย = ระยะเยื้อง ขอบ contour จึงควรเป็น ผิว − c
  - เหล็กที่มีขอ (custom R60): ศูนย์กลางขาขออยู่ที่ขอบ contour
    - contour เยื้อง 25 ได้ผิวขาขอห่างผิว 14 และเยื้อง 61 ได้ 50
    - contour ที่ผิวพอดี ได้ผิวขาขอห่าง 25 (ศูนย์กลาง 36)
    - **สูตรของผู้ใช้ ขอบ = ผิว − (c + d_actual/2) ถูกสำหรับขาขอ** และตรงกับเคส 25/14 ของผู้ใช้
  - ความสูงขอ custom = ศูนย์กลางเหล็กล่าง + R + d/2 + L (R60 L300: 61 + 60 + 11 + 300 = 432)
- ⚠️ B2: end detail modifier ใช้ได้เมื่อเส้น modifier ตัดผ่านตัวเหล็ก (ที่ปลายเหล็กหรือห่างปลายเข้ามา 100 ใช้ได้ทั้งคู่) ถ้าเส้นอยู่นอกปลายเหล็ก (x = 1 ขณะปลายเหล็กอยู่ที่ 25 หรือ 61) Tekla รับ Insert แต่ไม่ใส่ขอ และเหล็กยังเป็นเส้นตรง
- ✅ B4: shape code ที่ได้

  | กรณี | SHAPE | DIM |
  |---|---|---|
  | เหล็กตรง | `00` | |
  | custom_hook 90 ปลายเดียว (R60) | `12` | A 382, B 950 |
  | custom_hook 90 สองปลาย R60 | **`99`** | A/B/C = 0 (ทุกตำแหน่ง contour และแม้ R ของ set = 60) |
  | custom_hook 90 สองปลาย R240 (= R ใน catalog) | **`21`** | A 562, B 950, C 562 |
  | hook_90_degrees มาตรฐานสองปลาย | **`21`** | A 362, B 950/900, C 362 |

  สรุป: ได้ shape 21 เมื่อรัศมีขอเท่ากับรัศมีดัดใน catalog หรือใช้ขอมาตรฐาน ส่วน R60 ที่น้อยกว่า catalog ได้ 99 (ไม่ได้ทดสอบ R อื่นระหว่าง 60 และ 240)
- ❌ B4: เหล็ก U จาก 3 leg face (ผิวปลาย + ผิวล่าง + ผิวปลาย) ได้เหล็กตรง `00` ทั้งสองแบบที่ลอง (end face reversed และเรียงผิวล่างก่อน) Tekla ไม่สร้างขาจาก leg face ปลาย ยังไม่ทราบสาเหตุ

### 11.2.3 Phase 19: spike S19 (`Probe26`, 2026-12-03, ผู้ใช้อนุญาต; อนุมัติผลงาน 2026-12-03)

การทดสอบ: โมเดล `Rebar-from-MCP` คานทดสอบตามแกน +x ที่ x 100 ม. (ผิว y −750) รัน 3 รอบ (`read`, `run`, `run2`) แต่ละรอบลบของที่สร้างหมด (เหลือ 0) ไม่ได้บันทึกโมเดล

ผล:
- ✅ C2 ชื่อ UDA อ่านจาก `Environments\common\system\objects_rebar_set.inp` (แท็บ "RebarSet" ของ concrete beam, column และอื่น ๆ): `__CovThickCoordSys` (option: "", j_Global, j_Local), `__CovThickTop`, `__CovThickBottom`, `__CovThickSides`, `__CovThickFront`, `__CovThickBack`, `__CovThickStart`, `__CovThickEnd`
- ✅ `SetUserProperty(name, int|double)` คืน true แล้ว `Modify` + `CommitChanges` ใช้ได้ `GetUserProperty` อ่านกลับได้ (coord เป็น int, ระยะเป็น double) แต่ `GetAllUserProperties`, `GetIntegerUserProperties` และ `GetDoubleUserProperties` **ไม่แสดง** ค่าเหล่านี้ และอ่าน coord เป็น string คืน false
- ✅ rebar set ที่มีอยู่ปรับตามทันทีหลังแก้ชิ้นและ commit โดยไม่ต้องแก้ set
- ✅ leg face แบบ FROM_CONCRETE_COVER (AdditonalOffset 0): cover ตาม UDA (bottom 70 → 70, 80 → 80) ถ้าไม่มี UDA ได้ 25
- ⚠️ leg face แบบ FROM_LEGFACE_BAR_EDGE + AdditonalOffset 50: cover ของ leg ยังเป็น 50 แต่**ปลายเหล็กตาม UDA ด้วย**
- ✅ ค่า coord: **0 = Global** (ปลายทิศ x และผิว y −750 ได้ sides 55, ล่าง bottom 71, ปลายบน top 61); **1, 2 และ 3 ทำงานเป็น Local** (ปลาย x = start 43 / end 44, ผิว y −750 = front 41, ล่าง 71, บน 61) รอบแรก coord 1 ที่ไม่ได้ตั้ง start/end ได้ปลาย 25 (ค่าเริ่มต้น)
- ❓ ปลายล่างของเหล็กใน set ด้านข้างอ่านได้ 60 ทุกกรณี (ไม่ใช่ bottom 71) ยังอธิบายไม่ได้
- ✅ guideline offset แบบ exact ของ B1 ไม่ขึ้นกับ cover ของชิ้น (ด้าน y 89 = 100 − 11)
- ยังไม่ได้ทดสอบ: `end_cover` ของ Phase 18 ร่วมกับ start/end/sides ของชิ้น, ค่า local กับคานที่หมุน, column
- สร้างแล้ว (78 tools, 208 unit tests) `tests\integration\phase19.ps1 -Apply` ผ่านบน `Rebar-from-MCP` (ผู้ใช้อนุญาต 2026-12-03, ลบของทดสอบหมด): เสา size 1000x1500 ได้ solid 1000 x 1500 x 800; footing rebar 12 objects ใน 1.9 วินาที เหล็ก 9/6/9/6 เส้น cover ต่ำสุด 50 ทุก set ปลายขอล่างที่ z 250 บนที่ −450; shape 12 หลังใส่ขอปลายแรก และ 99 หลังครบสองปลาย (R 60 ≠ 40 ใน catalog ตามที่เตือน); cover local 61/71/43 อ่านกลับตรง
- ทดสอบเพิ่ม (`phase19-extra.ps1`, ผู้ใช้ขอ): ตั้ง global sides 55 บนฐานที่มีเหล็ก C1 แล้ว **Tekla ตัดเหล็กเส้นริมทิ้ง** (9 → 7, 6 → 4 เพราะศูนย์กลางเหล็กริมห่างผิวข้าง 61 < 55 + d/2) ปลายขอและระดับไม่เปลี่ยน; tool จึงเตือนใน preview และรายงานจำนวนเหล็กก่อน/หลังทุก set ตอน apply; คานแนว +y: local start 43 / end 44 ได้ปลายตรงผิวต้น/ปลาย, global sides 55 ได้ปลาย 55 ทั้งสองข้าง และ cover ของ leg face 50 คงเดิม; ดูบนจอ Tekla: ขอล่างชี้ขึ้น ขอบนชี้ลง ขาอยู่ในคอนกรีต ขาบน/ล่างทับกันตามที่เตือน
- ทดสอบเพิ่มรอบ 2 (ส่วน C ของ `phase19-extra.ps1`): ฐานขนาด F3 1000x1800x800, `outer_direction: "y"`, `spacing_type: "exact"`, R 40 (= รัศมี catalog) → ชั้นนอกวิ่งแนว y ขาขออยู่ที่ y ±839 ปลายขอ z 250, เหล็ก 6/10 เส้นต่อชั้น (exact 175 วางจากต้นเส้น เศษไปอยู่ปลาย), shape 21 ทุกเส้นทั้ง 4 ชั้น, cover ต่ำสุด 50 ทุกชั้น, apply 1.8 s; preview เตือนส่วนโค้งชนเหล็กริมชั้นใน (7.7 mm < d 22 เมื่อ R 40; 15.3 เมื่อ R 60); คานแนวนอน (กล่องตั้งฉากแกน) ถูกรับเป็น father ได้ (tool ไม่ตรวจว่าเป็นฐานราก)
- ทดสอบเพิ่มรอบ 3 (ส่วน D): ปฏิเสธถูกต้องทุกกรณี: C3 ขนาด + profile, ขนาดกับเหล็ก SS400, ให้แค่ size_x; C1 ฐานที่หมุน 30°, cover 380 บนฐานลึก 800 (ขอทุกชั้นยาว ≤ 0), outer_direction z; C2 กับชิ้นเหล็ก, sides กับ local. พบ: (1) C1 **ไม่ตรวจวัสดุ** preview รับกล่องเหล็ก SS400 ได้ (`tekla_create_rebar` เดิมก็ไม่ตรวจ); (2) cover 350 บนฐาน 800 กับ R 40 ผ่าน (ขอยาว 16-38 mm) เพราะตรวจแค่ขอยาว > 0; (3) set ที่มี `end_cover` 70 แล้วตั้ง local start 43 / end 44 ที่ชิ้น ปลายเหล็กยังอยู่ที่ ±430 (end_cover ชนะ) และ `tekla_check_rebar` ไม่พบปัญหา
- แก้ตามที่ผู้ใช้สั่ง (2026-12-03): C1 ปฏิเสธชิ้นที่ไม่ใช่คอนกรีต (`TeklaQuery.IsConcrete` ใช้ร่วมกับ C2/C3); เพิ่ม `min_hook_length_mm` (ไม่บังคับ ไม่มีค่าเริ่มต้น) ให้ preview เตือนแนวที่ขาขอสั้นกว่าค่านี้. 209 unit tests; `phase19-extra.ps1` ผ่าน (กล่องเหล็ก SS400 ถูกปฏิเสธ, cover 350 + R 40 + min 100 → เตือน 4 แนว ขอ 38/16 mm) และ `phase19.ps1 -Apply` ผ่านอีกครั้ง
- ทดสอบเพิ่มรอบ 4 (ส่วน E): C1 ส่ง name `DB20` + class 5 → เตือนเรื่องตัวเลขในชื่อ และอ่านกลับได้ครบ 4 set; C2 กับ 2 ชิ้น (ชิ้นหนึ่งไม่มีเหล็ก) + GUID ซ้ำ → นับครั้งเดียว อ่านกลับ global top/bottom 50 ได้ทั้งสองชิ้น จำนวนเหล็กไม่เปลี่ยน (top/bottom 50 = cover ของ leg face); เปลี่ยนเป็น local front 40 → ค่า top/bottom 50 เดิมยังอยู่และใช้ต่อใน local (local ก็มี top/bottom) preview แสดงค่าเดิมใน `from`; ปฏิเสธถูก: รายการปนเหล็ก, GUID ที่ไม่มี (C1, C2), C1 ใน batch; C3 ใน batch preview ได้ (400*700)
- ทดสอบ C4 กับ settings.json จริง (`tests\integration\phase19-c4.ps1`, ผู้ใช้สั่ง "ทดสอบต่อ" 2026-12-03): สคริปต์สร้าง `%LOCALAPPDATA%\TeklaMcp\settings.json` = `{"rebarNameByGradePrefix": {"SD": "DB", "SR": "RB"}}` เฉพาะเมื่อยังไม่มีไฟล์ (ไม่มีอยู่ก่อน) แล้วลบทิ้งใน `finally` (ลบแล้ว); server ที่เริ่มหลังสร้างไฟล์: `tekla_create_rebar` SD40 ไม่ส่ง name → preview name `DB`, ส่ง `MINE` → คง `MINE`, ส่ง `""` → ว่าง (ถือว่าผู้เรียกให้ชื่อแล้ว); `tekla_create_footing_rebar` ไม่ส่ง name → apply แล้วอ่านกลับ `DB` ครบ 4 set; ไม่ได้ทดสอบ SR → RB เพราะ rebar catalog ของ SE_Asia ไม่มีเกรด SR (unit test เท่านั้น)

### 11.2.4 Phase 20: spike S20 (`spike\PdfSpike`, 2026-12-03; อ่านอย่างเดียว ไม่แก้โมเดล; อนุมัติผลงาน 2026-12-03)

- ✅ D1 (c) PDF → PNG ด้วย `Windows.Data.Pdf` จาก .NET 4.8 ได้ **โดยไม่ต้องเพิ่ม dependency**: อ้าง `C:\Windows\System32\WinMetadata\Windows.{Foundation,Data,Graphics,Storage}.winmd` (มีในทุก Windows 10/11)
  - เครื่องนี้ไม่มี Windows SDK (ไม่มี `Windows.winmd` รวม) จึงใช้ `System.Runtime.WindowsRuntime` (`await`, `AsStream`) ไม่ได้ ใช้การรอแบบวน `IAsyncInfo.Status` แทน และเขียน PNG ลงไฟล์ด้วย `StorageFile.OpenAsync` + `RenderToStreamAsync`
  - หน้าทดสอบที่เขียนเอง (A5, กรอบ + ข้อความ) 1200 px: 0.3 s ได้ภาพถูกต้อง; PDF แบบงานจริง 2 หน้า 2400 px: 0.5-0.6 s ต่อหน้า (ไม่ได้เปิดดูภาพ เพราะเป็นไฟล์ของผู้ใช้)
  - **โปรแกรมล้มตอนปิด** (0xC0000005 ใน `atidxx64.dll` = driver Direct3D ของ AMD ที่ตัว render ใช้) หลังเขียนไฟล์ครบแล้ว แม้ `GC.Collect` ก่อน; จบด้วย `TerminateProcess(self, 0)` แล้วไม่ล้ม → ถ้าใช้ ต้อง render ใน process ลูกที่จบตัวเอง ไม่ใช่ใน worker
  - ยังไม่ได้ทดสอบกับ PDF ของ drawing Tekla (`Rebar-from-MCP` ไม่มี drawing)
- ✅ D1 (b) `PrintWindow(hwnd, PW_RENDERFULLCONTENT)` กับหน้าต่าง Tekla: ได้ภาพทั้งหน้าต่าง (1936x1048, 85 ms) และ child ของ view (`MyFakeWindow1` ใต้ `AfxFrameOrView140` "View 1 - 3d", 1396x840, 40 ms) **รวมชิ้นงาน 3D, เหล็กเสริม, grid** ตรงกับภาพหน้าจอ; flag 0 ก็ได้ภาพ
  - ได้ภาพตามที่ view แสดงอยู่ (มุมมอง/zoom ของผู้ใช้) ระหว่างทดสอบกด `Home` (zoom original) ใน view ของผู้ใช้ 1 ครั้งเพื่อให้เห็นชิ้นงาน
  - ยังไม่ได้ทดสอบ: หน้าต่างถูกบัง/ย่อ, หลาย view, จอ DPI อื่น, การเลือก view/zoom ด้วย API (`ViewHandler`) ก่อนจับภาพ
- 🧪 D2: server ตอนนี้ตอบแค่ `text` + `structuredContent`; MCP มี content แบบ `image` (base64 + mimeType) และ `resource` (blob) ตั้งแต่ 2024-11-05 ต้องลองว่า Claude Desktop/Code แสดงภาพ/PDF จาก tool ได้จริง (ต้อง restart Claude หลังมี tool)
- ผู้ใช้เลือก D1 = (b) และ (c) ทั้งคู่ (2026-12-03)
- สร้างแล้ว (79 tools, 213 unit tests):
  - `tekla_capture_model_view` (READ, `Core/WindowCapture.cs`): PrintWindow ของ view ที่เปิดอยู่ (เลือกด้วย `view_name`, ไม่ใส่ = view เดียวหรือ view ที่ active ตามชื่อหน้าต่าง Tekla) คืนภาพเป็น MCP `image`; `folder_name` บันทึก PNG ลงโฟลเดอร์ใหม่ `capture_<name>` (ไม่เขียนทับ); ทำงานใน server ไม่ใช้ Tekla API
  - `tekla_export_drawings` `format: "png"` (`Core/PdfImages.cs`): ส่งออก PDF ตามเดิม แล้วแปลงทุกหน้าเป็น PNG ใน process ลูก `TeklaMcp.exe --pdf-to-png <folder> <width>` (`image_width_px` 200-8000 ค่าเริ่มต้น 2000; PDF ยังเก็บไว้; ไฟล์ PNG ที่มีอยู่แล้วไม่เขียนทับ → exit 1); `include_images` (ค่าเริ่มต้น true) คืนภาพไม่เกิน 5 ภาพ ภาพละไม่เกิน 3.75 MB ที่เหลือแสดงใน `images_not_returned`; แปลงไม่สำเร็จ → `png_error` และเก็บ PDF
  - `ToolResult.Images` → `McpServer.ToMcp` ใส่ `{type:"image", data, mimeType:"image/png"}` ต่อจาก text
- `tests\integration\phase20.ps1 [-DrawingId <id>] [-Keep]` ผ่านบน `Rebar-from-MCP` (2026-12-03, ไม่แก้โมเดล): capture "View 1 - 3d" 1396 x 840 ใน 80 ms, ภาพ PNG ขนาดตรงกับ `width_px`/`height_px`, ไฟล์ที่บันทึกตรงกับ `png_bytes`; ปฏิเสธโฟลเดอร์ซ้ำ, ชื่อ view ที่ไม่มี, `output_dir` นอกที่อนุญาต; `--pdf-to-png` กับ test.pdf → 1 ไฟล์กว้าง 1200 ใน 1.0 s, สั่งซ้ำ → exit 1 และไฟล์เดิมไม่เปลี่ยน; `image_width_px` กับ dwg ถูกปฏิเสธ
- ทดสอบกับ drawing จริง (ผู้ใช้อนุญาต 2026-12-03): สร้าง cast unit drawing `[A.1 - 1]` ของ F1 (GUID 5583cf1c…) ผ่าน MCP → `phase20.ps1 -DrawingId` ผ่าน: PDF 1 ไฟล์ + PNG 1 ไฟล์กว้าง 1600 ใน 8.1 s (แปลง 0.52 s) คืนภาพ 1 ภาพ; เปิดดูภาพแล้ว: view 3D เหล็ก, mark, ตาราง bending schedule และลายน้ำ Educational ครบ; ภาพ capture ของ view 3D แสดงฐาน 3 ตัว + grid ตรงกับจอ; ลบ drawing แล้ว (list = 0) และลบโฟลเดอร์ผลทดสอบ
- ทดสอบผ่าน MCP ของ Claude (2026-12-03 17:04 หลังติดตั้งและ restart Claude; worker เป็นลูกของ server ที่ติดตั้ง): `tekla_capture_model_view` → Claude แสดงภาพ view 3D ได้ (1396 x 840); สร้าง cast unit drawing `[A.1 - 1]` (ผู้ใช้อนุญาต) → `tekla_export_drawings` png 1600 px → Claude แสดงภาพ drawing ได้ (7.3 s, แปลง 0.51 s, 1 ภาพ) → ลบ drawing แล้ว (list = 0) และลบโฟลเดอร์ผล
- ทดสอบเพิ่ม (ผู้ใช้ขอ 2026-12-03 17:07): หน้าต่าง Claude บัง Tekla ทั้งหน้าต่าง (ทั้งคู่ maximize, Claude อยู่หน้า) → capture ยังได้ภาพ view ครบ (การ capture ทุกครั้งก่อนหน้านี้ก็อยู่ในสภาพนี้); สร้าง cast unit drawing A1, A2 และ GA `P20_GA` (ผู้ใช้อนุญาต) → MCP png 3 แผ่นในครั้งเดียว 1000 px: 3 ภาพถูกแผ่น 17.9 s (แปลง 0.79 s) ภาพเรียงตามชื่อไฟล์ (`png_files`) ไม่ใช่ตามลำดับที่ขอ; GA แบบ standard ไม่มี view (Tekla สร้างเอง); สคริปต์: 8000 px → 8000x5657, 0.64-2.13 MB คืนครบ 3 ภาพ (แปลง 3.7 s), 200 px → 200x141, `include_images: false` → 0 ภาพแต่มีไฟล์ครบ, โฟลเดอร์ซ้ำถูกปฏิเสธ; ลบ drawing ทั้ง 3 แล้ว (list = 0) และลบโฟลเดอร์ผล
- ยังไม่ได้ทดสอบ: เพดานขนาดภาพ 3.75 MB และเพดาน 5 ภาพ (ภาพใหญ่สุดที่ได้ 2.13 MB; drawing 1 แผ่น = PDF 1 หน้า และส่งได้ครั้งละ 5 แผ่น จึงเกิน 5 ภาพได้เฉพาะ PDF หลายหน้า), หน้าต่าง Tekla ถูกย่อ, การแสดงภาพในแอป Claude Desktop (แชท) — ทดสอบแค่ใน Code tab, หน้าต่างถูกบัง/หลาย view/DPI อื่น

### 11.3 สิ่งที่ผู้ใช้ต้องตัดสินใจก่อนเริ่ม
1. อนุมัติแผนนี้และลำดับ phase
2. โมเดลทดสอบ: `Rebar-from-MCP` เป็นสำเนาที่ให้ apply ได้ไหม (SSMC_Tekla อ่านอย่างเดียว) และ T2 ต้องมีโมเดลสำเนาที่ยังไม่มีไฟล์ template
3. T2: เปลี่ยนชื่อ `standard.*` ในชุดที่เก็บใน repo หรือยอมรับว่าข้ามไฟล์ เก็บ `new_standard*` (7 ไฟล์) หรือไม่ และตรวจข้อมูลบริษัทใน `company_info` และ `MOS.*` ก่อนขึ้น GitHub
4. D1: เลือกทางเลือก (a), (b) หรือ (c)
5. skill `tekla-rc-direct-modeling` อยู่นอก repo จะให้แก้ในที่เดิม หรือเขียนเป็นรายการส่วนที่ควรตัดออกให้ผู้ใช้แก้เอง

## 12. Phase 21: รายงานปรับให้ทำงานเร็วขึ้น (`รายงานปรับ Tekla MCP ให้ทำงานเร็วขึ้น.md`, 2026-12-04)

ผู้ใช้สั่ง 2026-12-04: "ทำสิ่งที่ค้างอยู่ทั้งหมด เพื่อแก้ปัญหาตาม Requirement ทีเดียว" ข้อ 6 และ template `MOS` ทำแล้ว (`d3e29ed`, `0483565`)

### 12.1 Spike S21 (`Probe27`, 2026-12-04, Rebar-from-MCP, drawing ทดสอบของ F1 ลบแล้ว)
- **ขนาด view:** drawing ปิดอยู่ `Width`/`Height` = 0, `GetAxisAlignedBoundingBox()` = (0,0)..(0,0), `FrameOrigin` = −origin. เปิดแบบไม่แสดง (`SetActiveDrawing(d, false)`) ได้ค่าจริง: 3D view 216.9 x 168.7 mm, กรอบ = origin + FrameOrigin = bounding box (แผ่นงาน). `RestrictionBox` (พิกัด view) อ่านได้ทั้งปิดและเปิด
- **เวลาเปิด/ปิด:** เปิด 100–230 ms, ปิด (save) 30–37 ms → การเปิด drawing ค้างไว้ข้าม step ของ batch ประหยัดได้ราว 0.25 s ต่อ step จึงไม่ทำ
- **mark เปล่า:** mark ของ `MOS-None` และ rebar mark ที่ front view ของ "standard" สร้างเอง: `Content.Count` = 0, ตำแหน่ง (0,0), กล่อง 0x0 ทั้งปิดและเปิด; mark `MOS` = 15 element มีข้อความและตำแหน่ง
- **เหล็กใน view:** `ReinforcementSetGroup.GetModelIdentifiers()` คืน id ของเหล็กเส้นในโมเดล (6 และ 9 เส้น) ทั้งปิดและเปิด. จุดของเหล็กแปลงด้วย `MatrixFactory.ToCoordinateSystem(View.DisplayCoordinateSystem)` ตรงกับจุดเริ่ม leader ของ mark ที่ Tekla วางเอง 0 mm ทุกอัน
- **mark ทุกชุด:** ใน section view ที่เหล็ก 4 ชุดไม่มี mark: `new Mark(obj)` + `LeaderLinePlacing(จุดบนเหล็ก)` + `InsertionPoint` → Insert true ทั้ง 4, หลัง commit ทุกชุดมี mark, leader และ insertion อ่านกลับตรง
- **ตาราง layout:** Drawing API ไม่มี class ของตารางใน layout (มีแค่ `LayoutAttributes.InternalTableLayoutId`) → ตรวจ view ทับตารางไม่ได้

### 12.2 งาน
- ข้อ 5: ขนาด view จริง (เปิด drawing แบบไม่แสดงเพื่ออ่าน แล้วปิดไม่ save) + เตือน view ล้นแผ่นและทับกัน ใน `tekla_get_drawing_objects`, `tekla_get_drawing` และผลของ tool เขียน drawing
- ข้อ 2: `unmarked_rebar` ใส่ mark ให้เหล็กทุกชุดที่ยังไม่มี mark ที่มองเห็น; จุด leader จากเหล็กในโมเดล; mark เปล่าไม่นับเป็น mark (`tekla_check_drawing_marks` ด้วย); แถว rebar ได้ `model_guid`
- sequence drawing: ตรวจสีตาม step ของแต่ละชุดเหล็ก (ชุด step ปัจจุบันต้องต่างสีจาก step ก่อน, ไม่มีเหล็ก step หลัง); deploy เตือนให้เปิดโมเดลใหม่
- ข้อ 4: `father_part_guids` ใน `tekla_create_footing_rebar`
- ข้อ 3: drawing tools ใน `tekla_batch_execute` (สร้าง drawing/sequence drawing, view, แก้ view ยกเว้นลบ, มิติ, mark, แก้ object, arrange) + `{{stepN.drawing_id}}`, `{{stepN.view_key}}`
- ข้อ 1: ทำผ่าน batch ข้อ 3 ใน call เดียว (ไม่มี tool ใหม่)

### 12.3 ผล (2026-12-04, dev build, ยังไม่อยู่ใน installer, ยังไม่ commit)
- 79 tools (ไม่มี tool ใหม่), 225 unit test ผ่าน (`Phase21Tests`); `tests\integration\phase21.ps1 -Apply` ผ่านบน `Rebar-from-MCP` (สั่งรันยาวโดยผู้ใช้ 2026-12-04; drawing ทดสอบและฐาน MCP_P21_FOOTING 2 ตัวลบแล้ว เหลือ 0)
- batch 6 ขั้น (sequence drawing → front view → section จากพิกัดโมเดล → มิติ 2 เส้น → mark เหล็กในรูปตัด) apply ใน ~11 s ทุกขั้น read-back ตรง
- **front view ของ cast unit หมุน:** ฐานแสดงแกน z ตามแนวนอน ทิศมิติที่ส่งเป็นพิกัด view จึงขนานกับจุดวัด Tekla ตอบ "Object Modifying failed, you need to specify a legal Object in a legal View and Drawing." → เพิ่ม `start_model_mm`/`end_model_mm`, `points_model_mm`, `direction_model` (แปลงด้วย `DisplayCoordinateSystem`) และปฏิเสธทิศที่ขนานกับจุดวัดตั้งแต่ preview
- ขนาด view: ทั้ง 4 view มีขนาดจริง; เตือน "3D view 2 ตัวทับกัน 1.9 x 97.1 mm" ตรงกับภาพ
- **mark:** Tekla ให้ขนาด mark หลัง insert + commit เท่านั้น กล่องอยู่กลางจุด insertion mark ที่มีรูปดัดใหญ่ราว 53 x 30 มม. บนกระดาษ การวางที่ leader + offset (รุ่นแรก) ทับกันและทับ view → apply ใส่ก่อน อ่านขนาด แล้วย้ายเป็นแถวตั้งข้างกรอบ view (`DrawingLayout.Column`, เรียงตามความสูงของ leader, `mark_side`, `mark_gap_mm`) `InsertionPoint` + `Modify` ย้ายได้ leader คงเดิม
- **กรอบ view (`View.GetAxisAlignedBoundingBox`, แผ่นงาน) = Origin + พิกัด view / scale** และห่างจากของใน view ราว 5 มม. (section: ขอบซ้ายกรอบ 255 = 260 − 5 ที่ x view 0) กรอบรวมเส้นมิติและสัญลักษณ์รูปตัด ซึ่งไม่มีกล่องใน API (รุ่นที่ใช้ solid + กล่อง mark วางแถวทับตัว "A" ของรูปตัด; `SectionMarkBase.LeftPoint/RightPoint` เป็นจุดเริ่มของสัญลักษณ์ ตัวอักษรอยู่นอกจุดนั้น)
- ตรวจภาพ PNG: front view และ section mark เรียงเป็นแถว ไม่ทับกัน เส้นชี้ไม่ตัดกัน ไม่ทับสัญลักษณ์ "A"
- ข้อ 4: 2 ฐาน x 12 object ใน ~3.2 s ทุก object บอกฐานของตัวเอง
- ยังไม่ทดสอบ: mark ฝั่งซ้าย (`mark_side: left`, unit test เท่านั้น), view ที่ไม่มี object อื่นนอกจากเหล็ก, mark มากกว่า 4 ชุด, ผ่าน MCP ของ Claude (ทดสอบผ่าน script กับ dev exe), drawing ของ SSMC_Tekla

### 12.4 เหล็ก SD40 / SR24 สำหรับเครื่องอื่น (ผู้ใช้ขอ 2026-12-04, เลือกข้อ 2: installer เพิ่มลง catalog ของ SE_Asia)
- ข้อมูล: `templates\catalog\rebar_th_sd40_sr24.inp` คัดลอกบรรทัด 661–687 ของ `rebar_database.inp` ใน SE_Asia ของเครื่องนี้ (SR24 12 แถว, SD40 14 แถว)
- `TeklaMcp.exe --rebar-grades check|add [file]` (`Core/RebarGrades.cs`): เทียบเกรด + ขนาด + usage เพิ่มเฉพาะแถวที่ขาด สำรองไฟล์ก่อนเขียน อ่านกลับ; ไฟล์ stock เป็นของ SYSTEM จึงต้องใช้สิทธิ์ admin
- installer: task `rebargrades` (ติ๊กไว้) check ก่อน ขอ UAC เฉพาะเมื่อขาด ไม่ลบแถวตอนถอนการติดตั้ง
- ยังไม่ทดสอบ: ทาง UAC ของ installer และเครื่องอื่น; โมเดลที่มี `rebar_database.inp` ของตัวเอง (โมเดล/XS_PROJECT/XS_FIRM) ไม่เห็นแถวนี้

## 13. รายงานปัญหา Tekla MCP 0.4.2 (`Tekla MCP report.md`, งาน RC-MCP 2026-12-04)

ผู้ใช้สั่ง 2026-12-05: "แก้บั๊กโค้ดก่อน" แล้ว "ทำต่อให้ครบก่อน" (ครบทุกข้อแล้วค่อย commit) ทดสอบบนสำเนา `Rebar-from-MCP` (ผู้ใช้อนุญาต 2026-12-05) ห้ามแก้ RC-MCP และ SSMC_Tekla

### 13.1 ทำแล้ว (2026-12-05, dev build)
- โค้ด: D-07 (preview ปฏิเสธ view ใน GA), D-08 (ตรวจการปิด drawing, `left_open`), D-09 (เทียบใบที่เปิดกับใบที่ขอ), D-10 (หา mark ที่ Tekla วางที่อื่น), D-13 (preview ตรวจ mark attributes ใน drawing ที่เปิดแบบซ่อน), M-01 (`uda` ของ rebar set + อ่านกลับ), M-06 (`bbox.mode` inside/intersects), M-08 (ข้อความ not found) — `tests\integration\report-fixes.ps1` ผ่าน
- D-01: spike S22 (`Probe28`): Open API ใส่ reinforcement mark ไม่ได้ (`Mark` ที่ insert เป็น associative note, `LoadAttributes` อ่าน `.note`) → view settings `MOS_marks.vi` (template) ให้ Tekla ใส่ mark MOS เอง (`in_all_views 1`) — `tests\integration\mos-marks.ps1` ผ่าน, ตรวจบนจอแล้ว (mark ครึ่งหนึ่งทับชิ้นงาน ย้ายด้วย `tekla_modify_drawing_objects` ได้)

### 13.2 การตัดสินใจของผู้ใช้ (2026-12-05)
- M-09 / D-13: คงกฎ D15 (batch หยุดที่ step แรกที่ล้ม) ไม่เพิ่ม `continue_on_error`
- P-03: batch ยอมให้ `tekla_add_drawing_dimensions` / `tekla_add_drawing_marks` ที่อ้าง `{{stepN.view_key}}` ของ view ที่ batch สร้าง ใน drawing ที่มีอยู่แล้ว (ตรวจแค่ argument); arrange และการแก้ object เดิมยังต้องมี preview
- D-15: คง `CC_TARGET` ใน MOS แต่ `tekla_check_drawing_marks` เตือนเมื่อระยะจริงของชุดเหล็กต่างจากตัวเลขใน mark
- D-16: เพิ่ม drawing properties (`.cud`) ที่สร้าง Plan/Front/Section ไม่มี 3D view และใช้ `MOS_marks`

### 13.3 Spike S23 (`Probe29`, Rebar-from-MCP, 2026-12-05; drawing ทดสอบ, ไฟล์ cud ชั่วคราว และคาน MCP_S23_BEAM ลบแล้ว)
- ทิศมองของ view = −Z ของ `ViewCoordinateSystem` (Z = AxisX × AxisY); section มองตาม Z ของ view ต้นทาง × ทิศเส้นตัด (โมเดล); `RestrictionBox` z = [−depth_up, +depth_down] โดย depth_up อยู่ทางทิศมอง
- section แสดง rebar set ทุกชุดเต็มทั้ง set แม้ไม่มีเหล็กอยู่ในความลึก (อ่านจาก API; PNG ยังไม่ได้ตรวจ เพราะ section ทดสอบถูก A-A บัง)
- D-02: `Mark.GetRelatedObjects()` → `ReinforcementSetGroup` → `GetModelIdentifiers` → `SingleRebar.GetRebarSet()`
- `dv.coord_sys` ของ F1 (คานแนวดิ่ง): 2 = front มอง (0,−1,0) ตั้งตรง, top มอง (−1,0,0) = รูปด้านข้างตั้งตรง; 0/1/6/7 วางนอน
- GA: `new View(sheet, cs, cs, AABB, "standard").Insert()` ทำงานและอยู่หลัง save + reopen; `Create3dView` ใน GA โยน "This command does not work for GA drawings."
- `.cud`: `dv.aDrawingViews "type,create,label,attrfile,..."` (1 front, 2 top, 3 back, 4 bottom, 5 end, 7 section, 16 3D; SE_Asia ใช้ create 2 = yes)

### 13.4 ผล (2026-12-05, dev build, ทดสอบบน Rebar-from-MCP ด้วย `tests\integration\report-fixes2.ps1`: 19 ข้อผ่าน, ของทดสอบลบหมด)
- D-03: section รับ/คืน `look_direction_model` (สลับปลายเส้นตัดเมื่อทิศกลับ, `cut_line_reversed`), อ่านความลึกกลับ; D-06/D-07: kind `model` (ทิศมอง + กล่องโมเดล) ใน GA และ cast unit
- D-04: **view settings ที่มี `size_mode 1` (เช่น `step_6`) ทำให้ section ยาวเต็มชิ้น (100/100 → 500.5/300.5) และใส่ `RestrictionBox` กลับไม่ติด** สำเนา `step_6` ที่แก้เป็น `size_mode 0` ได้ 100/100 และสียังถูก Open API ไม่มีค่า size mode → ตัดโค้ดใส่กล่องกลับ, preview เตือน, template ไม่แก้
- D-16: `general.cud` / `general_vertical.cud` (59 ไฟล์ใน deploy) — ไฟล์ `.cud` ที่ deploy ลงโมเดลที่เปิดอยู่ถูกใช้ทันที (F1: front, top, A-A, ไม่มี 3D)
- D-02/D-15: `marked_sets` / `unmarked_sets`, `spacing_differs` (F1: mark "@ 175" ระยะจริง 172.2)
- P-02: `tekla_open_drawing show=false`; P-03: batch dims/marks บน view ใหม่ใน drawing เดิม (unit test)
- M-02: **ตอม่อบนฐาน → Tekla วาง set ชั้นบนที่เหล็กวิ่งแนว x ไว้นอก leg face (z 361 เหนือผิว 300, hook ขึ้น)** ทั้ง outer x/x และ x/y; ไม่มีตอม่อไม่เกิด cover check ไม่เห็นเพราะระยะจากผิวยังเป็น 50 → `CreateSet` กลับ `Reversed` ของ leg face ครั้งเดียวเมื่อไม่มีจุดเหล็กอยู่ในชิ้นแม่ (เตือน), footing preview เตือนเมื่อมีชิ้นตั้งบนผิวบน
- M-03: preview ของ set covers แสดง `rebar_sets_with_fixed_leg_faces` (offset type ไม่ใช่ from_concrete_cover; footing 4 set)
- M-05 (**การวิเคราะห์นี้ผิด ดู §14 ข้อ 2: เป็นการวัดของโปรแกรมเอง**): ปลอก 4 ด้าน SD40 10 (d 12) cover 40: Tekla วางขา 0 และ 3 ชิดผิวกว่าที่ขอ 6 mm, `FixCover` แก้เป็น offset 46 → อ่านกลับ 40 ทุกด้าน (โค้ดเดิมแก้อยู่แล้ว; ไม่รู้ว่ารายงานเห็น +5.5 จากขั้นไหน)
- M-04 (cover แยกทิศ), M-07 (COG จาก bar centre lines; **Tekla ไม่ให้ COG_X/Z ทั้ง rebar set และ SingleRebar**), M-10 (เตือน set ซ้ำ), M-12 (`copies` คู่ต้นฉบับ/สำเนา; copy ฐานได้ rebar set 4 ชุดตาม)
- M-11: **Tekla ตรวจ clash เฉพาะของที่เลือกด้วยกัน** batch ที่ตรวจแค่คานใหม่ได้ 0 clash → `with_neighbour_parts` (ชิ้นที่ bbox แตะ, ไม่เพิ่มเหล็กของชิ้นรอบ ๆ) คาน C30 ตัดฐาน C40 → 1 clash
- ข้อจำกัด API (หลักฐาน): D-11 ตารางใน layout ไม่มี class (S21: มีแค่ `LayoutAttributes.InternalTableLayoutId`); D-14 ไม่มี API export DWG/DXF และ PDF ของ `PrintDrawing` ไม่เขียนไฟล์ (Phase 6) → ใช้ Document manager macro; D-12 กรอบ view รวมเส้นมิติและสัญลักษณ์ section (S21) ผล layout มีกรอบให้แล้ว; D-01 mark ที่ใส่เป็น associative note (S22); size mode ของ view ไม่มีใน `ViewAttributes` (reflection 2026-12-05)
- ยังไม่ได้ทำ/ไม่ได้ตรวจ: ผลบนจอ Tekla ของ section ที่มีความลึก (D-05), `general.cud` กับชิ้นแนวนอน, การกลับ leg face กับ set หลาย leg face, การเรียกผ่าน MCP ของ session หลัง restart, installer


## 14. รายงาน 0.4.5 (`รายงานถึงผู้พัฒนา Tekla MCP ข้อที่ควรแก้ (0.4.5) (export).md`, 2026-12-06)

ผู้ใช้สั่ง "ทำครบ 1–5" (ข้อ 6 uda แก้แล้วใน 0.4.3, ข้อ 7 MOS marks เป็นข้อจำกัดของ Open API) และ "เปิดและรันเลย แต่ไม่คุมคอม" (ทดสอบบน Rebar-from-MCP, ไม่ใช้ computer use)

- 1 `leg_faces[].offset_type` = `from_concrete_cover` + `additional_offset_mm` (`cover_mm` ไม่บังคับ); preview คาด cover จาก `__CovThick*` แบบ global (ไม่มีค่า = 25)
- 2 สาเหตุ cover เกิน 4–5.5 mm: **`RebarMath.Cover` เอาจุดที่ใกล้ผิวที่สุดของเหล็กทุกจุด** ปลอกเปิดที่ยังไม่มีขอ: ปลายตรงของขาถัดไปยื่นถึงผิวนั้น (ห่าง 26 เมื่อขาอยู่ที่ 30, d 8) จึงอ่านได้น้อยไป d/2 และ FixCover เพิ่ม AdditonalOffset เป็น 34 (ตำแหน่งจริงตาม `GetRebarGeometries(true)` และ clash check คือ 34) แก้: วัดเฉพาะช่วงที่ขนานกับผิว (เหล็กที่ไม่มีช่วงขนานใช้ทุกจุดเหมือนเดิม) หลังแก้ ขอ 135° ไม่ทำให้ขาเลื่อน และเหล็กหลัก SD40 16 ที่ cover 30 + d ไม่ชนปลอก (ก่อนแก้ชน 1) `KeepLegCovers` (`leg_cover_check`) เก็บไว้เป็นการตรวจ คำเตือน "until hooks are added" ถูกลบ
- 3 `tekla_get_rebar_details` รับ `guids` (items + not_found)
- 4 `tekla_find_objects` `father_part_guids`, `father_guid` ของ rebar set มาจากเหล็กลูกเมื่อ FatherPart ว่าง, `bounding_box_mm`
- 5 `tekla_clash_check` `summary` (`by_pair`, `same_father`), `summary_only`, `auto_split` (`Core/ClashRounds.cs`; หลายรอบทดสอบแค่ unit test เพราะโมเดลมีเหล็กไม่ถึง 1000)

ผล (2026-12-06, dev build): 255 unit tests + smoke ผ่าน; `report045.ps1` ผ่าน 2 รอบติด, `phase18.ps1 -Apply`, `phase19.ps1 -Apply`, `phase19-extra.ps1`, `report-fixes2.ps1` ผ่าน (ของทดสอบลบหมด) ยังไม่ commit ไม่อยู่ใน installer
