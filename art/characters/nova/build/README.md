# nova_review.vxart

The 2.5D package built from `../kit/` by `tools/AvatarArt/kit_build.py`:

```
mkdir kit && cp art/characters/nova/master/nova_master_neutral.png art/characters/nova/kit/*.png kit/
python3 -I tools/AvatarArt/kit_build.py kit art/characters/nova/landmarks.json art/characters/nova/build/nova_review.vxart --profile nova
```

The kit folder contains the approved master, the approved blink asset and the owner's mouth batch (development assets).

**Status: review build. Not shipped.** The installer still contains no character package. CI copies this package into the development-character folder, where it is used for the companion self-test, the mode measurements and the real-window desktop recording. That gives every measurement real art. It becomes a shipping asset only after the owner accepts the mouth shapes as final; the body kit (N3) is still missing.
671eb267cf22a32580ffa5ec810d2da1231df28cf311f3f59e7c584495266194  art/characters/nova/build/nova_review.vxart

Shortcut for a whole delivery: `python3 -I tools/AvatarArt/charkit.py batch <batch.zip> --profile nova --install`.
