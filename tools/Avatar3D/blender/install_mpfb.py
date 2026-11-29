"""CI helper: installs MPFB2 (GPL-3 authoring tool, not shipped) as a Blender extension and the CC0 asset packs."""
import bpy, os, sys, shutil, glob, importlib, addon_utils
src, packs = sys.argv[-2], sys.argv[-1]
dst = os.path.join(bpy.utils.user_resource('EXTENSIONS', path='user_default', create=True), 'mpfb')
if not os.path.exists(dst): shutil.copytree(src, dst)
addon_utils.enable('bl_ext.user_default.mpfb', default_set=True, persistent=True)
bpy.ops.wm.save_userpref()
M = 'bl_ext.user_default.mpfb'
AS = importlib.import_module(M + '.services.assetservice').AssetService
LS = importlib.import_module(M + '.services.locationservice').LocationService
target = LS.get_user_data(); os.makedirs(target, exist_ok=True)
for z in sorted(glob.glob(os.path.join(packs, '*.zip'))):
    print('installing', os.path.basename(z), AS.check_asset_pack_zip(z), AS.fix_and_extract_asset_pack_zip(z, target), flush=True)
print('user data', target, os.listdir(target))
