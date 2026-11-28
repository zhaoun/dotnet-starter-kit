#!/usr/bin/env python3
"""Apply bounded text operations to a Word .docx file without overwriting its source."""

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
    from docx import Document
    from docx.oxml import OxmlElement
    from docx.text.paragraph import Paragraph
except ImportError:
    print(
        json.dumps({"ok": False, "error": "python-docx is required"}),
        file=sys.stderr,
    )
    raise SystemExit(1)


MAX_OPERATIONS_BYTES = 1_048_576
MAX_OPERATIONS = 500
MAX_TEXT_LENGTH = 100_000
MAX_PARAGRAPHS = 10_000
MAX_INPUT_BYTES = 25_000_000
MAX_OUTPUT_BYTES = 50_000_000
MAX_ZIP_ENTRIES = 10_000
MAX_UNCOMPRESSED_BYTES = 100_000_000
MAX_DOCUMENT_XML_BYTES = 25_000_000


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

    with path.open("rb") as stream:
        payload = stream.read(MAX_OPERATIONS_BYTES + 1)
    if len(payload) > MAX_OPERATIONS_BYTES:
        raise WorkspaceError("operations JSON exceeds the size limit")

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


def paragraph_spec(operation: dict[str, Any], index: int, *, require_text: bool = True) -> tuple[str, str | None]:
    paragraph = operation.get("paragraph")
    if not isinstance(paragraph, dict) or set(paragraph) - {"text", "style"}:
        raise WorkspaceError(f"operation {index} needs a paragraph with text and optional style")

    text = paragraph.get("text")
    if not isinstance(text, str) or (require_text and not text):
        raise WorkspaceError(f"operation {index} paragraph text must be a string")
    if len(text) > MAX_TEXT_LENGTH:
        raise WorkspaceError(f"operation {index} paragraph text is too long")

    style = paragraph.get("style")
    if style is not None and (not isinstance(style, str) or not style or len(style) > 128):
        raise WorkspaceError(f"operation {index} paragraph style is invalid")
    return text, style


def validate_operations(operations: list[dict[str, Any]]) -> None:
    allowed_keys = {
        "append": {"op", "paragraph"},
        "prepend": {"op", "paragraph"},
        "replace": {"op", "find", "paragraph"},
        "set_title": {"op", "paragraph"},
        "add_heading": {"op", "level", "paragraph"},
    }

    for index, operation in enumerate(operations, start=1):
        kind = operation.get("op")
        if kind not in allowed_keys:
            raise WorkspaceError(f"operation {index} has an unsupported op")
        if set(operation) - allowed_keys[kind]:
            raise WorkspaceError(f"operation {index} contains unsupported fields")

        if kind == "replace":
            find = operation.get("find")
            if not isinstance(find, str) or not find or len(find) > MAX_TEXT_LENGTH:
                raise WorkspaceError(f"operation {index} find must be a non-empty string")
            paragraph_spec(operation, index, require_text=False)
            continue

        paragraph_spec(operation, index, require_text=kind in {"set_title", "add_heading"})
        if kind == "add_heading":
            if "level" not in operation:
                raise WorkspaceError(f"operation {index} needs a heading level")
            level = operation["level"]
            if isinstance(level, bool) or not isinstance(level, int) or not 1 <= level <= 9:
                raise WorkspaceError(f"operation {index} heading level must be an integer from 1 to 9")


def validate_docx_zip(path: Path, max_bytes: int) -> None:
    if path.stat().st_size > max_bytes:
        raise WorkspaceError("DOCX exceeds the file size limit")
    if not zipfile.is_zipfile(path):
        raise WorkspaceError("DOCX is not a valid ZIP package")

    with zipfile.ZipFile(path) as package:
        entries = package.infolist()
        if len(entries) > MAX_ZIP_ENTRIES:
            raise WorkspaceError("DOCX contains too many package entries")
        if sum(entry.file_size for entry in entries) > MAX_UNCOMPRESSED_BYTES:
            raise WorkspaceError("DOCX uncompressed content is too large")
        if "word/document.xml" not in package.namelist():
            raise WorkspaceError("DOCX is missing word/document.xml")
        damaged_entry = package.testzip()
        if damaged_entry is not None:
            raise WorkspaceError("DOCX contains a damaged ZIP entry")
        document_entry = package.getinfo("word/document.xml")
        if document_entry.file_size > MAX_DOCUMENT_XML_BYTES:
            raise WorkspaceError("word/document.xml is too large")
        document_xml = package.read(document_entry)
        if b"<!DOCTYPE" in document_xml.upper():
            raise WorkspaceError("DOCX XML must not contain a DTD")
        try:
            ElementTree.fromstring(document_xml)
        except ElementTree.ParseError as exc:
            raise WorkspaceError("DOCX contains invalid word/document.xml") from exc


