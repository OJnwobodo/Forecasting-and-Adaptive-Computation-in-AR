"""Rebuild the twelve-person cohort from immutable session logs."""
from pathlib import Path
import json
import numpy as np
import pandas as pd
CONDITIONS=['fixed_fine','reactive','reactive_tcn_shadow','predictive_tcn']
def csv(path):
    try:
        return pd.read_csv(path, low_memory=False)
    except pd.errors.EmptyDataError:
        return pd.DataFrame()

def numeric(series):
    return pd.to_numeric(series, errors='coerce')

def fraction(num, den):
    return float(num / den) if den > 0 else np.nan

def frame_metrics(f):
    interval = numeric(f.frame_interval_ms).to_numpy(float)
    valid = np.isfinite(interval) & (interval > 0)
    f = f.loc[valid]
    interval = interval[valid]
    calls = f.loc[f.tcn_valid.eq(1)]
    cut = f.loc[f.cut_this_frame.eq(1)]
    fine = f.service_mode.eq(2).to_numpy()
    result = {'frame_count': len(f), 'interval_sum_ms': float(interval.sum()), 'mean_interval_ms': float(np.mean(interval)) if len(interval) else np.nan, 'fps_from_interval': fraction(1000 * len(interval), interval.sum()), 'interval_p95_ms': float(np.quantile(interval, 0.95)) if len(interval) else np.nan, 'interval_p99_ms': float(np.quantile(interval, 0.99)) if len(interval) else np.nan, 'over18_count': int((interval > 18).sum()), 'over25_count': int((interval > 25).sum()), 'over18_pct': 100 * fraction((interval > 18).sum(), len(interval)), 'over25_pct': 100 * fraction((interval > 25).sum(), len(interval)), 'over25_time_s': float(interval[interval > 25].sum() / 1000), 'fine_frame_share_pct': 100 * fraction(fine.sum(), len(f)), 'fine_interval_time_share_pct': 100 * fraction(interval[fine].sum(), interval.sum()), 'search_work_mean_ms': float(f.search_work_ms.mean()) if len(f) else np.nan, 'search_work_p95_ms': float(f.search_work_ms.quantile(0.95)) if len(f) else np.nan, 'search_work_p99_ms': float(f.search_work_ms.quantile(0.99)) if len(f) else np.nan, 'search_over5_pct': 100 * float(f.search_work_ms.gt(5).mean()) if len(f) else np.nan, 'inference_calls': len(calls), 'inference_total_ms': float(calls.inference_ms.sum()), 'inference_mean_ms': float(calls.inference_ms.mean()) if len(calls) else np.nan, 'inference_p95_ms': float(calls.inference_ms.quantile(0.95)) if len(calls) else np.nan, 'inference_max_ms': float(calls.inference_ms.max()) if len(calls) else np.nan, 'inference_amortized_ms': fraction(calls.inference_ms.sum(), len(f)), 'decision_mean_ms': float(f.decision_ms.mean()) if len(f) else np.nan, 'feature_mean_ms': float(f.feature_work_ms.mean()) if len(f) else np.nan, 'protected_mean_ms': float(f.protected_work_ms.mean()) if len(f) else np.nan, 'route_mean_ms': float(f.route_work_ms.mean()) if len(f) else np.nan, 'logging_mean_ms': float(f.previous_logging_ms.mean()) if len(f) else np.nan, 'cuts': len(cut), 'predictive_cuts': int(cut.cut_cause.eq('predictive').sum()), 'reactive_cuts': int(cut.cut_cause.isin(['reactive', 'reactive_fallback']).sum()), 'route_visible_pct': 100 * float(f.route_visible.eq(1).mean()) if len(f) else np.nan}
    return result

