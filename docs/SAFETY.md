# ความปลอดภัยของโมเดล

Tekla Open API **ไม่มี undo** ทุกการเปลี่ยนแปลงที่ apply แล้วย้อนกลับเองไม่ได้ เอกสารนี้อธิบายว่าโปรแกรมป้องกันอะไรให้บ้าง และผู้ใช้ควรทำอะไร

## สิ่งที่ผู้ใช้ควรทำ

1. **ทดลองกับสำเนาโมเดลก่อน** อย่าทดลองกับโมเดลงานจริง
2. **Save โมเดลก่อนเปลี่ยนแปลงจำนวนมาก** (บอก Claude ว่า "save โมเดล" หรือ save ใน Tekla) โปรแกรมเตือนเมื่อการเปลี่ยนแปลงครั้งเดียวเกิน 50 ชิ้น
3. **การสร้าง / แก้ / ย้าย ทำทันทีโดยไม่ถามยืนยัน** (ย้อนกลับไม่ได้) ส่วนการลบยังถามก่อนเสมอ อ่านรายการชิ้นที่จะถูกลบก่อนอนุมัติ
   - อยากให้ถามทุกการเปลี่ยนแปลงแบบเดิม: ใส่ `"confirmWrites": true` ใน `settings.json` แล้ว restart Claude
4. ถ้าต้องการให้ Claude อ่านอย่างเดียว ให้เปิด read-only: `TeklaMcp.exe --readonly on`

## ระดับของ tool

| ระดับ | tool | เงื่อนไข |
|---|---|---|
| READ | 29 ตัว (รวม `tekla_open_drawing` ที่เปิด drawing editor อย่างเดียว ไม่ save และ `tekla_export_ifc` / `tekla_export_nc` / `tekla_export_skp` / `tekla_export_drawings` ที่สร้างไฟล์ในโฟลเดอร์ใหม่) เช่น `tekla_find_objects`, `tekla_quantity_summary`, `tekla_clash_check` | รันได้ทันที ไม่เปลี่ยนโมเดล (`tekla_select_objects` เปลี่ยนแค่การเลือกในหน้าจอ, `tekla_clash_check` และ `tekla_export_skp` (เมื่อต้องเพิ่มเหล็ก) เปลี่ยน selection ชั่วคราวแล้วคืนให้, `tekla_export_data` / `tekla_run_report` สร้างไฟล์ใหม่ ไม่เขียนทับ) |
| WRITE | 40 ตัว: สร้าง (รวม polybeam, rebar set, modifier, set addition, mesh, splice, cut, fitting, edge chamfer และ component) / เอาชิ้นออกจาก assembly / แก้ / ย้าย / คัดลอก / หมุน / มิเรอร์ / assembly / project info / work plane / save / numbering / drawing (สร้าง แก้ title/UDA issue update ใส่ text ปิด สร้าง view ใส่ mark และเส้นบอกขนาด แก้ object จัดวาง view) | ทำใน 1 ครั้ง (ตรวจแบบ preview ก่อนภายใน แล้ว apply) |
| DESTRUCTIVE | `tekla_delete_objects`, `tekla_delete_drawings`, `tekla_delete_drawing_objects`, `tekla_close_drawing` (`save: true` ทำทันที; `save: false` ทิ้งงานที่ยังไม่ save จึงต้องอนุมัติ), `tekla_modify_drawing_view` (ย้ายและเปลี่ยน scale ทำทันที; ลบ view ต้องอนุมัติ; preview การลบแสดง object ใน view และ section/detail mark ใน view อื่นที่อาจหายไปด้วย), `tekla_batch_execute` (batch ที่ไม่มีขั้นลบทำทันที; ถ้ามีขั้นลบ ทั้ง batch ใช้ token เดียว; preview แสดงทุกขั้น ขั้นที่อ้างผลขั้นก่อนแสดงเป็น deferred; apply หยุดที่ขั้นแรกที่ล้มหรืออ่านค่ากลับไม่ตรง ขั้นที่ทำแล้วไม่ undo; audit 1 รายการต่อ batch พร้อมผลทุกขั้น) | การลบต้อง preview → อนุมัติ → apply และ preview ต้องแสดงรายการทุกชิ้นที่จะถูกลบ |

