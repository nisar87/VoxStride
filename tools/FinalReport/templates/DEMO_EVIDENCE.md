# Demo evidence

**No real screen recordings of VoxStride exist.** Nobody has recorded the app on a real PC. What exists is automated visual
evidence from the GitHub Windows runner: pictures and one short video made by the installed app's self-test on a clean CI
machine with synthetic data only (no user, no personal files). They show that windows, characters and states render; they
are **not** a product demo of real tasks and not proof of real-voice quality.

## 1. Visual evidence produced by CI

The self-test prints each file base64-encoded into the job log between `BEGIN-PNG <name>` / `END-PNG` (and `BEGIN-MP4`).
The test-results artifact holds the test output.

{{ci_images}}

To extract a picture from a log: download the log (`gh run view <run> --log > ci.log`), take the lines after `BEGIN-PNG
<name>` up to `END-PNG <name>`, keep the text after `PNG:` on each line, join and base64-decode. CI images are not committed
to the repository (CLAUDE.md: no screenshots) and are excluded from the source archive.

Other CI visual checks: UI accessibility ${ci.primary.a11y}; DPI 100/150/200 % fit (U10, run 46561456216).

## 2. Recordings the owner must make

Use your own PC; keep the files private (do not commit them). Windows has two free recorders: **Xbox Game Bar** (Win+Alt+R
starts/stops recording the active window) and **Snipping Tool** (Record button). Speak normally.

| # | Recording | Length | Shows |
|---|---|---|---|
| 1 | Companion at normal size, then enlarged, each of the six characters: idle, listening, speaking, a gesture | 1 min each | visual quality (section 8 "Visual quality", OV-06) |
| 2 | Live conversation: wake word, question, interruption, correction, Urdu/mixed sentence | 2 min | voice (OV-01, OV-03) |
| 3 | Background task (e.g. organise a copy folder) while you keep talking; open Tasks, pause, resume | 3 min | concurrency (OV-U9-2), task center |
| 4 | A delete request: the question, your spoken "yes", the Recycle Bin | 1 min | approvals |
| 5 | PC health questions compared with Task Manager | 2 min | OV-11 |
| 6 | Word/Excel/PowerPoint outputs opened in Office | 2 min | OV-U5-1/2 |
| 7 | Two monitors (if available): moving the companion, restoring a workspace | 2 min | OV-04 |

Before sharing any recording, check that no personal file names, e-mails or keys are visible.
