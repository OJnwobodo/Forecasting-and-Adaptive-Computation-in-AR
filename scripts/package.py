"""Package and hash-check the complete paper artifact after reproduction."""
from pathlib import Path
import csv
import hashlib
import json
import sys
import zipfile

ROOT = Path(__file__).resolve().parents[1]
sys.path.insert(0, str(ROOT))
from reproduce import manifest


def main():
    count = manifest()
    with (ROOT / 'MANIFEST.csv').open(newline='', encoding='utf-8') as f:
        rows = list(csv.DictReader(f))
    archive = ROOT.with_suffix('.zip')
    with zipfile.ZipFile(archive, 'w', zipfile.ZIP_DEFLATED, compresslevel=6) as z:
        for row in rows:
            z.write(ROOT / row['path'], str(Path(ROOT.name) / row['path']))
        for name in ['MANIFEST.csv', 'SHA256SUMS']:
            z.write(ROOT / name, str(Path(ROOT.name) / name))
    with zipfile.ZipFile(archive) as z:
        assert len(z.infolist()) == len(rows) + 2
        for row in rows:
            data = z.read(str(Path(ROOT.name) / row['path']).replace('\\', '/'))
            assert len(data) == int(row['bytes']), row['path']
            assert hashlib.sha256(data).hexdigest() == row['sha256'], row['path']
    receipt = {'archive': archive.name, 'archive_bytes': archive.stat().st_size,
               'archive_sha256': hashlib.sha256(archive.read_bytes()).hexdigest(),
               'manifested_files': count, 'archive_file_hashes_verified': True}
    archive.with_suffix('.zip.sha256').write_text(
        receipt['archive_sha256'] + '  ' + archive.name + '\n', encoding='utf-8')
    archive.with_suffix('.delivery.json').write_text(json.dumps(receipt, indent=2) + '\n')
    print(json.dumps(receipt, indent=2))


if __name__ == '__main__':
    main()
