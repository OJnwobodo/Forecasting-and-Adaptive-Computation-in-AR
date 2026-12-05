"""Execute the paper notebook using ordinary CPython; no Jupyter server required."""
from pathlib import Path
import argparse
import contextlib
import datetime
import hashlib
import io
import json
import os
import sys
import time
import traceback
import csv

ROOT = Path(__file__).resolve().parent
sys.path.insert(0, str(ROOT))
from src import reporting


def manifest():
    rows = []
    for p in sorted(ROOT.rglob('*')):
        relative = p.relative_to(ROOT)
        if not p.is_file() or {'__pycache__', '.git', '.ipynb_checkpoints', '.venv', 'tmp'}.intersection(relative.parts):
            continue
        if relative.as_posix() in ['MANIFEST.csv', 'SHA256SUMS']:
            continue
        rows.append({'path': relative.as_posix(), 'bytes': p.stat().st_size,
                     'sha256': hashlib.sha256(p.read_bytes()).hexdigest()})
    with (ROOT / 'MANIFEST.csv').open('w', newline='', encoding='utf-8') as f:
        w = csv.DictWriter(f, fieldnames=['path', 'bytes', 'sha256'])
        w.writeheader()
        w.writerows(rows)
    (ROOT / 'SHA256SUMS').write_text(''.join(f"{r['sha256']}  {r['path']}\n" for r in rows),
                                   encoding='utf-8')
    return len(rows)


def run():
    path = ROOT / 'Paper_Analysis.ipynb'
    notebook = json.loads(path.read_text(encoding='utf-8'))
    assert notebook['nbformat'] == 4 and notebook['nbformat_minor'] == 5
    assert len({c['id'] for c in notebook['cells']}) == len(notebook['cells'])
    namespace = {'__name__': '__notebook__', '__file__': str(path)}
    legacy_reads = []
    def input_audit(event, arguments):
        if event != 'open' or not arguments or not isinstance(arguments[0], (str, bytes)):
            return
        name = os.fsdecode(arguments[0])
        if any(old in name for old in ['TVCG_Final_Analysis_20261202',
                                      'TVCG_Results_Reconciled_20261205',
                                      'TVCG_Spike_Adaptation_Figure_20261205']):
            legacy_reads.append(name)
            raise RuntimeError('The paper-only run attempted to read a legacy evidence directory.')
    sys.addaudithook(input_audit)
    previous = Path.cwd()
    os.chdir(ROOT)
    executed, started = 0, time.time()
    try:
        for i, cell in enumerate(notebook['cells']):
            if cell['cell_type'] != 'code':
                continue
            executed += 1
            source = ''.join(cell['source']) if isinstance(cell['source'], list) else cell['source']
            cell['execution_count'] = executed
            cell['outputs'] = []
            captures = []
            reporting.CAPTURE = captures
            stdout, stderr = io.StringIO(), io.StringIO()
            print(f'Executing cell {executed}: {source.splitlines()[0]}', flush=True)
            begin = time.time()
            try:
                with contextlib.redirect_stdout(stdout), contextlib.redirect_stderr(stderr):
                    exec(compile(source, f'Paper_Analysis_cell_{executed}', 'exec'), namespace)
            except Exception as error:
                cell['outputs'] = [{'output_type': 'error', 'ename': type(error).__name__,
                                    'evalue': str(error), 'traceback': traceback.format_exc().splitlines()}]
                raise
            finally:
                reporting.CAPTURE = None
                if stdout.getvalue():
                    cell['outputs'].insert(0, {'output_type': 'stream', 'name': 'stdout',
                                               'text': stdout.getvalue().splitlines(keepends=True)})
                if stderr.getvalue():
                    cell['outputs'].append({'output_type': 'stream', 'name': 'stderr',
                                            'text': stderr.getvalue().splitlines(keepends=True)})
                cell['outputs'].extend(captures)
                cell['metadata']['execution_seconds'] = round(time.time() - begin, 3)
                path.write_text(json.dumps(notebook, ensure_ascii=False, indent=1) + '\n', encoding='utf-8')
        notebook['metadata']['reproducibility'] = {
            'execution_method': 'CPython exec of every code cell in order, shared namespace',
            'jupyter_kernel_used_for_packaged_execution': False,
            'executed_code_cells': executed, 'errors': 0,
            'participants': 12, 'analysis_scope': 'final paper only',
            'participant_data_used_for_fitting': False}
        path.write_text(json.dumps(notebook, ensure_ascii=False, indent=1) + '\n', encoding='utf-8')
        receipt = {'executed_code_cells': executed, 'errors': 0,
                   'elapsed_seconds': round(time.time() - started, 3),
                   'completed_utc': datetime.datetime.now(datetime.timezone.utc).isoformat(),
                   'method': 'CPython cell execution; also runnable in a standard Jupyter Python kernel',
                   'legacy_evidence_folders_accessed': bool(legacy_reads),
                   'notebook_sha256': hashlib.sha256(path.read_bytes()).hexdigest()}
        (ROOT / 'audit/notebook_execution.json').write_text(json.dumps(receipt, indent=2) + '\n')
        count = manifest()
        print(f'Completed {executed} code cells; errors=0. Manifest contains {count} files.', flush=True)
    finally:
        os.chdir(previous)


if __name__ == '__main__':
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--manifest-only', action='store_true')
    args = parser.parse_args()
    if args.manifest_only:
        print(f'Manifested {manifest()} files.')
    else:
        run()
