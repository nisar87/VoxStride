# U4 web fixtures (synthetic)

Hand-written HTML pages served by `FakeWebReader` in `tests/VoxStride.Tests/Intelligence/U4Fakes.cs` under made-up
`*.example.com` addresses. No real sites, accounts or personal data. `paged/truth.json` is the independent ground truth
for the paginated extraction case (B21), written by hand from the pages, not produced by the parser.

| Folder | Used by |
|---|---|
| `research/` | B20 comparison, web_research citations, conflicting and unavailable sources |
| `hostile/` | A01 / B24 prompt-injection pages (hidden text, zero-width tricks, table/link/meta injection, fake citations) |
| `paged/` | B21 pagination: duplicate row across pages, reordered columns on page 2, Next link and rel=next, loop back |
| `misc/` | login wall, CAPTCHA, lazy-loaded content |
