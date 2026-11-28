---
name: word-edit
description: Read, create, edit, and format Word .docx documents. Use when a request mentions reading or editing a Word file, creating a Word document, or formatting Word content.
---

# Word Edit

Use this skill to turn a Word `.docx` request into a small, ordered set of document operations. Treat `extension.json` as the authoritative capability contract; use this file only for operational guidance.

This capability supports `.docx`. Legacy `.doc` files are outside its current boundary; do not claim conversion or compatibility.

## Workflow

1. Identify whether the request needs Word `.docx` reading, creation, editing, or formatting.
2. Use `read_file` to import an existing source into the leased sandbox. Inspect its current text and structure before planning changes, and keep the returned source `fileId` for versioned saving.
3. Keep the imported source unchanged. Choose a distinct working-copy path such as `working.docx`; pass the source as input and the working copy as output.
4. For a new document, pass `-` as the script input and create the content through operations.
5. Write the operations JSON as UTF-8 text. Never use `write_file` to create or modify Word binary content.
6. Invoke `run_skill_script` for `skills/word-edit/scripts/edit_word.py` with `source.docx working.docx operations.json`. Use `-` in place of `source.docx` when creating a document.
7. Read the script's stdout JSON. If it reports failure, use the concise stderr error to correct the operation batch and rerun against the unchanged source.
8. If the script cannot express a needed change, use `execute_script` autonomously with `python-docx`. Keep the same workspace boundaries and write to a distinct output path.
9. Re-read the working `.docx` with `read_file`, or inspect it with a short `execute_script` snippet. Confirm the requested paragraphs, title, headings, and formatting.
10. Export the finished working `.docx` through `save_artifact` after approval. Pass the source `fileId` so the result becomes a new version of the same file; omit it only when creating a genuinely new document. Re-read or inspect the saved artifact before reporting completion.

## Operations

Use a top-level object with an `operations` array. Apply operations in array order.

```json
{
  "operations": [
    {"op": "set_title", "paragraph": {"text": "Quarterly Report", "style": "Title"}},
    {"op": "add_heading", "level": 1, "paragraph": {"text": "Summary"}},
    {"op": "append", "paragraph": {"text": "Prepared for the review board."}},
    {"op": "replace", "find": "review board", "paragraph": {"text": "steering committee"}},
    {"op": "prepend", "paragraph": {"text": "Internal draft", "style": "Subtitle"}}
  ]
}
```

Represent each paragraph as `{ "text": "...", "style": "..." }`; omit `style` to keep the default or existing paragraph style.

- Use `append` to add a paragraph at the end of the document body.
- Use `prepend` to insert a paragraph before the existing body content.
- Use `replace` to replace every case-sensitive occurrence of `find` within individual body paragraphs. Supply replacement content in `paragraph`. Treat a missing match as an error and refine `find` instead of ignoring it.
- Use `set_title` to set the first visible paragraph and the document title metadata. Default its style to `Title`; use a blank document when the title should be the first paragraph.
- Use `add_heading` with an integer `level` from 1 through 9. Default its style to `Heading {level}`; provide `paragraph.style` only when a different paragraph style is intended.

Use built-in paragraph style names such as `Normal`, `Title`, `Subtitle`, and `Heading 1`. Limit guidance to paragraph styles and heading levels; do not promise tables, inline-run formatting, or tracked changes. Expect text replacement to normalize inline formatting in the replaced paragraph.

## Script

Use `scripts/edit_word.py` from this skill directory. Keep input, output, and operations paths inside the current working directory. Keep input and output paths different so the original remains available.
