# Owner verification checklist

These items cannot be verified in CI or in the development sandbox. They need your PC, your accounts or your judgement. Each one stays open until you run it. Commands and steps are added as the phases deliver the features.

| ID | What | Why CI cannot do it | Phase | Status |
|---|---|---|---|---|
| OV-01 | Real microphone: wake word, conversation, barge-in and correction on your PC while a multi-step task runs | CI runners have no microphone or speakers | U2, U9 | open |
| OV-02 | Live provider behaviour with your own keys stored locally (Gemini Live voice; Claude/OpenAI/Gemini reasoning), with a budget you set | No production keys in CI; no paid calls without your approval | U9 | open |
| OV-03 | English, Urdu and mixed English/Urdu commands with real voices (consented recordings or live) | Needs real speakers | U9 | open |
| OV-04 | Multi-monitor and DPI scaling on your displays | Runner has one virtual display | U3, U10 | open |
| OV-05 | Physical GPU idle and active resource use per character mode | Runner renders on WARP software | U10 | open |
| OV-06 | Character visual acceptance: all six characters, normal and enlarged recordings, gestures and lip sync | Owner judgement; art pending | U10 | open (Nova face kit integrated; body kit and five masters pending) |
| OV-07 | Package install/update/uninstall on a disposable Windows VM (not your daily PC) | No disposable VM with consent yet | U6 | open |
| OV-08 | Install, upgrade from the previous version and uninstall on your PC; settings and keys preserved | Owner hardware and data | U12 | open |
| OV-09 | Live websites (optional) for browser cases, only with your permission per site | Fixture sites in CI | U4 | open |
| OV-10 | Signing and distribution decision (unsigned installer today) | Purchase or decision needed | U12 | open |