def build_dataset(root):
    root = Path(root).resolve()
    raw = root / 'data/raw_original'
    out = root / 'results'
    out.mkdir(exist_ok=True)
    decisions = json.loads((root / 'audit/analysis_decisions.json').read_text())
    assert '12 completed sessions are 12 different people' in decisions['author_identity_confirmation']
    audits = csv(root / 'audit/frozen_audit_results.csv')
    reports = {r['session_id']: r for r in audits.to_dict('records')}
    metas = []
    for p in sorted(raw.glob('*_session.json')):
        m = json.loads(p.read_text(encoding='utf-8-sig'))
        if m['status'] == 'complete':
            assert reports[m['sessionId']]['audit_pass'], m['sessionId']
            metas.append((p, m))
    assert len(metas) == 12
    assert {m['participant'] for _, m in metas} == {f'P{i:03}' for i in range(1, 13)}
    assert len({m['modelSha'] for _, m in metas}) == len({m['runtimeSourceSha'] for _, m in metas}) == 1
    assert {m['allocationCell'] for _, m in metas} == set(range(1, 13))
    selected = []
    live = []
    replay = []
    replay_frames = []
    neutral = []
    attempts_all = []
    questions_all = []
    cuts = []
    stages = []
    cost_rows = []
    for p, m in sorted(metas, key=lambda pair: pair[1]['participant']):
        stem = Path(str(p).removesuffix('_session.json'))
        code = m['participant']
        session = m['sessionId']
        prefix = {'participant_code': code, 'session_id': session, 'allocation_cell': m['allocationCell'], 'assigned_layout': f"L{(m['allocationCell'] - 1) // 6}", 'input_mode': m['requiredInput']}
        selected.append({**prefix, 'selection': 'unique complete audited session', 'source_sha256': m['runtimeSourceSha'], 'model_sha256': m['modelSha'], 'stem': stem.name})

        def load(suffix):
            return csv(Path(str(stem) + suffix))
        f = load('_frames.csv')
        a = load('_attempts.csv')
        q = load('_questionnaire.csv')
        blocks = load('_blocks.csv')
        actions = load('_actions.csv')
        runs = load('_replay_runs.csv')
        assert not f.batch_frame.duplicated().any()
        for stage, g in f.groupby('study_stage'):
            stages.append({**prefix, 'stage': stage, 'rows': len(g), 'held_rows': int(g.held.eq(1).sum())})
            if stage in ['Live', 'Replay']:
                for cond, h in g.loc[g.held.eq(1)].groupby('condition'):
                    calls = h.loc[h.tcn_valid.eq(1)]
                    cost_rows.append({**prefix, 'stage': stage, 'condition': cond, 'held_pose_rows': len(h), 'all_inference_calls': len(calls), 'outer_inference_total_ms': float(calls.inference_ms.sum()), 'outer_inference_mean_ms': float(calls.inference_ms.mean()) if len(calls) else np.nan, 'outer_inference_median_ms': float(calls.inference_ms.median()) if len(calls) else np.nan, 'outer_inference_p95_ms': float(calls.inference_ms.quantile(0.95)) if len(calls) else np.nan, 'outer_inference_max_ms': float(calls.inference_ms.max()) if len(calls) else np.nan, 'inference_amortized_per_held_pose_ms': float(calls.inference_ms.sum() / len(h)), 'decision_mean_ms_includes_inference': float(h.decision_ms.mean())})
        for r in a.to_dict('records'):
            attempts_all.append({**prefix, **r})
        for r in q.to_dict('records'):
            questions_all.append({**prefix, **r})
        for b in blocks.to_dict('records'):
            index = b['block_index']
            bf = f.loc[f.study_stage.eq('Live') & f.study_live_block.eq(index) & f.held.eq(1)]
            ba = a.loc[a.stage.eq('Live') & a.live_block.eq(index)]
            released = ba.loc[ba.raw_goal_met.notna()]
            grabbed = ba.loc[ba.grab_s.notna()]
            bq = q.loc[q.block_index.eq(index)].set_index('item_index').value
            assert len(bq) == 8 and set(bq.index) == set(range(8))
            ac = actions.loc[actions.stage.eq('Live') & actions.live_block.eq(index)]
            assert b['status'] == 'complete' and b['opportunity_window_s'] == 75
            assert len(ba) == b['attempts_initiated'] and ba.outcome.eq('success').sum() == b['successful_placements']
            metrics = frame_metrics(bf)
            row = {**prefix, **b, **metrics, 'attempts': len(ba), 'releases': len(released), 'grabbed_attempts': len(grabbed), 'success_rate_pct': 100 * fraction(b['successful_placements'], len(ba)), 'raw_successes': int((released.raw_goal_met.eq(1) & ~released.outcome.isin(['timeout', 'cancel'])).sum()), 'preview_assisted_releases': int(released.used_preview.eq(1).sum()), 'median_cue_to_grab_s': float((grabbed.grab_s - grabbed.cue_s).median()), 'median_grab_to_end_s': float((grabbed.end_s - grabbed.grab_s).median()), 'median_raw_position_error_mm': float(1000 * released.raw_position_error_m.median()), 'median_raw_orientation_error_deg': float(released.raw_orientation_error_deg.median()), 'median_scored_position_error_mm': float(1000 * released.position_error_m.median()), 'raw_tlx_mean': float(bq.loc[range(6)].mean()), 'usefulness_1to7': float(bq[6]), 'discomfort_0to10': float(bq[7]), 'ui_rotation_requests': int((ac.action_id.isin([0, 1, 2]) & ac.debounced.eq(0)).sum()), 'ui_debounced_contacts': int(ac.debounced.eq(1).sum())}
            for j, name in enumerate(['mental_demand', 'physical_demand', 'time_pressure', 'performance_higher_worse', 'effort', 'frustration']):
                row[name] = float(bq[j])
            live.append(row)
        for r in runs.to_dict('records'):
            r = {**prefix, **r}
            r['fine_share_pct'] = 100 * r['fine_source_s'] / r['total_source_s']
            r['over25_pct'] = 100 * r['frames_over25'] / r['evaluated_interval_count']
            r['over18_pct'] = 100 * r['frames_over18'] / r['evaluated_interval_count']
            r['mean_interval_ms'] = r['interval_sum_ms'] / r['evaluated_interval_count']
            replay.append(r)
        rf = f.loc[f.study_stage.eq('Replay') & f.study_trace.notna()]
        for (trace, cond, rep), g in rf.groupby(['study_trace', 'condition', 'study_repetition']):
            measured = g.loc[g.has_next_source_pose.eq(1)]
            r = {**prefix, 'trace_id': trace, 'condition': cond, 'repetition': int(rep), **frame_metrics(measured)}
            replay_frames.append(r)
            for c in g.loc[g.cut_this_frame.eq(1)].to_dict('records'):
                cuts.append({**prefix, 'trace_id': trace, 'condition': cond, 'repetition': int(rep), 'pose_index': int(c['study_pose_index']), 'source_time_s': c['source_relative_s'], 'cause': c['cut_cause'], 'past_available': c['model_past_available'], 'past_work_ms': c['model_past_work_ms'], 'pred_h5_ms': c['pred_h5_ms'], 'executed_search_work_ms': c['search_work_ms'], 'following_interval_ms': c['frame_interval_ms']})
        for t in json.loads(Path(str(stem) + '_neutral_traces.json').read_text(encoding='utf-8-sig'))['traces']:
            n = len(t['poses'])
            duration = t['poses'][-1]['t'] if n else 0
            neutral.append({**prefix, 'trace_id': t['id'], 'shape': t['shape'], 'status': t['status'], 'pose_count': n, 'source_duration_s': duration, 'eligible': n >= 2 and duration > 0})
        print(code, 'processed', len(f), 'frame rows', flush=True)
    S = pd.DataFrame(selected)
    L = pd.DataFrame(live)
    R = pd.DataFrame(replay)
    N = pd.DataFrame(neutral)
    RF = pd.DataFrame(replay_frames)
    assert len(L) == 36 and len(R) == 372 and (int(N.eligible.sum()) == 31)
    assert not L.duplicated(['participant_code', 'condition']).any()
    for key, g in R.groupby(['participant_code', 'trace_id']):
        assert set(g.condition) == set(CONDITIONS) and len(g) == 12
        assert not g.duplicated(['condition', 'repetition']).any()
    trial_metrics = ['fine_share_pct', 'over25_pct', 'over18_pct', 'mean_interval_ms']
    trace = R.groupby(['participant_code', 'layout', 'trace_id', 'condition'], as_index=False)[trial_metrics].mean()
    person = trace.groupby(['participant_code', 'layout', 'condition'], as_index=False)[trial_metrics].mean()
    counts = N.groupby('participant_code').eligible.sum().rename('eligible_traces')
    person = person.merge(counts, on='participant_code')
    for name, table in [('selected_sessions', S), ('neutral_trace_coverage', N), ('live_participant_condition', L), ('replay_trial_values', R), ('replay_trial_frame_metrics', RF), ('replay_trace_values', trace), ('replay_participant_condition', person), ('all_attempts_selected_sessions', pd.DataFrame(attempts_all)), ('questionnaires_selected_sessions', pd.DataFrame(questions_all)), ('replay_cuts', pd.DataFrame(cuts)), ('stage_coverage', pd.DataFrame(stages)), ('all_call_inference_cost', pd.DataFrame(cost_rows))]:
        table.to_csv(out / (name + '.csv'), index=False)
    return {'participants': len(S), 'live_blocks': len(L), 'replay_trials': len(R), 'eligible_traces': int(N.eligible.sum())}
