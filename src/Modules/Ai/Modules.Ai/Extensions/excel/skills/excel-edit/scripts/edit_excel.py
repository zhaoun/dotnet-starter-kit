#!/usr/bin/env python3
"""Apply bounded operations to an Excel .xlsx workbook without overwriting its source."""

from __future__ import annotations

import json
import os
import re
import sys
import tempfile
import zipfile
from copy import copy
from pathlib import Path
from typing import Any
from xml.etree import ElementTree

try:
    from openpyxl import Workbook, load_workbook
    from openpyxl.styles import Alignment, Font, PatternFill
    from openpyxl.utils import column_index_from_string, get_column_letter, range_boundaries
except ImportError:
    print(json.dumps({"ok": False, "error": "openpyxl is required"}), file=sys.stderr)
    raise SystemExit(1)


MAX_OPERATIONS_BYTES = 1_048_576
MAX_OPERATIONS = 500
MAX_TEXT_LENGTH = 100_000
MAX_SHEETS = 100
MAX_ROWS_PER_OPERATION = 1_000
MAX_COLUMNS_PER_OPERATION = 100
MAX_INPUT_BYTES = 25_000_000
MAX_OUTPUT_BYTES = 50_000_000
MAX_ZIP_ENTRIES = 10_000
MAX_UNCOMPRESSED_BYTES = 100_000_000
MAX_WORKBOOK_XML_BYTES = 25_000_000
CELL_PATTERN = re.compile(r"^[A-Za-z]{1,3}[1-9][0-9]{0,6}$")
COLOR_PATTERN = re.compile(r"^[0-9A-Fa-f]{6}([0-9A-Fa-f]{2})?$")


class WorkspaceError(Exception):
    """An expected input, workspace, or operation error."""


def emit_error(message: str) -> int:
    concise = " ".join(message.split())[:300] or "unknown error"
    print(json.dumps({"ok": False, "error": concise}), file=sys.stderr)
    return 1


def workspace_path(raw_path: str, root: Path, label: str) -> Path:
    if not raw_path or "\x00" in raw_path:
        raise WorkspaceError(f"{label} path is empty or invalid")
    candidate = Path(raw_path)
    resolved = (candidate if candidate.is_absolute() else root / candidate).resolve()
    try:
        resolved.relative_to(root)
    except ValueError as exc:
        raise WorkspaceError(f"{label} path must stay inside the current working directory") from exc
    if resolved == root:
        raise WorkspaceError(f"{label} path must name a file")
    return resolved


def read_operations(path: Path) -> list[dict[str, Any]]:
    if not path.is_file():
        raise WorkspaceError("operations JSON must be an existing file")
    if path.stat().st_size > MAX_OPERATIONS_BYTES:
        raise WorkspaceError("operations JSON exceeds the size limit")
    payload = path.read_bytes()
    try:
        data = json.loads(payload.decode("utf-8"))
    except (UnicodeDecodeError, json.JSONDecodeError) as exc:
        raise WorkspaceError("operations JSON is not valid UTF-8 JSON") from exc
    if isinstance(data, dict):
        if set(data) != {"operations"}:
            raise WorkspaceError("operations object must contain only an operations array")
        data = data["operations"]
    if not isinstance(data, list):
        raise WorkspaceError("operations JSON must contain an array")
    if len(data) > MAX_OPERATIONS:
        raise WorkspaceError("too many operations")
    if any(not isinstance(item, dict) for item in data):
        raise WorkspaceError("each operation must be an object")
    return data


def sheet_name(value: Any, index: int) -> str:
    if not isinstance(value, str) or not value.strip() or len(value) > 31:
        raise WorkspaceError(f"operation {index} has an invalid sheet name")
    if any(character in value for character in "[]:*?/\\"):
        raise WorkspaceError(f"operation {index} has an invalid sheet name")
    return value


def text_value(value: Any, index: int, *, allow_empty: bool = True) -> str:
    if not isinstance(value, str) or (not allow_empty and not value):
        raise WorkspaceError(f"operation {index} text must be a string")
    if len(value) > MAX_TEXT_LENGTH:
        raise WorkspaceError(f"operation {index} text is too long")
    return value


def scalar_value(value: Any, index: int) -> Any:
    if value is None or isinstance(value, (str, int, float, bool)):
        if isinstance(value, str) and len(value) > MAX_TEXT_LENGTH:
            raise WorkspaceError(f"operation {index} cell text is too long")
        return value
    raise WorkspaceError(f"operation {index} cell values must be scalar")


