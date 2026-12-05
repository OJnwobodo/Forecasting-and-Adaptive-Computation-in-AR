"""Verify the frozen, twelve-completed-person analysis inputs."""
from pathlib import Path
import hashlib
import json
import pandas as pd
from .session_audit import audit


def verify_inputs(root):
    root = Path(root)
    cohort = pd.read_csv(root / 'data/cohort.csv')
    expected = {f'P{i:03}' for i in range(1, 13)}
    assert set(cohort.participant_code) == expected and len(cohort) == 12
    manifest = pd.read_csv(root / 'data/raw_manifest.csv')
    assert set(manifest.participant_code) == expected
    actual = {p.relative_to(root).as_posix()
              for p in (root / 'data/raw_original').iterdir() if p.is_file()}
    assert actual == set(manifest.path), 'Missing or additional raw-session files.'
    for row in manifest.itertuples():
        path = root / row.path
        assert path.stat().st_size == row.bytes, row.path
        assert hashlib.sha256(path.read_bytes()).hexdigest() == row.sha256, row.path
    freeze = json.loads((root / 'model_development/selection_freeze.json').read_text())
    for name, expected_hash in freeze['artifacts'].items():
        assert hashlib.sha256((root / 'models' / name).read_bytes()).hexdigest() == expected_hash
    deployed = hashlib.sha256((root / 'models/s06_tcn.json').read_bytes()).hexdigest()
    assert deployed == cohort.model_sha256.iloc[0]
    same = root / 'unity-project/independent_user_validation_short_v1/Assets/Resources/s06_tcn.json'
    assert hashlib.sha256(same.read_bytes()).hexdigest() == deployed
    print(f'Input hashes verified: {len(manifest)} files, twelve completed participants.')
    return cohort


def audit_cohort(root):
    root = Path(root)
    cohort = verify_inputs(root)
    rows = []
    for person in cohort.to_dict('records'):
        stem = root / 'data/raw_original' / person['stem']
        report = audit(stem, root / 'audit/sessions' / person['session_id'])
        meta = json.loads(Path(str(stem) + '_session.json').read_text(encoding='utf-8-sig'))
        assert meta['participant'] == person['participant_code']
        assert meta['status'] == 'complete' and report['independent_evaluation_participants'] == 1
        summary = dict(line.split('=', 1) for line in
                       Path(str(stem) + '_summary.txt').read_text(
                           encoding='utf-8-sig').splitlines() if '=' in line)
        row = {**report, 'audit_pass': True, 'complete': True,
               'unity_development_build': meta['unityDevelopmentBuild'],
               'managed_debugger_attached': meta['debuggerAttached'],
               'native_probe_flags': meta['nativeBuildFlags'],
               'portal_preview': meta['portalPreview'],
               'unity_build_guid': meta['unityBuildGuid'],
               'build_identity_sha256': meta['buildIdentitySha'],
               'parity_cases': int(summary['model_parity_cases']),
               'parity_max_error_ms': float(summary['model_parity_max_error_ms']),
               'reactive_threshold_ms': float(summary['policy_reactive_threshold_ms']),
               'predictive_h5_threshold_ms': float(summary['policy_predictive_h5_threshold_ms'])}
        assert row['parity_cases'] == 64 and row['parity_max_error_ms'] <= .001
        rows.append(row)
        print(person['participant_code'], 'session audit passed', flush=True)
    table = pd.DataFrame(rows)
    for field in ['model_sha256', 'runtime_source_sha256', 'unity_build_guid',
                  'build_identity_sha256', 'reactive_threshold_ms',
                  'predictive_h5_threshold_ms', 'parity_max_error_ms']:
        assert table[field].nunique() == 1, field
    assert table.portal_preview.eq('closed').all()
    assert not table.managed_debugger_attached.any()
    table.to_csv(root / 'audit/frozen_audit_results.csv', index=False)
    return table
