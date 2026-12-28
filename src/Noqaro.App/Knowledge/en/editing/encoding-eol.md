---
title: Change File Encoding and Line Endings
summary: Reopen or convert files with a specific text encoding, and normalize mixed line endings.
order: 20
keywords: [encoding, UTF-8, BOM, line endings, LF, CRLF, mixed line endings, garbled text]
---

# Change File Encoding and Line Endings

A **character encoding** controls how a file's raw data is turned into readable text (modern files typically use `UTF-8`, while older files may use legacy code pages), and **line endings** are the invisible markers separating lines (`CRLF` on Windows, `LF` on macOS and Linux). The bottom bar of the text editor displays the caret position, line ending format, and character encoding for the active file.

## Reopen vs. save with another encoding

Click the **encoding button** at the bottom-right of the editor to choose between two actions:

- **Reopen with Encoding**: Re-reads the file from disk using the selected encoding while keeping the file on disk untouched—useful when an older file shows garbled text.
- **Save with Encoding**: Sets the target encoding for the open document and writes the converted file when you press ++ctrl+s++.

## Switch or normalize line endings

- **Change line endings**: Click the `LF` or `CRLF` indicator on the editor status strip, select `LF (\n)` or `CRLF (\r\n)`, and press ++ctrl+s++ to save.
- **Fix mixed line endings**: When a file mixes `LF` and `CRLF`, a warning banner appears at the top of the editor and the status indicator highlights the mismatch. Click **LF** or **CRLF** directly on the banner to unify all line breaks, then save the file.