## ขั้นตอนการเปลี่ยนโมเดล

**สร้าง / แก้ / ย้าย:** Claude เรียกครั้งเดียว ไม่ส่ง `mode` โปรแกรมตรวจ input และ catalog ก่อน ถ้าผ่านจึง apply และส่งคำเตือนกลับมากับผลลัพธ์ เรียกด้วย `mode: "preview"` ได้ถ้าต้องการดูผลโดยไม่เปลี่ยนโมเดล

**ลบ (หรือทุกการเปลี่ยนแปลงเมื่อ `confirmWrites` = true):**

1. Claude เรียก tool โดยไม่ส่ง `mode` (หรือ `mode: "preview"`)
   - โมเดล **ไม่เปลี่ยน**
   - ได้สิ่งที่จะเปลี่ยน (ค่าเดิม → ค่าใหม่, จำนวนชิ้น, รายการชิ้นที่จะลบ) + `confirm_token`
   - ตรวจชื่อ profile / material / bolt / rebar กับ catalog ของ environment ก่อน ถ้าไม่มีจริงจะปฏิเสธตั้งแต่ขั้นนี้
2. Claude ต้องแสดง preview ให้ผู้ใช้ และ **apply ได้เมื่อผู้ใช้อนุมัติในแชตเท่านั้น**
3. Claude เรียก tool อีกครั้งด้วย `mode: "apply"` + `confirm_token`
   - token ใช้ได้ **ครั้งเดียว** อายุ 10 นาที (ตั้งได้ที่ `confirmTokenMinutes`)
   - token ผูกกับชื่อ tool และ argument ทุกตัว ถ้า argument ต่างจากตอน preview แม้แต่ตัวเดียว → ปฏิเสธ (`confirm_token_arguments_changed`)
   - ไม่มี token → ปฏิเสธ (`confirm_token_missing`)
4. หลัง apply: `CommitChanges()` → อ่านชิ้นงานกลับจากโมเดล → เทียบกับที่ขอ → รายงานใน `verification { ok, mismatches }`

การ apply จะไม่ถูกลองซ้ำอัตโนมัติ แม้การเชื่อมต่อกับ Tekla หลุดกลางทาง เพื่อไม่ให้เกิดการเปลี่ยนแปลงซ้ำ 2 ครั้ง ถ้าได้ `tekla_timeout` จากคำสั่งเปลี่ยนโมเดล Tekla อาจยังทำคำสั่งนั้นอยู่ ให้ตรวจโมเดลก่อนสั่งซ้ำ

## ขีดจำกัด

