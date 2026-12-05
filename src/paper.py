"""Analyses actually reported in the paper, recomputed from twelve raw sessions."""
from pathlib import Path
import json
import numpy as np
import pandas as pd
from .stats_utils import paired_values, holm, policy_tests

REPLAY = ['fixed_fine', 'reactive', 'reactive_tcn_shadow', 'predictive_tcn']
LIVE = ['fixed_fine', 'reactive', 'predictive_tcn']
QUESTIONNAIRE = ['raw_tlx_mean', 'mental_demand', 'physical_demand', 'time_pressure',
                 'performance_higher_worse', 'effort', 'frustration',
                 'usefulness_1to7', 'discomfort_0to10']


def load(root, name):
    return pd.read_csv(Path(root) / 'results' / (name + '.csv'))


def save(root, name, table):
    table.to_csv(Path(root) / 'results' / (name + '.csv'), index=False)
    return table


def primary(root):
    replay, live = load(root, 'replay_participant_condition'), load(root, 'live_participant_condition')
    rows, differences = [], []
    for table, field, metric in [
        (replay, 'fine_share_pct', 'A_fine_share_pp'),
        (live, 'successful_placements', 'B_successful_placements_per75s')]:
        p = table.pivot(index='participant_code', columns='condition', values=field).sort_index()
        d = p.predictive_tcn - p.reactive
        assert len(d) == 12 and d.notna().all()
        rows.append({'metric': metric, 'analysis_status': 'planned primary',
                     **paired_values(d), 'negative': int(d.lt(0).sum()),
                     'zero': int(d.eq(0).sum()), 'positive': int(d.gt(0).sum())})
        differences.extend({'participant_code': k, 'metric': metric, 'difference': v}
                           for k, v in d.items())
    for row, adjusted in zip(rows, holm([r['t_p'] for r in rows])):
        row['holm_two_primary'] = adjusted
    save(root, 'primary_paired_differences', pd.DataFrame(differences))
    return save(root, 'primary_comparisons', pd.DataFrame(rows))


def replay_results(root):
    p, trials = load(root, 'replay_participant_condition'), load(root, 'replay_trial_values')
    calls = load(root, 'all_call_inference_cost').query("stage == 'Replay'").copy()
    ntrials = trials.groupby(['participant_code', 'condition']).size().rename('trials')
    calls = calls.merge(ntrials, on=['participant_code', 'condition'], validate='one_to_one')
    calls['outer_inference_per_trial_ms'] = calls.outer_inference_total_ms / calls.trials
    rows, cost = [], []
    for policy in REPLAY:
        g, t, c = (x.loc[x.condition.eq(policy)] for x in [p, trials, calls])
        rows.append({'condition': policy, 'participant_n': len(g), 'trials': len(t),
                     'over18_mean_pct': g.over18_pct.mean(), 'over18_sd_pct': g.over18_pct.std(ddof=1),
                     'over25_mean_pct': g.over25_pct.mean(), 'over25_sd_pct': g.over25_pct.std(ddof=1),
                     'fine_share_mean_pct': g.fine_share_pct.mean(),
                     'inference_mean_per_trial_ms': c.outer_inference_per_trial_ms.mean(),
                     'pooled_intervals': int(t.evaluated_interval_count.sum()),
                     'pooled_over25_count': int(t.frames_over25.sum()),
                     'pooled_source_s': t.total_source_s.sum()})
        count, total = int(c.all_inference_calls.sum()), c.outer_inference_total_ms.sum()
        cost.append({'condition': policy, 'calls': count, 'outer_total_ms': total,
                     'call_weighted_mean_ms': total / count if count else np.nan,
                     'max_call_ms': c.outer_inference_max_ms.max(),
                     'all_replay_poses': int(c.held_pose_rows.sum()),
                     'amortized_per_pose_ms': total / c.held_pose_rows.sum()})
    omnibus, contrasts = policy_tests(p, ['over18_pct', 'over25_pct'], REPLAY, 'replay')
    for table in [omnibus, contrasts]:
        for r in table:
            r['analysis_status'] = 'additional exploratory tests of secondary outcomes'
    save(root, 'replay_omnibus', pd.DataFrame(omnibus))
    save(root, 'replay_pairwise', pd.DataFrame(contrasts))
    save(root, 'inference_cost', pd.DataFrame(cost))
    return save(root, 'table_replay', pd.DataFrame(rows))


