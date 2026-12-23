"""Check archived development code against the paper and frozen model assets.

No training, participant-data fitting, threshold retuning, or headset test occurs.
Run from the repository root: python development/verify_development.py
"""
from pathlib import Path
import datetime
import hashlib
import importlib.metadata
import importlib.util
import json
import pickle
import sys

import numpy as np
import pandas as pd
import torch

HERE = Path(__file__).resolve().parent
ROOT = HERE.parent


def sha(path):
    with Path(path).open('rb') as stream:
        return hashlib.file_digest(stream, 'sha256').hexdigest()


def load_module(name, path):
    # Keep verification from adding bytecode files to the archived source folder.
    sys.dont_write_bytecode = True
    spec = importlib.util.spec_from_file_location(name, path)
    module = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(module)
    return module


def verify():
    checks = []

    def require(name, condition):
        if not condition:
            raise AssertionError(name)
        checks.append({'check': name, 'status': 'PASS'})

    freeze_path = ROOT / 'data/model_development/selection_freeze.json'
    freeze = json.loads(freeze_path.read_text(encoding='utf-8-sig'))
    plan_path = HERE / 'evaluation_plan.json'
    plan = json.loads(plan_path.read_text(encoding='utf-8-sig'))
    provenance = json.loads((HERE / 'source_manifest.json').read_text(encoding='utf-8'))
    for item in provenance['original_files']:
        digest = sha(HERE / item['path'])
        require('Archived source bytes: ' + item['path'], digest == item['sha256'])
        if item['freeze_field']:
            require('Frozen identity: ' + item['path'], digest == freeze[item['freeze_field']])
    for name, digest in freeze['artifacts'].items():
        require('Frozen model asset: ' + name, sha(ROOT / 'data/models' / name) == digest)

    stages = ['training_sessions', 'validation_sessions', 'test_sessions']
    require('Three training, one validation, one development-test session',
            [len(plan[k]) for k in stages] == [3, 1, 1])
    require('Session assignments match the frozen record',
            all(plan[k] == freeze[k] for k in stages))
    development_ids = [s for k in stages for s in plan[k]]
    require('Development session splits do not overlap', len(set(development_ids)) == 5)
    cohort = pd.read_csv(ROOT / 'data/cohort.csv', dtype={'session_id': str})
    require('Twelve-person cohort is separate from development sessions',
            len(cohort) == 12 and not set(development_ids).intersection(cohort.session_id))
    require('Recorded development test excluded from selection; no refit',
            freeze['test_not_used_for_selection'] and freeze['no_refit_after_validation'])

    trainer = load_module('archived_forecaster_training', HERE / 'reference_code/train_s05_h1_h5.py')
    labels = load_module('archived_label_audit', HERE / 'reference_code/audit_s05_reference.py')
    exporter = load_module('archived_tcn_export', HERE / 'reference_code/export_s05_tcn_candidate.py')
    require('H1/H5, 32-frame histories, and 29 frozen input channels',
            trainer.HORIZONS == (1, 5) and trainer.HISTORY == 32 and
            trainer.CHANNELS == freeze['feature_channels'] and len(trainer.CHANNELS) == 29)
    require('Development training seed and epochs',
            trainer.SEED == plan['seed'] == freeze['fixed_parameters']['seed'] == 4103 and
            plan['tcn_epochs'] == 25)
    labels.check_label_alignment()
    require('Original forward-label and grab-boundary checks', True)

    candidates = json.loads((HERE / 'validation_candidates.json').read_text(encoding='utf-8'))
    expected = {
        'geometry_tree': [{'max_depth': d} for d in plan['geometry_tree_depths']],
        'gbdt': plan['gbdt_grid'],
        'tcn': [{'width': w, 'epochs': plan['tcn_epochs']} for w in plan['tcn_widths']],
    }
    canonical = lambda obj: json.dumps(obj, sort_keys=True)
    best = {}
    for family, grid in expected.items():
        rows = [r for r in candidates if r['family'] == family]
        require('Complete recorded candidate grid: ' + family,
                len(rows) == len(grid) and
                {canonical(r['config']) for r in rows} == {canonical(c) for c in grid})
        best[family] = max(rows, key=lambda r: (r['val_advance_ap'], -r['val_fine_mae_ms']))
        require('Frozen within-family choice: ' + family,
                best[family]['config'] == freeze['selected_configs'][family])
    winner = max(('gbdt', 'tcn'), key=lambda f: (best[f]['val_advance_ap'], -best[f]['val_fine_mae_ms']))
    require('Recorded validation AP/MAE rule selects the deployed TCN',
            winner == freeze['selected_learned_family'] == 'tcn')

    # These trusted serialized assets are opened only after their frozen hashes pass.
    for family in ['gbdt', 'geometry_tree']:
        with (ROOT / 'data/models' / (family + '.pkl')).open('rb') as stream:
            models = pickle.load(stream)
        require('Separate H1/H5 estimators: ' + family, len(models) == 2)
        if family == 'gbdt':
            require('GBDT settings reported in the paper', all(
                m.n_estimators == 160 and m.max_depth == 3 and
                m.learning_rate == .05 and m.min_samples_leaf == 20 for m in models))
        else:
            require('Context-only geometry-tree settings', all(
                m.max_depth == 3 and m.min_samples_leaf == 40 and m.n_features_in_ == 25 for m in models))

    # A cold-start origin is part of development's <=5-ms input rule. Availability
    # is additionally required in the independent-user transfer analysis.
    meta = pd.DataFrame({'service_mode': [2, 2, 2, 1, 2],
                         'last_search_ms': [0., 1., 2., 0., 6.],
                         'past_available': [0, 1, 1, 1, 1]})
    toy = {'meta': meta, 'y': np.array([[0, 0], [1, 1], [9, 9], [0, 0], [0, 0]], dtype=float)}
    pred = np.array([[1, 2], [3, 4], [1000, 1000], [2000, 2000], [3000, 3000]], dtype=float)
    require('Development eligibility matches the paper previous-work input rule',
            trainer.population(meta, advance=True).tolist() == [True, True, True, False, False])
    threshold = trainer.thresholds(toy, pred)
    require('Calibration excludes positive, non-fine, and already-expensive origins',
            threshold == [float(np.nextafter(3., np.inf)), float(np.nextafter(4., np.inf))])
    protocol = json.loads((ROOT / 'data/context/frozen_protocol/protocol.json').read_text(encoding='utf-8-sig'))
    require('Deployment H5 threshold is the recorded float32 conversion',
            float(np.float32(freeze['alert_thresholds_ms']['tcn'][1])) == protocol['predictive_h5_threshold_ms'])

    torch.set_num_threads(1)
    net = trainer.TemporalConv(freeze['selected_configs']['tcn']['width'])
    net.load_state_dict(torch.load(ROOT / 'data/models/tcn.pt', map_location='cpu', weights_only=True))
    net.eval()
    flat = json.loads((ROOT / 'data/models/s06_tcn.json').read_text(encoding='utf-8-sig'))
    norm = json.loads((ROOT / 'data/models/tcn_normalization.json').read_text(encoding='utf-8-sig'))
    require('TCN architecture and parameter count reported in the paper',
            len(net.convs) == 4 and [c.dilation[0] for c in net.convs] == [1, 2, 4, 8] and
            all(c.out_channels == 32 and c.kernel_size == (3,) for c in net.convs) and
            sum(p.numel() for p in net.parameters()) == 12194)
    for conv, layer in zip(net.convs, flat['layers']):
        np.testing.assert_array_equal(conv.weight.detach().numpy().ravel(), np.array(layer['weight'], dtype=np.float32))
        np.testing.assert_array_equal(conv.bias.detach().numpy(), np.array(layer['bias'], dtype=np.float32))
    np.testing.assert_array_equal(net.output.weight.detach().numpy().ravel(), np.array(flat['outputWeight'], dtype=np.float32))
    np.testing.assert_array_equal(net.output.bias.detach().numpy(), np.array(flat['outputBias'], dtype=np.float32))
    require('Original trained checkpoint and deployed JSON weights agree', True)

    parity = json.loads((ROOT / 'data/models/s06_tcn_parity.json').read_text(encoding='utf-8-sig'))
    windows = np.array(parity['input'], dtype=np.float32).reshape(64, 32, 29)
    reference = np.array(parity['expected'], dtype=np.float32).reshape(64, 2)
    pytorch_pred = trainer.tcn_predict(net, windows, norm)
    bundle = dict(normalization=norm, channels=trainer.CHANNELS,
                  convolutions=[dict(weight=c.weight.detach().numpy().tolist(), bias=c.bias.detach().numpy().tolist(), dilation=d)
                                for c, d in zip(net.convs, (1, 2, 4, 8))],
                  output=dict(weight=net.output.weight.detach().numpy().tolist(), bias=net.output.bias.detach().numpy().tolist()))
    numpy_pred = exporter.numpy_forecast(bundle, windows)
    pytorch_error = float(np.max(np.abs(pytorch_pred-reference)))
    numpy_error = float(np.max(np.abs(numpy_pred-reference)))
    require('Host PyTorch output agrees with 64 stored parity cases', pytorch_error <= .001)
    require('Independent NumPy export agrees with stored parity cases', numpy_error <= .001)

    report = dict(
        verification='archived development provenance and host-side functional checks',
        checked_utc=datetime.datetime.now(datetime.timezone.utc).isoformat(),
        checks=checks, passed=len(checks), failures=0,
        selected_family_from_recorded_validation=winner,
        candidates=len(candidates), session_split=[3, 1, 1],
        pytorch_vs_stored_max_error_ms=pytorch_error,
        numpy_vs_stored_max_error_ms=numpy_error,
        raw_development_data_used=False, training_performed=False,
        validation_AP_recomputed=False, thresholds_recalibrated=False,
        on_device_parity_test_performed=False,
        freeze_sha256=sha(freeze_path),
        environment={p: importlib.metadata.version(p) for p in ['numpy', 'pandas', 'scipy', 'torch', 'scikit-learn']})
    (HERE / 'verification_report.json').write_text(json.dumps(report, indent=2)+'\n', encoding='utf-8')
    print(json.dumps({k: v for k, v in report.items() if k not in ['checks', 'environment']}, indent=2))
    return report


if __name__ == '__main__':
    verify()