- เปลี่ยน / ย้าย / คัดลอก / ลบ ได้สูงสุด 500 ชิ้นต่อครั้ง
- ลบชิ้น part แล้ว bolt / weld / rebar / rebar set (พร้อมเหล็กที่ set สร้าง, modifier และ addition) ที่ติดอยู่อาจถูก Tekla ลบตามไปด้วย preview แสดงรายการเหล่านี้แยกไว้
- เหล็กที่ rebar set สร้างขึ้นแก้หรือลบทีละเส้นไม่ได้ (tool ปฏิเสธ) ให้แก้ที่ set หรือใช้ `tekla_create_rebar_property_modifier`
- rebar set: cover, spacing, offset, hook, lap รับจากผู้เรียกเท่านั้น โปรแกรมไม่ใส่ค่ามาตรฐานให้ หลัง apply วัด cover จากเหล็กที่ Tekla สร้าง ถ้าคลาดเกิน 0.2 มม. แก้ให้ 1 ครั้ง แล้ววัดซ้ำ คลาดเกิน 1 มม. รายงานใน `verification`
- Open API อ่าน `layer_order_number` และ spacing zone ของ set กลับไม่ได้ จึงไม่ได้เทียบสองค่านี้ แต่ตรวจจำนวนเหล็กและ cover จากเหล็กจริงแทน
- cover ของ `tekla_create_rebar_set_addition` วัดและรายงานอย่างเดียว ไม่แก้อัตโนมัติ (`Modify` ของ addition ให้ผลผิด)
- hook มาตรฐาน (90 / 135 / 180) ใช้ขนาดของ Tekla เอง ถ้าจะกำหนดมุม รัศมี หรือความยาวเอง ต้องใช้ `custom_hook` ถ้าส่งค่าเหล่านี้มากับ hook มาตรฐาน tool จะปฏิเสธ
- `tekla_create_rebar_mesh` ตรวจหลัง apply ว่าเหล็กทุกเส้นอยู่ในชิ้น ถ้ามีเส้นที่อยู่นอกจะรายงานใน `verification` (mesh แบบ rectangular ไม่ถูกตัดตาม cover ความยาวและความกว้างจึงต้องหัก cover เอง)
- `tekla_create_rebar_splice` ทำให้ Tekla ยืดหรือหดเหล็กทั้งสองชุด ผลลัพธ์แสดงเหล็กก่อนและหลัง splice
- `tekla_check_rebar` อ่านอย่างเดียว ค่า `min_cover_mm` ผู้เรียกต้องกำหนดเอง ส่วน `crosses_part_surface` / `outside_part` จะรายงานเหล็กที่ยื่นเข้าชิ้นอื่นด้วย (เช่นเหล็กหนวด เหล็กทาบ)
- tool ทุกตัวใช้พิกัด global เสมอ (mm) ไม่ขึ้นกับ work plane ใน Tekla
- ชิ้นคอนกรีตใหม่ได้ `cast_unit_type = cast_in_place` ถ้าผู้เรียกไม่ระบุ (D17) ชิ้นวัสดุอื่นไม่ถูกตั้งค่านี้
- `tekla_transform_objects` (หมุน / มิเรอร์) ตรวจตำแหน่งจุดของ beam, plate และ polybeam หลัง apply ส่วนวัตถุชนิดอื่นไม่ได้ตรวจ ซึ่ง preview จะเตือนไว้
- แก้ `contour_mm` ของ plate / polybeam แล้ว chamfer เดิมที่มุมจะหายไป
- `tekla_set_project_info` เปลี่ยนข้อมูล project ของทั้งโมเดล preview แสดงค่าเดิม → ค่าใหม่

## Read-only mode

- `settings.json` → `"readOnly": true` หรือ `TeklaMcp.exe --readonly on` แล้ว restart Claude
- ทุก tool ระดับ WRITE / DESTRUCTIVE ถูกปฏิเสธ (`read_only`) ทั้ง preview และ apply
- ถ้า `settings.json` อ่านไม่ได้ (JSON เสีย) โปรแกรมจะเข้า read-only อัตโนมัติ

## Audit log

ทุกครั้งที่มีการเรียก apply (ทั้งสำเร็จและล้มเหลว) และทุกการเรียกที่ถูกปฏิเสธ (ยกเว้น `mode: "preview"`) จะถูกบันทึกที่
`%LOCALAPPDATA%\TeklaMcp\logs\audit-yyyyMM.jsonl` 1 บรรทัดต่อ 1 ครั้ง:

| field | ความหมาย |
|---|---|
| `time` | เวลา |
| `tool`, `level` | ชื่อ tool และระดับ |
| `outcome` | `applied` / `failed` / `refused` |
| `reason` | เหตุผลที่ล้มเหลว / ถูกปฏิเสธ |
| `user`, `machine` | ผู้ใช้ Windows และชื่อเครื่อง |
| `input` | argument ที่ส่งมา (`confirm_token` ถูกแทนด้วย `***`) |
| `affected`, `result` | GUID ที่ถูกเปลี่ยน และผลเต็มรวม verification |

## สิ่งที่โปรแกรมไม่ทำ

- ไม่ส่งข้อมูลโมเดลออกนอกเครื่อง นอกจากสิ่งที่ Claude อ่านผ่าน tool ในการสนทนา
- ไม่ save โมเดลเอง (ต้องเรียก `tekla_save_model`)
- ไม่เขียนทับไฟล์ export / report ที่มีอยู่แล้ว
- `output_dir` ใช้ได้เฉพาะ `exportDir` และโฟลเดอร์ที่ผู้ใช้ใส่ใน `allowedExportDirs` ของ `settings.json` (ไม่ได้ตรวจ junction ในโฟลเดอร์ที่อนุญาต)
- `tekla_export_skp` ไม่บังคับปิด `ExportSketchUp.exe` เพราะ work plane อาจไม่ถูกคืน
