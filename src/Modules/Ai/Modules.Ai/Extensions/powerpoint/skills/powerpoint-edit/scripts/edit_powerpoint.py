#!/usr/bin/env python3
"""Apply bounded operations to a PowerPoint .pptx presentation without overwriting its source."""

from __future__ import annotations

import json
import os
import sys
import tempfile
import zipfile
from pathlib import Path
from typing import Any
from xml.etree import ElementTree

try:
    from pptx import Presentation
    from pptx.enum.shapes import PP_PLACEHOLDER
    from pptx.util import Inches
except ImportError:
    print(json.dumps({"ok": False, "error": "python-pptx is required"}), file=sys.stderr)
    raise SystemExit(1)


MAX_OPERATIONS_BYTES = 1_048_576
MAX_OPERATIONS = 500
MAX_TEXT_LENGTH = 100_000
MAX_SLIDES = 500
MAX_BULLETS = 100
MAX_INPUT_BYTES = 25_000_000
MAX_OUTPUT_BYTES = 50_000_000
MAX_IMAGE_BYTES = 10_000_000
MAX_ZIP_ENTRIES = 10_000
MAX_UNCOMPRESSED_BYTES = 100_000_000
MAX_PRESENTATION_XML_BYTES = 25_000_000
IMAGE_EXTENSIONS = {".png", ".jpg", ".jpeg", ".gif", ".bmp", ".webp"}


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


def text_value(value: Any, index: int, *, allow_empty: bool = True) -> str:
    if not isinstance(value, str) or (not allow_empty and not value):
        raise WorkspaceError(f"operation {index} text must be a string")
    if len(value) > MAX_TEXT_LENGTH:
        raise WorkspaceError(f"operation {index} text is too long")
    return value


def slide_number(value: Any, index: int) -> int:
    if isinstance(value, bool) or not isinstance(value, int) or value < 1:
        raise WorkspaceError(f"operation {index} slide must be a positive integer")
    return value


def inches_value(value: Any, index: int) -> float:
    if isinstance(value, bool) or not isinstance(value, (int, float)) or not 0 <= value <= 50:
        raise WorkspaceError(f"operation {index} dimensions must be between 0 and 50 inches")
    return float(value)


def validate_bullets(value: Any, index: int) -> None:
    if not isinstance(value, list) or not value or len(value) > MAX_BULLETS:
        raise WorkspaceError(f"operation {index} bullets exceed the supported limit")
    for item in value:
        if isinstance(item, str):
            text_value(item, index)
            continue
        if not isinstance(item, dict) or set(item) - {"text", "level"}:
            raise WorkspaceError(f"operation {index} bullet must be a string or text/level object")
        text_value(item.get("text"), index)
        level = item.get("level", 0)
        if isinstance(level, bool) or not isinstance(level, int) or not 0 <= level <= 8:
            raise WorkspaceError(f"operation {index} bullet level must be between 0 and 8")


def validate_operations(operations: list[dict[str, Any]]) -> None:
    allowed_keys = {
        "add_slide": {"op", "layout", "layoutIndex", "title", "subtitle", "text", "bullets"},
        "set_title": {"op", "slide", "text"},
        "set_text": {"op", "slide", "text"},
        "add_bullets": {"op", "slide", "items"},
        "add_image": {"op", "slide", "path", "left", "top", "width", "height"},
        "delete_slide": {"op", "slide"},
    }
    for index, operation in enumerate(operations, start=1):
        kind = operation.get("op")
        if kind not in allowed_keys:
            raise WorkspaceError(f"operation {index} has an unsupported op")
        if set(operation) - allowed_keys[kind]:
            raise WorkspaceError(f"operation {index} contains unsupported fields")
        if kind == "add_slide":
            if ("layout" in operation) == ("layoutIndex" in operation):
                raise WorkspaceError(f"operation {index} needs exactly one of layout or layoutIndex")
            if "layout" in operation:
                text_value(operation["layout"], index, allow_empty=False)
            else:
                layout_index = operation["layoutIndex"]
                if isinstance(layout_index, bool) or not isinstance(layout_index, int) or layout_index < 0:
                    raise WorkspaceError(f"operation {index} layoutIndex must be a non-negative integer")
            for key in ("title", "subtitle", "text"):
                if key in operation:
                    text_value(operation[key], index)
            if "bullets" in operation:
                validate_bullets(operation["bullets"], index)
            if "text" in operation and "bullets" in operation:
                raise WorkspaceError(f"operation {index} cannot combine text and bullets")
        elif kind in {"set_title", "set_text"}:
            slide_number(operation.get("slide"), index)
            text_value(operation.get("text"), index)
        elif kind == "add_bullets":
            slide_number(operation.get("slide"), index)
            validate_bullets(operation.get("items"), index)
        elif kind == "add_image":
            slide_number(operation.get("slide"), index)
            text_value(operation.get("path"), index, allow_empty=False)
            for key in ("left", "top", "width", "height"):
                if key in operation:
                    inches_value(operation[key], index)
        elif kind == "delete_slide":
            slide_number(operation.get("slide"), index)


