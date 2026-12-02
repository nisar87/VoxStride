# nova_review.vxart

The 2.5D package built from `../kit/` by `tools/AvatarArt/kit_build.py`:

```
mkdir kit && cp art/characters/nova/master/nova_master_neutral.png art/characters/nova/kit/*.png kit/
python3 -I tools/AvatarArt/kit_build.py kit art/characters/nova/landmarks.json art/characters/nova/build/nova_review.vxart --profile nova
```

The kit folder contains the approved master, the approved blink asset and the owner's mouth batch (development assets).

**Status: shipped (Artistic 2.5D M1).** The app links this file as `Assets/Characters2D/nova.vxart` and the bundled package always wins; the development folder is read only with `VOXSTRIDE_DEV_CHARACTERS=1`. The master and blink are approved; the mouth shapes are development assets until the owner accepts them as final. The body kit (N3) and the pendant layer (`nova_pendant_removed.png`, Batch A/B) are not in it yet.

Below the mouth centre each mouth shape is limited to an oval around the lips, so the jaw corners always come from the master (fixes the dark jaw notches under F and smile-open, 2026-12-03).

05b4048d4c673b6c4dec683e55978f83b966f64720f0ec4997e4844bc64ee6c1  art/characters/nova/build/nova_review.vxart

Shortcut for a whole delivery: `python3 -I tools/AvatarArt/charkit.py batch <batch.zip> --profile nova --install`.
