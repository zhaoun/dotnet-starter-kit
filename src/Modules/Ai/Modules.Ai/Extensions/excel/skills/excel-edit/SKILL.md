---
name: excel-edit
description: Read, create, edit, and format Excel .xlsx workbooks. Use when a request mentions reading or editing a spreadsheet, creating a workbook, updating cells, adding formulas, or formatting sheets.
---

# Excel Edit

Use this skill to turn an Excel `.xlsx` request into a small, ordered set of workbook operations. Treat `extension.json` as the authoritative capability contract; use this file only for operational guidance.

This capability supports `.xlsx`. Legacy `.xls` files are outside its current boundary; do not claim conversion or compatibility.

## Workflow

1. Identify whether the request needs Excel `.xlsx` reading, creation, editing, formula work, or formatting.
2. Use `read_file` to import an existing source into the leased sandbox. Inspect sheet names and relevant cells, and keep the returned source `fileId` for versioned saving.
3. Keep the imported source unchanged. Choose a distinct working-copy path such as `working.xlsx`; pass the source as input and the working copy as output.
4. For a new workbook, pass `-` as the script input and create the content through operations.
5. Write the operations JSON as UTF-8 text. Never use `write_file` to create or modify Excel binary content.
6. Invoke `run_skill_script` for `skills/excel-edit/scripts/edit_excel.py` with `source.xlsx working.xlsx operations.json`. Use `-` in place of `source.xlsx` when creating a workbook.
7. Read the script's stdout JSON. If it reports failure, use the concise stderr error to correct the operation batch and rerun against the unchanged source.
8. If the script cannot express a needed change, use `execute_script` autonomously with `openpyxl`. Keep the same workspace boundaries and write to a distinct output path.
9. Re-read the working `.xlsx` with `read_file`, or inspect it with a short `execute_script` snippet. Confirm the requested sheets, cells, formulas, and formatting.
10. Export the finished working `.xlsx` through `save_artifact` after approval. Pass the source `fileId` so the result becomes a new version of the same file; omit it only when creating a genuinely new workbook. Re-read or inspect the saved artifact before reporting completion.

## Operations

Use a top-level object with an `operations` array. Apply operations in array order. Cell values may be strings, numbers, booleans, null, or formula strings beginning with `=`.

```json
{
  "operations": [
    {"op": "create_sheet", "name": "Summary"},
    {"op": "set_cells", "sheet": "Summary", "cells": {"A1": "Metric", "B1": "Value", "A2": "Revenue", "B2": 120000, "A3": "Growth", "B3": "=B2/100000"}},
    {"op": "append_rows", "sheet": "Summary", "rows": [["Margin", "=B2*0.3"], ["Updated", "2026-11-28"]]},
    {"op": "format_cells", "sheet": "Summary", "range": "A1:B1", "format": {"bold": true, "fill_color": "1F4E78", "font_color": "FFFFFF"}},
    {"op": "set_column_widths", "sheet": "Summary", "widths": {"A": 18, "B": 16}}
  ]
}
```

- `create_sheet`: create a sheet with `name`.
- `rename_sheet`: rename `from` to `to`.
- `delete_sheet`: delete `name`; a workbook must retain at least one sheet.
- `set_cells`: write a `cells` object on `sheet`; keys are A1-style addresses.
- `append_rows`: append `rows` after the sheet's current data.
- `format_cells`: format a `range` or explicit `cells` list with bold, italic, font size/color, fill color, number format, alignment, and wrap text.
- `set_column_widths`: set numeric column widths on `sheet`.

Do not promise macros, external workbook links, charts, pivot tables, or legacy `.xls` support. Expect formulas to be stored as formulas; the script does not calculate them.

## Script

Use `scripts/edit_excel.py` from this skill directory. Keep input, output, operations, and image paths inside the current working directory. Keep input and output paths different so the original remains available.
