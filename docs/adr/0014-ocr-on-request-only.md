# ADR-0014: OCR runs only on the user's own request, on the PC; no separate switch

- Status: accepted (2026-12-02; the owner delegated the decision)
- Context: the master plan (§U5) says "scanned OCR opt-in". OCR (handoff item 1) reads pictures and scanned PDF pages with
  Windows' built-in recognizer (`src/VoxStride.Ocr`, loaded on first use).
- Decision: the user's request to read that file **is** the opt-in. OCR runs only inside `files_read_document` for a file
  the user asked about; never in the background, never for indexing or search, never on screenshots or the screen. No
  Settings switch.
- Why no switch: OCR is offline and changes nothing; it sends nothing anywhere by itself. Its text leaves the PC only as a
  tool result to the user's chosen AI provider, exactly like the text of any document the user asks to read (already
  covered by the provider consent and `PRIVACY_AND_DATA_FLOWS.md`). A switch would add a setting that protects nothing
  extra, and a voice user who says "read this scan" would only get a refusal to go and change it.
- Safeguards kept: OCR text is untrusted (careful mode applies after it is read), labelled "text from OCR, may contain
  errors", at most 20 scanned pages and 90 s per request, no Urdu (Windows OCR has none; reported, not guessed).
- Revisit if: OCR is ever used automatically (screen reading, vision fusion, folder indexing) — that needs its own consent.
- Evidence: `OcrTests` (core), `WindowsOcrTests` (real Windows OCR on CI), installed smoke check "ocr not loaded at startup".
