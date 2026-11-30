# nova_review.vxart

The 2.5D package built from `../kit/` by `tools/AvatarArt/kit_build.py`:

```
mkdir kit && cp art/characters/nova/master/nova_master_neutral.png art/characters/nova/kit/*.png kit/
python3 -I tools/AvatarArt/kit_build.py kit art/characters/nova/landmarks.json art/characters/nova/build/nova_review.vxart --profile nova
```

The kit folder contains the approved master, the approved blink asset and the owner's mouth batch (development assets).

**Status: review build. Not shipped.** The installer still contains no character package. CI copies this package into the development-character folder, where it is used for the companion self-test, the mode measurements and the real-window desktop recording. That gives every measurement real art. It becomes a shipping asset only after the owner accepts the mouth shapes as final; the body kit (N3) is still missing.
6e89c896d1bcdd89e7268d271f8841f60374608163168b3bcb033aa47c5e1d82  art/characters/nova/build/nova_review.vxart