def cell_address(value: Any, index: int) -> str:
    if not isinstance(value, str) or not CELL_PATTERN.fullmatch(value):
        raise WorkspaceError(f"operation {index} contains an invalid cell address")
    return value.upper()


def color_value(value: Any, index: int) -> str:
    if not isinstance(value, str) or not COLOR_PATTERN.fullmatch(value):
        raise WorkspaceError(f"operation {index} contains an invalid color")
    return value.upper()


def validate_format(value: Any, index: int) -> dict[str, Any]:
    if not isinstance(value, dict):
        raise WorkspaceError(f"operation {index} format must be an object")
    allowed = {
        "bold", "italic", "font_size", "font_color", "fill_color",
        "number_format", "horizontal", "vertical", "wrap_text",
    }
    if set(value) - allowed:
        raise WorkspaceError(f"operation {index} contains unsupported format fields")
    for key in ("bold", "italic", "wrap_text"):
        if key in value and not isinstance(value[key], bool):
            raise WorkspaceError(f"operation {index} {key} must be boolean")
    if "font_size" in value and (isinstance(value["font_size"], bool) or not isinstance(value["font_size"], (int, float)) or not 1 <= value["font_size"] <= 200):
        raise WorkspaceError(f"operation {index} font_size must be between 1 and 200")
    for key in ("font_color", "fill_color"):
        if key in value:
            color_value(value[key], index)
    for key in ("number_format", "horizontal", "vertical"):
        if key in value:
            text_value(value[key], index)
    return value


def validate_operations(operations: list[dict[str, Any]]) -> None:
    allowed_keys = {
        "create_sheet": {"op", "name"},
        "rename_sheet": {"op", "from", "to"},
        "delete_sheet": {"op", "name"},
        "set_cells": {"op", "sheet", "cells"},
        "append_rows": {"op", "sheet", "rows"},
        "format_cells": {"op", "sheet", "range", "cells", "format"},
        "set_column_widths": {"op", "sheet", "widths"},
    }
    for index, operation in enumerate(operations, start=1):
        kind = operation.get("op")
        if kind not in allowed_keys:
            raise WorkspaceError(f"operation {index} has an unsupported op")
        if set(operation) - allowed_keys[kind]:
            raise WorkspaceError(f"operation {index} contains unsupported fields")
        if kind == "create_sheet":
            sheet_name(operation.get("name"), index)
        elif kind == "rename_sheet":
            sheet_name(operation.get("from"), index)
            sheet_name(operation.get("to"), index)
        elif kind == "delete_sheet":
            sheet_name(operation.get("name"), index)
        elif kind == "set_cells":
            sheet_name(operation.get("sheet"), index)
            cells = operation.get("cells")
            if not isinstance(cells, dict) or not cells or len(cells) > 10_000:
                raise WorkspaceError(f"operation {index} cells must be a non-empty object")
            for address, value in cells.items():
                cell_address(address, index)
                scalar_value(value, index)
        elif kind == "append_rows":
            sheet_name(operation.get("sheet"), index)
            rows = operation.get("rows")
            if not isinstance(rows, list) or not rows or len(rows) > MAX_ROWS_PER_OPERATION:
                raise WorkspaceError(f"operation {index} rows exceed the supported limit")
            for row in rows:
                if not isinstance(row, list) or len(row) > MAX_COLUMNS_PER_OPERATION:
                    raise WorkspaceError(f"operation {index} contains too many columns")
                for value in row:
                    scalar_value(value, index)
        elif kind == "format_cells":
            sheet_name(operation.get("sheet"), index)
            has_range = "range" in operation
            has_cells = "cells" in operation
            if has_range == has_cells:
                raise WorkspaceError(f"operation {index} needs exactly one of range or cells")
            if has_range:
                if not isinstance(operation["range"], str):
                    raise WorkspaceError(f"operation {index} range must be a string")
                try:
                    range_boundaries(operation["range"])
                except ValueError as exc:
                    raise WorkspaceError(f"operation {index} range is invalid") from exc
            else:
                cells = operation["cells"]
                if not isinstance(cells, list) or not cells or len(cells) > 10_000:
                    raise WorkspaceError(f"operation {index} cells must be a non-empty array")
                for address in cells:
                    cell_address(address, index)
            validate_format(operation.get("format"), index)
        elif kind == "set_column_widths":
            sheet_name(operation.get("sheet"), index)
            widths = operation.get("widths")
            if not isinstance(widths, dict) or not widths or len(widths) > 100:
                raise WorkspaceError(f"operation {index} widths must be a non-empty object")
            for column, width in widths.items():
                if not isinstance(column, str) or not re.fullmatch(r"[A-Za-z]{1,3}", column):
                    raise WorkspaceError(f"operation {index} contains an invalid column")
                column_index_from_string(column.upper())
                if isinstance(width, bool) or not isinstance(width, (int, float)) or not 0 <= width <= 255:
                    raise WorkspaceError(f"operation {index} column width must be between 0 and 255")