def load_document(input_path: Path | None) -> Any:
    if input_path is None:
        return Document()
    if not input_path.is_file():
        raise WorkspaceError("input DOCX must be an existing file")
    if input_path.suffix.lower() != ".docx":
        raise WorkspaceError("input file must use the .docx extension")
    validate_docx_zip(input_path, MAX_INPUT_BYTES)
    return Document(str(input_path))


def add_paragraph(document: Any, text: str, style: str | None, *, prepend: bool = False) -> None:
    if prepend:
        element = OxmlElement("w:p")
        document.element.body.insert(0, element)
        paragraph = Paragraph(element, document._body)
        paragraph.add_run(text)
    else:
        paragraph = document.add_paragraph(text)
    if style is not None:
        paragraph.style = style


def apply_operations(document: Any, operations: list[dict[str, Any]]) -> None:
    for index, operation in enumerate(operations, start=1):
        kind = operation["op"]
        text, style = paragraph_spec(
            operation,
            index,
            require_text=kind in {"set_title", "add_heading"},
        )

        if kind in {"append", "prepend"}:
            add_paragraph(document, text, style, prepend=kind == "prepend")
        elif kind == "replace":
            find = operation["find"]
            matches = 0
            for paragraph in document.paragraphs:
                if find in paragraph.text:
                    paragraph.text = paragraph.text.replace(find, text)
                    if style is not None:
                        paragraph.style = style
                    matches += 1
            if matches == 0:
                raise WorkspaceError(f"operation {index} replace target was not found")
        elif kind == "set_title":
            if document.paragraphs:
                paragraph = document.paragraphs[0]
                paragraph.text = text
                paragraph.style = style or "Title"
            else:
                add_paragraph(document, text, style or "Title", prepend=True)
            document.core_properties.title = text
        elif kind == "add_heading":
            add_paragraph(document, text, style or f"Heading {operation.get('level', 1)}")

        if len(document.paragraphs) > MAX_PARAGRAPHS:
            raise WorkspaceError("document paragraph limit exceeded")


def save_document(document: Any, output_path: Path) -> int:
    if output_path.suffix.lower() != ".docx":
        raise WorkspaceError("output file must use the .docx extension")
    if output_path.exists() and not output_path.is_file():
        raise WorkspaceError("output path must name a file")

    output_path.parent.mkdir(parents=True, exist_ok=True)
    temporary_path: Path | None = None
    try:
        with tempfile.NamedTemporaryFile(
            prefix=".word-edit-",
            suffix=".docx",
            dir=output_path.parent,
            delete=False,
        ) as temporary:
            temporary_path = Path(temporary.name)

        document.save(str(temporary_path))
        validate_docx_zip(temporary_path, MAX_OUTPUT_BYTES)
        reopened = Document(str(temporary_path))
        paragraphs = len(reopened.paragraphs)
        os.replace(temporary_path, output_path)
        temporary_path = None
        return paragraphs
    finally:
        if temporary_path is not None:
            temporary_path.unlink(missing_ok=True)


def display_path(path: Path, root: Path) -> str:
    return path.relative_to(root).as_posix()


def main(argv: list[str]) -> int:
    if len(argv) != 4:
        return emit_error("usage: edit_word.py input.docx output.docx operations.json")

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
        document = load_document(input_path)
        apply_operations(document, operations)
        paragraphs = save_document(document, output_path)

        result = {
            "ok": True,
            "input": "-" if input_path is None else display_path(input_path, root),
            "output": display_path(output_path, root),
            "bytes": output_path.stat().st_size,
            "paragraphs": paragraphs,
        }
        print(json.dumps(result, ensure_ascii=False, separators=(",", ":")))
        return 0
    except Exception as exc:
        return emit_error(str(exc) or type(exc).__name__)


if __name__ == "__main__":
    raise SystemExit(main(sys.argv))