def validate_pptx_zip(path: Path, max_bytes: int) -> None:
    if path.stat().st_size > max_bytes:
        raise WorkspaceError("PPTX exceeds the file size limit")
    if not zipfile.is_zipfile(path):
        raise WorkspaceError("PPTX is not a valid ZIP package")
    with zipfile.ZipFile(path) as package:
        entries = package.infolist()
        if len(entries) > MAX_ZIP_ENTRIES:
            raise WorkspaceError("PPTX contains too many package entries")
        if sum(entry.file_size for entry in entries) > MAX_UNCOMPRESSED_BYTES:
            raise WorkspaceError("PPTX uncompressed content is too large")
        if "ppt/presentation.xml" not in package.namelist():
            raise WorkspaceError("PPTX is missing ppt/presentation.xml")
        if package.testzip() is not None:
            raise WorkspaceError("PPTX contains a damaged ZIP entry")
        presentation_entry = package.getinfo("ppt/presentation.xml")
        if presentation_entry.file_size > MAX_PRESENTATION_XML_BYTES:
            raise WorkspaceError("ppt/presentation.xml is too large")
        raw = package.read(presentation_entry)
        if b"<!DOCTYPE" in raw.upper() or b"<!ENTITY" in raw.upper():
            raise WorkspaceError("PPTX XML must not contain a DTD or entities")
        try:
            ElementTree.fromstring(raw)
        except ElementTree.ParseError as exc:
            raise WorkspaceError("PPTX contains invalid ppt/presentation.xml") from exc


def load_presentation(input_path: Path | None) -> Any:
    if input_path is None:
        return Presentation()
    if not input_path.is_file():
        raise WorkspaceError("input PPTX must be an existing file")
    if input_path.suffix.lower() != ".pptx":
        raise WorkspaceError("input file must use the .pptx extension")
    validate_pptx_zip(input_path, MAX_INPUT_BYTES)
    return Presentation(str(input_path))


def require_slide(presentation: Any, number: int, index: int) -> Any:
    if number > len(presentation.slides):
        raise WorkspaceError(f"operation {index} slide does not exist: {number}")
    return presentation.slides[number - 1]


def title_shape(slide: Any) -> Any | None:
    return slide.shapes.title


def body_shape(slide: Any) -> Any | None:
    excluded = {
        PP_PLACEHOLDER.TITLE,
        PP_PLACEHOLDER.CENTER_TITLE,
        PP_PLACEHOLDER.SUBTITLE,
        PP_PLACEHOLDER.DATE,
        PP_PLACEHOLDER.FOOTER,
        PP_PLACEHOLDER.SLIDE_NUMBER,
    }
    for shape in slide.shapes:
        if shape.is_placeholder and getattr(shape, "has_text_frame", False) and shape.placeholder_format.type not in excluded:
            return shape
    return None


def add_textbox(slide: Any, text: str, *, title: bool = False) -> Any:
    left = Inches(0.7)
    top = Inches(0.5 if title else 1.6)
    width = Inches(8.6)
    height = Inches(0.8 if title else 4.8)
    shape = slide.shapes.add_textbox(left, top, width, height)
    shape.text_frame.text = text
    return shape


def set_title(slide: Any, text: str) -> None:
    shape = title_shape(slide)
    if shape is None:
        add_textbox(slide, text, title=True)
        return
    shape.text_frame.text = text


def set_body_text(slide: Any, text: str) -> None:
    shape = body_shape(slide)
    if shape is None:
        add_textbox(slide, text)
        return
    shape.text_frame.text = text


def set_bullets(slide: Any, items: list[Any]) -> None:
    shape = body_shape(slide)
    if shape is None:
        shape = add_textbox(slide, "")
    text_frame = shape.text_frame
    text_frame.clear()
    for item_index, item in enumerate(items):
        paragraph = text_frame.paragraphs[0] if item_index == 0 else text_frame.add_paragraph()
        if isinstance(item, str):
            paragraph.text = item
        else:
            paragraph.text = item["text"]
            paragraph.level = item.get("level", 0)


def resolve_layout(presentation: Any, operation: dict[str, Any], index: int) -> Any:
    if "layoutIndex" in operation:
        layout_index = operation["layoutIndex"]
        if layout_index >= len(presentation.slide_layouts):
            raise WorkspaceError(f"operation {index} layoutIndex does not exist")
        return presentation.slide_layouts[layout_index]
    name = operation["layout"]
    for layout in presentation.slide_layouts:
        if layout.name == name:
            return layout
    raise WorkspaceError(f"operation {index} layout was not found: {name}")