def validate_xlsx_zip(path: Path, max_bytes: int) -> None:
    if path.stat().st_size > max_bytes:
        raise WorkspaceError("XLSX exceeds the file size limit")
    if not zipfile.is_zipfile(path):
        raise WorkspaceError("XLSX is not a valid ZIP package")
    with zipfile.ZipFile(path) as package:
        entries = package.infolist()
        if len(entries) > MAX_ZIP_ENTRIES:
            raise WorkspaceError("XLSX contains too many package entries")
        if sum(entry.file_size for entry in entries) > MAX_UNCOMPRESSED_BYTES:
            raise WorkspaceError("XLSX uncompressed content is too large")
        if "xl/workbook.xml" not in package.namelist():
            raise WorkspaceError("XLSX is missing xl/workbook.xml")
        if package.testzip() is not None:
            raise WorkspaceError("XLSX contains a damaged ZIP entry")
        workbook_entry = package.getinfo("xl/workbook.xml")
        if workbook_entry.file_size > MAX_WORKBOOK_XML_BYTES:
            raise WorkspaceError("xl/workbook.xml is too large")
        raw = package.read(workbook_entry)
        if b"<!DOCTYPE" in raw.upper() or b"<!ENTITY" in raw.upper():
            raise WorkspaceError("XLSX XML must not contain a DTD or entities")
        try:
            ElementTree.fromstring(raw)
        except ElementTree.ParseError as exc:
            raise WorkspaceError("XLSX contains invalid xl/workbook.xml") from exc


def load_workbook_input(input_path: Path | None) -> Any:
    if input_path is None:
        workbook = Workbook()
        workbook.active.title = "Sheet"
        return workbook
    if not input_path.is_file():
        raise WorkspaceError("input XLSX must be an existing file")
    if input_path.suffix.lower() != ".xlsx":
        raise WorkspaceError("input file must use the .xlsx extension")
    validate_xlsx_zip(input_path, MAX_INPUT_BYTES)
    return load_workbook(input_path, data_only=False, read_only=False, keep_links=False)


def require_sheet(workbook: Any, name: str, index: int) -> Any:
    if name not in workbook.sheetnames:
        raise WorkspaceError(f"operation {index} sheet was not found: {name}")
    return workbook[name]


def apply_format(cell: Any, settings: dict[str, Any]) -> None:
    font = copy(cell.font)
    fill = copy(cell.fill)
    alignment = copy(cell.alignment)
    if "bold" in settings:
        font.bold = settings["bold"]
    if "italic" in settings:
        font.italic = settings["italic"]
    if "font_size" in settings:
        font.sz = settings["font_size"]
    if "font_color" in settings:
        font.color = settings["font_color"]
    if "fill_color" in settings:
        fill.fill_type = "solid"
        fill.fgColor = settings["fill_color"]
    if "number_format" in settings:
        cell.number_format = settings["number_format"]
    if "horizontal" in settings:
        alignment.horizontal = settings["horizontal"]
    if "vertical" in settings:
        alignment.vertical = settings["vertical"]
    if "wrap_text" in settings:
        alignment.wrap_text = settings["wrap_text"]
    cell.font = font
    cell.fill = fill
    cell.alignment = alignment


def iter_format_cells(sheet: Any, operation: dict[str, Any], index: int):
    if "range" in operation:
        for row in sheet[operation["range"]]:
            yield from row
        return
    for address in operation["cells"]:
        yield sheet[address]