def live_results(root):
    root = Path(root)
    cohort = pd.read_csv(root / 'data/cohort.csv')
    live = load(root, 'live_participant_condition')
    scopes, causes, diagnostic = [], [], []
    for person in cohort.to_dict('records'):
        f = pd.read_csv(root / 'data/raw_original' / (person['stem'] + '_frames.csv'),
                        usecols=['study_stage', 'study_live_block', 'held',
                                 'frame_interval_ms', 'condition', 'cut_this_frame', 'cut_cause'],
                        low_memory=False)
        blocks = live.loc[live.participant_code.eq(person['participant_code'])]
        for block in blocks.to_dict('records'):
            g = f.loc[f.study_stage.eq('Live') & f.study_live_block.eq(block['block_index'])]
            for scope, a in [('all', g), ('held', g.loc[g.held.eq(1)])]:
                x = pd.to_numeric(a.frame_interval_ms, errors='coerce')
                x = x.loc[np.isfinite(x) & x.gt(0)]
                scopes.append({'participant_code': person['participant_code'],
                               'condition': block['condition'], 'block_index': block['block_index'],
                               'scope': scope, 'eligible_updates': len(x),
                               'over18_pct': 100 * x.gt(18).mean() if len(x) else np.nan,
                               'over25_pct': 100 * x.gt(25).mean() if len(x) else np.nan,
                               'p99_interval_ms': x.quantile(.99) if len(x) else np.nan,
                               'fps': 1000 / x.mean() if len(x) else np.nan})
            cuts = g.loc[g.condition.eq('predictive_tcn') & g.cut_this_frame.eq(1)]
            for cause, n in cuts.cut_cause.value_counts().items():
                causes.append({'participant_code': person['participant_code'], 'cause': cause, 'cuts': n})
            x = pd.to_numeric(g.frame_interval_ms, errors='coerce')
            valid = np.isfinite(x) & x.gt(0)
            regime = x.rolling(31, center=True, min_periods=1).median().gt(25)
            keep = x.loc[valid & ~regime]
            diagnostic.append({'participant_code': person['participant_code'],
                               'condition': block['condition'], 'all_updates': int(valid.sum()),
                               'rolling31_median_above25_pct': 100 * regime.loc[valid].mean(),
                               'filtered_updates': len(keep),
                               'filtered_over25_pct': 100 * keep.gt(25).mean() if len(keep) else np.nan,
                               'analysis_status': 'exploratory runtime-filtered sensitivity'})
    scope = save(root, 'live_timing_scopes', pd.DataFrame(scopes))
    save(root, 'live_predictive_switch_causes', pd.DataFrame(causes))
    save(root, 'live_runtime_filtered_sensitivity', pd.DataFrame(diagnostic))
    for population, table, metrics, order in [
        ('live_all', scope.loc[scope.scope.eq('all')], ['over18_pct', 'over25_pct'], LIVE),
        ('live_task_questionnaire', live, ['successful_placements'] + QUESTIONNAIRE, LIVE)]:
        o, c = policy_tests(table, metrics, order, population)
        for row in o + c:
            row['analysis_status'] = 'additional exploratory comparison'
        save(root, population + '_omnibus', pd.DataFrame(o))
        save(root, population + '_pairwise', pd.DataFrame(c))
    q = load(root, 'live_task_questionnaire_omnibus')
    q = q.loc[q.metric.isin(QUESTIONNAIRE)].copy()
    q['holm_across_nine_outcomes'] = holm(q.friedman_p)
    save(root, 'questionnaire_nine_outcome_correction', q)
    descriptive = live.groupby('condition')[
        ['successful_placements', 'failed_releases', 'timeouts'] + QUESTIONNAIRE].agg(
            ['count', 'mean', 'std', 'median']).reset_index()
    descriptive.columns = ['_'.join(filter(None, c)) if isinstance(c, tuple) else c
                           for c in descriptive.columns]
    save(root, 'live_task_descriptives', descriptive)
    summary = scope.groupby(['scope', 'condition'])[
        ['over18_pct', 'over25_pct', 'p99_interval_ms']].agg(['count', 'mean', 'median']).reset_index()
    summary.columns = ['_'.join(filter(None, c)) if isinstance(c, tuple) else c
                       for c in summary.columns]
    summary.to_csv(root / 'results/live_timing_summary.csv', index=False)
    # Explicitly retain the zero-throughput participant in the primary cohort.
    p = live.pivot(index='participant_code', columns='condition', values='successful_placements')
    d = (p.predictive_tcn - p.reactive).drop(index='P008')
    save(root, 'exclude_P008_sensitivity', pd.DataFrame([{
        'metric': 'B_successful_placements_per75s',
        'analysis_status': 'exploratory; not a replacement for the twelve-person primary',
        **paired_values(d)}]))
    attempts = load(root, 'all_attempts_selected_sessions').query("stage == 'Live'")
    conditional = []
    for (code, policy), g in attempts.groupby(['participant_code', 'condition']):
        grabbed, released = g.loc[g.grab_s.notna()], g.loc[g.raw_goal_met.notna()]
        successes = g.loc[g.outcome.eq('success')]
        conditional.append({'participant_code': code, 'condition': policy,
                            'eligible_grabs': len(grabbed), 'eligible_releases': len(released),
                            'successful_placements': len(successes),
                            'median_cue_to_grab_s': (grabbed.grab_s - grabbed.cue_s).median(),
                            'median_grab_to_end_s': (grabbed.end_s - grabbed.grab_s).median(),
                            'median_raw_position_error_mm': 1000 * released.raw_position_error_m.median(),
                            'mean_successful_scored_position_error_mm': 1000 * successes.position_error_m.mean(),
                            'raw_goal_successes': int(released.raw_goal_met.eq(1).sum()),
                            'preview_assisted_releases': int(released.used_preview.eq(1).sum())})
    save(root, 'conditional_live_descriptives', pd.DataFrame(conditional))
    return scope


