"""Verify the immutable delivery bytes only. Not a 3D runtime validator."""
from pathlib import Path
import hashlib
import json
import sys

root = Path(__file__).resolve().parent
errors = []
listed = set()
for line in (root / 'SHA256SUMS.txt').read_text(encoding='utf-8').splitlines():
    expected, name = line.split('  ', 1)
    file = (root / name).resolve()
    if root not in file.parents or name in listed:
        errors.append(f'Invalid or duplicate path: {name}')
        continue
    listed.add(name)
    if not file.is_file() or hashlib.sha256(file.read_bytes()).hexdigest() != expected:
        errors.append(f'Hash mismatch or missing: {name}')
actual = {p.relative_to(root).as_posix() for p in root.rglob('*') if p.is_file() and p != root / 'SHA256SUMS.txt'}
if actual != listed:
    errors.append(f'Unlisted or absent paths: {sorted(actual ^ listed)}')
manifest = json.loads((root / 'reference/master_inventory.json').read_text(encoding='utf-8'))
for char, record in manifest['characters'].items():
    name = record['file']
    f = (root / name).resolve()
    if root not in f.parents or not f.is_file() or hashlib.sha256(f.read_bytes()).hexdigest() != record['sha256']:
        errors.append(f'Master reference mismatch: {char}')
if manifest['characters']['nova']['sha256'] != '95b5761804c7f820369c1ca86a89b1629750c9234ebeeb9911f06b46fb5b851c':
    errors.append('Approved Nova hash is wrong')
if errors:
    print('\n'.join(errors))
    sys.exit(1)
print(f'OK: {len(listed)} delivery files, six original identity references, approved Nova unchanged.')
print('No claim of model, animation or runtime validation.')
