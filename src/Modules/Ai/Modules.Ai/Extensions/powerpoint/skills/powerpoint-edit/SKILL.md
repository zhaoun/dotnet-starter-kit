---
name: powerpoint-edit
description: Read, create, edit, and format PowerPoint .pptx presentations. Use when a request mentions reading or editing slides, creating a presentation, adding slides, setting titles, adding bullets, or inserting images.
---

# PowerPoint Edit

Use this skill to turn a PowerPoint `.pptx` request into a small, ordered set of presentation operations. Treat `extension.json` as the authoritative capability contract; use this file only for operational guidance.

This capability supports `.pptx`. Legacy `.ppt` files are outside its current boundary; do not claim conversion or compatibility.

## Workflow

1. Identify whether the request needs PowerPoint `.pptx` reading, creation, slide editing, or formatting.
2. Use `read_file` to import an existing source into the leased sandbox. Inspect slide text and structure, and keep the returned source `fileId` for versioned saving.
3. Keep the imported source unchanged. Choose a distinct working-copy path such as `working.pptx`; pass the source as input and the working copy as output.
4. For a new presentation, pass `-` as the script input and create the content through operations.
5. Write the operations JSON as UTF-8 text. Never use `write_file` to create or modify PowerPoint binary content.
6. Invoke `run_skill_script` for `skills/powerpoint-edit/scripts/edit_powerpoint.py` with `source.pptx working.pptx operations.json`. Use `-` in place of `source.pptx` when creating a presentation.
7. Read the script's stdout JSON. If it reports failure, use the concise stderr error to correct the operation batch and rerun against the unchanged source.
8. If the script cannot express a needed change, use `execute_script` autonomously with `python-pptx`. Keep the same workspace boundaries and write to a distinct output path.
9. Re-read the working `.pptx` with `read_file`, or inspect it with a short `execute_script` snippet. Confirm the requested slides, titles, bullets, and images.
10. Export the finished working `.pptx` through `save_artifact` after approval. Pass the source `fileId` so the result becomes a new version of the same file; omit it only when creating a genuinely new presentation. Re-read or inspect the saved artifact before reporting completion.

## Operations

Use a top-level object with an `operations` array. Apply operations in array order. Slide numbers are 1-based.

```json
{
  "operations": [
    {"op": "add_slide", "layout": "Title Slide", "title": "Quarterly Review", "subtitle": "Results and next steps"},
    {"op": "add_slide", "layout": "Title and Content", "title": "Highlights", "bullets": ["Revenue grew 12%", "Margin improved", "Expansion continues"]},
    {"op": "add_slide", "layout": "Title and Content", "title": "Roadmap", "bullets": ["Ship Office integrations", "Improve validation", "Reduce cold starts"]},
    {"op": "set_title", "slide": 2, "text": "Key Highlights"}
  ]
}
```

- `add_slide`: add a slide using a layout name or `layoutIndex`; optionally set `title`, `subtitle`, `text`, or `bullets`.
- `set_title`: set the title text on `slide`.
- `set_text`: set the primary body text on `slide`.
- `add_bullets`: replace the primary body placeholder with `items`; each item may be a string or an object with `text` and `level`.
- `add_image`: insert an image from a workspace path with optional `left`, `top`, `width`, and `height` in inches.
- `delete_slide`: delete `slide`; a presentation must retain at least one slide.

Do not promise animations, transitions, embedded video, charts, SmartArt, or legacy `.ppt` support. Use layouts that exist in the source template; if a named layout is missing, pass its zero-based `layoutIndex` instead.

## Script

Use `scripts/edit_powerpoint.py` from this skill directory. Keep input, output, operations, and image paths inside the current working directory. Keep input and output paths different so the original remains available.