def add_slide(presentation: Any, operation: dict[str, Any], index: int) -> None:
    if len(presentation.slides) >= MAX_SLIDES:
        raise WorkspaceError("presentation slide limit exceeded")
    layout = resolve_layout(presentation, operation, index)
    slide = presentation.slides.add_slide(layout)
    if "title" in operation:
        set_title(slide, operation["title"])
    if "subtitle" in operation:
        subtitle = None
        for shape in slide.shapes:
            if shape.is_placeholder and shape.placeholder_format.type == PP_PLACEHOLDER.SUBTITLE:
                subtitle = shape
                break
        if subtitle is None:
            add_textbox(slide, operation["subtitle"])
        else:
            subtitle.text_frame.text = operation["subtitle"]
    if "text" in operation:
        set_body_text(slide, operation["text"])
    if "bullets" in operation:
        set_bullets(slide, operation["bullets"])


def add_image(presentation: Any, operation: dict[str, Any], root: Path, index: int) -> None:
    slide = require_slide(presentation, operation["slide"], index)
    image_path = workspace_path(operation["path"], root, "image")
    if not image_path.is_file():
        raise WorkspaceError(f"operation {index} image must be an existing file")
    if image_path.suffix.lower() not in IMAGE_EXTENSIONS:
        raise WorkspaceError(f"operation {index} image extension is not supported")
    if image_path.stat().st_size > MAX_IMAGE_BYTES:
        raise WorkspaceError(f"operation {index} image exceeds the size limit")
    left = Inches(operation.get("left", 0.7))
    top = Inches(operation.get("top", 1.6))
    width = Inches(operation["width"]) if "width" in operation else None
    height = Inches(operation["height"]) if "height" in operation else None
    slide.shapes.add_picture(str(image_path), left, top, width=width, height=height)


def delete_slide(presentation: Any, number: int, index: int) -> None:
    require_slide(presentation, number, index)
    if len(presentation.slides) <= 1:
        raise WorkspaceError(f"operation {index} cannot delete the last slide")
    slide_id = presentation.slides._sldIdLst[number - 1]
    presentation.part.drop_rel(slide_id.rId)
    del presentation.slides._sldIdLst[number - 1]


def apply_operations(presentation: Any, operations: list[dict[str, Any]], root: Path) -> None:
    for index, operation in enumerate(operations, start=1):
        kind = operation["op"]
        if kind == "add_slide":
            add_slide(presentation, operation, index)
        elif kind == "set_title":
            set_title(require_slide(presentation, operation["slide"], index), operation["text"])
        elif kind == "set_text":
            set_body_text(require_slide(presentation, operation["slide"], index), operation["text"])
        elif kind == "add_bullets":
            set_bullets(require_slide(presentation, operation["slide"], index), operation["items"])
        elif kind == "add_image":
            add_image(presentation, operation, root, index)
        elif kind == "delete_slide":
            delete_slide(presentation, operation["slide"], index)


def save_presentation(presentation: Any, output_path: Path) -> int:
    if output_path.suffix.lower() != ".pptx":
        raise WorkspaceError("output file must use the .pptx extension")
    if output_path.exists() and not output_path.is_file():
        raise WorkspaceError("output path must name a file")
    output_path.parent.mkdir(parents=True, exist_ok=True)
    temporary_path: Path | None = None
    try:
        with tempfile.NamedTemporaryFile(prefix=".powerpoint-edit-", suffix=".pptx", dir=output_path.parent, delete=False) as temporary:
            temporary_path = Path(temporary.name)
        presentation.save(str(temporary_path))
        validate_pptx_zip(temporary_path, MAX_OUTPUT_BYTES)
        reopened = Presentation(str(temporary_path))
        slides = len(reopened.slides)
        os.replace(temporary_path, output_path)
        temporary_path = None
        return slides
    finally:
        if temporary_path is not None:
            temporary_path.unlink(missing_ok=True)


def display_path(path: Path, root: Path) -> str:
    return path.relative_to(root).as_posix()


def main(argv: list[str]) -> int:
    if len(argv) != 4:
        return emit_error("usage: edit_powerpoint.py input.pptx output.pptx operations.json")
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
        presentation = load_presentation(input_path)
        apply_operations(presentation, operations, root)
        slides = save_presentation(presentation, output_path)
        result = {
            "ok": True,
            "input": "-" if input_path is None else display_path(input_path, root),
            "output": display_path(output_path, root),
            "bytes": output_path.stat().st_size,
            "slides": slides,
        }
        print(json.dumps(result, ensure_ascii=False, separators=(",", ":")))
        return 0
    except Exception as exc:
        return emit_error(str(exc) or type(exc).__name__)


if __name__ == "__main__":
    raise SystemExit(main(sys.argv))