def apply_operations(workbook: Any, operations: list[dict[str, Any]]) -> None:
    for index, operation in enumerate(operations, start=1):
        kind = operation["op"]
        if kind == "create_sheet":
            if operation["name"] in workbook.sheetnames:
                raise WorkspaceError(f"operation {index} sheet already exists")
            workbook.create_sheet(operation["name"])
        elif kind == "rename_sheet":
            sheet = require_sheet(workbook, operation["from"], index)
            if operation["to"] in workbook.sheetnames:
                raise WorkspaceError(f"operation {index} target sheet already exists")
            sheet.title = operation["to"]
        elif kind == "delete_sheet":
            require_sheet(workbook, operation["name"], index)
            if len(workbook.sheetnames) <= 1:
                raise WorkspaceError(f"operation {index} cannot delete the last sheet")
            workbook.remove(workbook[operation["name"]])
        elif kind == "set_cells":
            sheet = require_sheet(workbook, operation["sheet"], index)
            for address, value in operation["cells"].items():
                sheet[address.upper()] = value
        elif kind == "append_rows":
            sheet = require_sheet(workbook, operation["sheet"], index)
            start_row = sheet.max_row + 1 if sheet.max_row > 1 or sheet.cell(1, 1).value is not None else 1
            for row_offset, row in enumerate(operation["rows"]):
                for column_offset, value in enumerate(row, start=1):
                    sheet.cell(start_row + row_offset, column_offset, value)
        elif kind == "format_cells":
            sheet = require_sheet(workbook, operation["sheet"], index)
            for cell in iter_format_cells(sheet, operation, index):
                apply_format(cell, operation["format"])
        elif kind == "set_column_widths":
            sheet = require_sheet(workbook, operation["sheet"], index)
            for column, width in operation["widths"].items():
                sheet.column_dimensions[get_column_letter(column_index_from_string(column.upper()))].width = width
        if len(workbook.sheetnames) > MAX_SHEETS:
            raise WorkspaceError("workbook sheet limit exceeded")


def save_workbook(workbook: Any, output_path: Path) -> int:
    if output_path.suffix.lower() != ".xlsx":
        raise WorkspaceError("output file must use the .xlsx extension")
    if output_path.exists() and not output_path.is_file():
        raise WorkspaceError("output path must name a file")
    output_path.parent.mkdir(parents=True, exist_ok=True)
    temporary_path: Path | None = None
    try:
        with tempfile.NamedTemporaryFile(prefix=".excel-edit-", suffix=".xlsx", dir=output_path.parent, delete=False) as temporary:
            temporary_path = Path(temporary.name)
        workbook.save(temporary_path)
        validate_xlsx_zip(temporary_path, MAX_OUTPUT_BYTES)
        reopened = load_workbook(temporary_path, data_only=False, read_only=True, keep_links=False)
        sheets = len(reopened.sheetnames)
        reopened.close()
        os.replace(temporary_path, output_path)
        temporary_path = None
        return sheets
    finally:
        if temporary_path is not None:
            temporary_path.unlink(missing_ok=True)


def display_path(path: Path, root: Path) -> str:
    return path.relative_to(root).as_posix()


def main(argv: list[str]) -> int:
    if len(argv) != 4:
        return emit_error("usage: edit_excel.py input.xlsx output.xlsx operations.json")
    try:
        root = Path.cwd().resolve()
        raw_input, raw_output, raw_operations = argv[1:]
        input_path = None if raw_input == "-" else workspace_path(raw_input, root, "input")
        output_path = workspace_path(raw_output, root, "output")
        operations_path = workspace_path(raw_operations, root, "operations")
        if input_path is not None:
            if input_path == output_path:
                raise WorkspaceError("input and output must be different paths")
            if input_path.exists() and output_path.exists() and os.path.samefile(input_path, output_path):
                raise WorkspaceError("input and output must be different files")
        operations = read_operations(operations_path)
        validate_operations(operations)
        workbook = load_workbook_input(input_path)
        apply_operations(workbook, operations)
        sheets = save_workbook(workbook, output_path)
        result = {
            "ok": True,
            "input": "-" if input_path is None else display_path(input_path, root),
            "output": display_path(output_path, root),
            "bytes": output_path.stat().st_size,
            "sheets": sheets,
        }
        print(json.dumps(result, ensure_ascii=False, separators=(",", ":")))
        return 0
    except Exception as exc:
        return emit_error(str(exc) or type(exc).__name__)


if __name__ == "__main__":
    raise SystemExit(main(sys.argv))
