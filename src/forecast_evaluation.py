"""Exploratory cross-user transfer of previously frozen predictors. Never fit.

Targets are future search-work elapsed milliseconds at t+1 and t+5 in the
unadapted fixed-fine computational replays. Frames from different grabs/trials
are never joined to construct labels. Weights/thresholds predate these people.
"""
from __future__ import annotations
import argparse
import hashlib
import importlib.util
import json
import pickle
from pathlib import Path
import sys
import numpy as np
import pandas as pd
import torch
from sklearn.metrics import average_precision_score

def sha(path):
    return hashlib.sha256(Path(path).read_bytes()).hexdigest()

def main(root):
    root = Path(root).resolve()
    out = root / 'results'
    context = root / 'model_development'
    from src import frozen_predictors as original
    torch.set_num_threads(1)
    frozen = json.loads((context / 'selection_freeze.json').read_text())
    resources = root / 'unity-project/independent_user_validation_short_v1/Assets/Resources'
    model_path = resources / 's06_tcn.json'
    flat = json.loads(model_path.read_text())
    assert sha(model_path) == '31e4fb0d3a9f767395128197acdb74d947e834fc26fedbb2b726af87c36d9d26'
    net = original.TemporalConv(32)
    with torch.no_grad():
        for conv, layer in zip(net.convs, flat['layers']):
            conv.weight.copy_(torch.tensor(layer['weight'], dtype=torch.float32).reshape(layer['output'], layer['input'], 3))
            conv.bias.copy_(torch.tensor(layer['bias'], dtype=torch.float32))
        net.output.weight.copy_(torch.tensor(flat['outputWeight'], dtype=torch.float32).reshape(2, 32))
        net.output.bias.copy_(torch.tensor(flat['outputBias'], dtype=torch.float32))
    norm = {'x_mean': flat['xMean'], 'x_scale': flat['xScale'], 'y_mean': flat['yMean'], 'y_scale': flat['yScale']}
    parity = json.loads((resources / 's06_tcn_parity.json').read_text())
    pi = np.asarray(parity['input'], np.float32).reshape(parity['count'], 32, 29)
    pe = np.asarray(parity['expected'], np.float32).reshape(parity['count'], 2)
    pp = original.tcn_predict(net, pi, norm)
    parity_error = float(np.max(np.abs(pe - pp)))
    assert parity_error < 0.001
    trusted = {}
    for name in ['gbdt', 'geometry_tree']:
        path = root / 'models' / f'{name}.pkl'
        assert sha(path) == frozen['artifacts'][f'{name}.pkl'], 'Frozen model artifact mismatch'
        with path.open('rb') as f:
            trusted[name] = pickle.load(f)
    selected = pd.read_csv(out / 'selected_sessions.csv')
    windows = []
    meta = []
    logged_windows = []
    logged_expected = []
    for s in selected.to_dict('records'):
        path = root / 'data/raw_original' / (s['stem'] + '_frames.csv')
        f = pd.read_csv(path, low_memory=False)
        fine = f.loc[f.study_stage.eq('Replay') & f.condition.eq('fixed_fine') & f.study_trace.notna()]
        for (trace, rep), g in fine.groupby(['study_trace', 'study_repetition']):
            g = g.sort_values('study_pose_index').reset_index(drop=True)
            assert g.service_mode.eq(2).all() and g.reference_job_complete.eq(1).all()
            assert g.emergency_cutoff.eq(0).all() and g.batch_frame.diff().dropna().eq(1).all()
            assert g.study_pose_index.tolist() == list(range(len(g)))
            feature = np.asarray([str(v).split(';') for v in g.model_features], np.float32)
            work = g.search_work_ms.to_numpy(np.float32)
            past = g.model_past_work_ms.to_numpy(np.float32)
            available = g.model_past_available.to_numpy(np.float32)
            assert np.allclose(past, np.r_[0, work[:-1]], atol=5e-05)
            assert np.array_equal(available, np.r_[0, np.ones(len(g) - 1)])
            values = np.column_stack([feature, past, g.model_past_interval_ms.to_numpy(np.float32), available, np.ones(len(g))]).astype(np.float32)
            for j in range(max(0, len(g) - 5)):
                w = np.zeros((32, 29), np.float32)
                recent = values[max(0, j - 31):j + 1]
                w[-len(recent):] = recent
                windows.append(w)
                meta.append({'participant_code': s['participant_code'], 'layout': s['assigned_layout'], 'trace_id': trace, 'repetition': int(rep), 'pose_index': j, 'past_work_ms': float(past[j]), 'past_available': bool(available[j]), 'y_h1_ms': float(work[j + 1]), 'y_h5_ms': float(work[j + 5]), 'h1_elapsed_ms': float((g.batch_realtime_s[j + 1] - g.batch_realtime_s[j]) * 1000), 'h5_elapsed_ms': float((g.batch_realtime_s[j + 5] - g.batch_realtime_s[j]) * 1000)})
        shadow = f.loc[f.study_stage.eq('Replay') & f.condition.eq('reactive_tcn_shadow') & f.tcn_valid.eq(1)]
        for key, g in shadow.groupby(['study_trace', 'study_repetition']):
            g = g.sort_values('study_pose_index')
            assert g.study_pose_index.tolist() == list(range(len(g)))
            feature = np.asarray([str(v).split(';') for v in g.model_features], np.float32)
            values = np.column_stack([feature, g.model_past_work_ms, g.model_past_interval_ms, g.model_past_available, np.ones(len(g))]).astype(np.float32)
            for j in range(len(g)):
                w = np.zeros((32, 29), np.float32)
                recent = values[max(0, j - 31):j + 1]
                w[-len(recent):] = recent
                logged_windows.append(w)
                logged_expected.append(g[['pred_h1_ms', 'pred_h5_ms']].iloc[j].to_numpy(float))
    x = np.stack(windows)
    m = pd.DataFrame(meta)
    y = m[['y_h1_ms', 'y_h5_ms']].to_numpy()
    predictions = original.simple_predictions(x)
    tx = original.tree_features(x)
    for name, models in trusted.items():
        assert isinstance(models, list) and len(models) == 2
        design = x[:, -1, :25] if name == 'geometry_tree' else tx
        predictions[name] = np.clip(np.column_stack([model.predict(design) for model in models]), 0, 500)
    predictions['tcn'] = original.tcn_predict(net, x, norm)
    lp = original.tcn_predict(net, np.stack(logged_windows), norm)
    replay_error = float(np.max(np.abs(lp - np.asarray(logged_expected))))
    assert replay_error < 0.001
    row_outputs = []
    for name, pred in predictions.items():
        part = m.copy()
        part['method'] = name
        part['pred_h1_ms'] = pred[:, 0]
        part['pred_h5_ms'] = pred[:, 1]
        row_outputs.append(part)
    rows = pd.concat(row_outputs, ignore_index=True)
    rows.to_csv(out / 'exploratory_frozen_forecast_predictions.csv', index=False)
    metrics = []
    for (code, method), g in rows.groupby(['participant_code', 'method']):
        for subset, mask in [('advance_available', g.past_available & g.past_work_ms.le(5))]:
            a = g.loc[mask]
            for h, col in [(1, 0), (5, 1)]:
                actual = a[f'y_h{h}_ms'].to_numpy()
                estimate = a[f'pred_h{h}_ms'].to_numpy()
                positive = actual > 5
                threshold = frozen['alert_thresholds_ms'][method][col]
                alert = estimate >= threshold
                npos = int(positive.sum())
                nneg = int((~positive).sum())
                metrics.append({'participant_code': code, 'method': method, 'horizon_frames': h, 'subset': subset, 'n': len(a), 'positive_targets': npos, 'negative_targets': nneg, 'frozen_threshold_ms': threshold, 'mae_ms': float(np.mean(np.abs(actual - estimate))) if len(a) else np.nan, 'average_precision': float(average_precision_score(positive, estimate)) if npos and nneg else np.nan})
    M = pd.DataFrame(metrics)
    M.to_csv(out / 'exploratory_forecast_participant_metrics.csv', index=False)
    aggregate = M.groupby(['method', 'horizon_frames', 'subset']).agg(participants=('participant_code', 'nunique'), total_targets=('n', 'sum'), positive_targets=('positive_targets', 'sum'), mae_ms=('mae_ms', 'mean'), mean_ap=('average_precision', 'mean'), participants_with_ap=('average_precision', 'count')).reset_index()
    aggregate.to_csv(out / 'exploratory_forecast_summary.csv', index=False)
    checks = {'model_sha256': sha(model_path), 'export_parity_cases': parity['count'], 'export_parity_max_error_ms': parity_error, 'on_device_calls_checked': len(lp), 'on_device_forecast_max_error_ms': replay_error, 'fixed_fine_common_h1_h5_windows': len(x), 'raw_future_measurement_in_inputs': False, 'model_fitting_performed': False, 'thresholds_retuned': False, 'new_people_used_for_training': False, 'status': 'exploratory_external_transfer_evaluation', 'h1_realized_ms': {str(k): float(v) for k, v in m.h1_elapsed_ms.quantile([0.05, 0.5, 0.95]).items()}, 'h5_realized_ms': {str(k): float(v) for k, v in m.h5_elapsed_ms.quantile([0.05, 0.5, 0.95]).items()}}
    (out / 'exploratory_forecast_checks.json').write_text(json.dumps(checks, indent=2) + '\n')
    print(json.dumps(checks, indent=2))
    print(aggregate.to_string(index=False))
if __name__ == '__main__':
    p = argparse.ArgumentParser()
    p.add_argument('--root', type=Path, default=Path(__file__).resolve().parents[1])
    main(p.parse_args().root)