def controller_results(root):
    root = Path(root)
    cuts, trials = load(root, 'replay_cuts'), load(root, 'replay_trial_values')
    keys = ['participant_code', 'trace_id', 'repetition']
    predictive = cuts.loc[cuts.condition.eq('predictive_tcn')]
    pairs = predictive.merge(cuts.loc[cuts.condition.eq('reactive')], on=keys,
                             suffixes=('_predictive', '_reactive'))
    pairs['lead_ms'] = 1000 * (pairs.source_time_s_reactive - pairs.source_time_s_predictive)
    pairs['lead_poses'] = pairs.pose_index_reactive - pairs.pose_index_predictive
    save(root, 'paired_switch_alignment', pairs)
    forecast = predictive.loc[predictive.cause.eq('predictive')]
    rows, expensive, reference = [], [], []
    for person in pd.read_csv(root / 'data/cohort.csv').to_dict('records'):
        f = pd.read_csv(root / 'data/raw_original' / (person['stem'] + '_frames.csv'),
                        usecols=['study_stage', 'condition', 'study_trace', 'study_repetition',
                                 'study_pose_index', 'search_work_ms', 'service_mode',
                                 'has_next_source_pose'], low_memory=False)
        for cut in forecast.loc[forecast.participant_code.eq(person['participant_code'])].to_dict('records'):
            same = f.loc[f.study_stage.eq('Replay') & f.study_trace.eq(cut['trace_id']) &
                         f.study_repetition.eq(cut['repetition'])]
            p = same.loc[same.condition.eq('predictive_tcn')]
            first = p.loc[p.search_work_ms.gt(5), 'study_pose_index']
            expensive.append({**{k: cut[k] for k in keys}, 'cut_pose': cut['pose_index'],
                              'first_expensive_pose': first.min() if len(first) else np.nan})
            fine = same.loc[same.condition.eq('fixed_fine')]
            future = fine.loc[fine.study_pose_index.gt(cut['pose_index']) &
                              fine.study_pose_index.le(cut['pose_index'] + 5), 'search_work_ms']
            reference.append({**{k: cut[k] for k in keys},
                              'reference_exceeds5_within_next5': bool(future.gt(5).any()) if len(future) else None})
            for policy in ['reactive', 'predictive_tcn']:
                g = same.loc[same.condition.eq(policy) & same.has_next_source_pose.eq(1)]
                rows.append({**{k: cut[k] for k in keys}, 'condition': policy,
                             'jobs_above5': int(g.search_work_ms.gt(5).sum()),
                             'fine_poses': int(g.service_mode.eq(2).sum())})
    subgroup = pd.DataFrame(rows).merge(
        trials[keys + ['condition', 'frames_over18']], on=keys + ['condition'], validate='one_to_one')
    save(root, 'forecast_triggered_subgroup_trials', subgroup)
    save(root, 'forecast_triggered_subgroup_means', subgroup.groupby('condition')[
        ['jobs_above5', 'fine_poses', 'frames_over18']].mean().reset_index())
    exp = save(root, 'cuts_vs_observed_expensive_jobs', pd.DataFrame(expensive))
    ref = save(root, 'cut_reference_context', pd.DataFrame(reference))
    matched = pairs.loc[pairs.cause_predictive.eq('predictive')]
    fallback = pairs.loc[pairs.cause_predictive.eq('reactive_fallback')]
    report = {
        'predictive_policy_cuts': len(predictive), 'forecast_triggered_cuts': len(forecast),
        'fallback_cuts': int(predictive.cause.eq('reactive_fallback').sum()),
        'matched_forecast_trials': len(matched), 'earlier': int(matched.lead_ms.gt(0).sum()),
        'later': int(matched.lead_ms.lt(0).sum()), 'median_lead_ms': matched.lead_ms.median(),
        'max_lead_ms': matched.lead_ms.max(), 'unmatched_forecast_trials': len(forecast) - len(matched),
        'matched_fallback_trials': len(fallback),
        'same_pose_fallback_trials': int(fallback.lead_poses.eq(0).sum()),
        'different_pose_fallback_trials': int(fallback.lead_poses.ne(0).sum()),
        'observed_expensive_job_after_forecast_cut': int(exp.first_expensive_pose.gt(exp.cut_pose).sum()),
        'no_observed_expensive_job': int(exp.first_expensive_pose.isna().sum()),
        'reference_exceeds5_in_next5': int(ref.reference_exceeds5_within_next5.fillna(False).sum()),
        'subgroup_status': 'post hoc, trial-level descriptive counts; not independent people'}
    (root / 'results/controller_summary.json').write_text(json.dumps(report, indent=2) + '\n')
    return report


def forecast_summary(root):
    summary = load(root, 'exploratory_forecast_summary')
    metrics = load(root, 'exploratory_forecast_participant_metrics')
    g = metrics.loc[metrics.horizon_frames.eq(5)]
    p = g.pivot(index='participant_code', columns='method', values='average_precision')
    d = (p.gbdt - p.tcn).dropna()
    save(root, 'forecast_gbdt_minus_tcn_h5', pd.DataFrame([{
        'metric': 'H5 warning AP', 'analysis_status': 'exploratory frozen-model transfer',
        **paired_values(d)}]))
    return summary
