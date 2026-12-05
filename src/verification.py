"""Compare newly derived outputs with the frozen values used in the paper."""
from pathlib import Path
import json
import platform
import sys
import importlib.metadata
import numpy as np
import pandas as pd


def verify_results(root):
    root = Path(root)
    checks = []

    def equal(claim, actual, expected, tolerance=1e-8):
        np.testing.assert_allclose(actual, expected, atol=tolerance, rtol=1e-9,
                                   equal_nan=True, err_msg=claim)
        checks.append({'claim': claim, 'status': 'PASS'})

    primary = pd.read_csv(root / 'results/primary_comparisons.csv').set_index('metric')
    expected = pd.read_csv(root / 'reference/primary_verified.csv').set_index('metric')
    for metric in primary.index:
        for field in ['n', 'mean', 'ci_t_low', 'ci_t_high', 'bootstrap_low',
                      'bootstrap_high', 't_p', 'holm_two_primary']:
            equal(metric + ':' + field, primary.loc[metric, field], expected.loc[metric, field])
    replay = pd.read_csv(root / 'results/table_replay.csv').set_index('condition')
    for condition, fields in json.loads((root / 'reference/replay_values.json').read_text()).items():
        for field, value in fields.items():
            equal(condition + ':' + field, replay.loc[condition, field], value)
    equal('replay pooled interval denominator', replay.pooled_intervals, [14772] * 4)
    equal('replay trial counts', replay.trials, [93] * 4)
    equal('replay pooled long counts', replay.pooled_over25_count, [530, 13, 16, 5])
    scopes = pd.read_csv(root / 'results/live_timing_scopes.csv')
    expected = pd.read_csv(root / 'reference/live_timing_scopes.csv')
    keys = ['participant_code', 'condition', 'scope']
    matched = scopes.merge(expected, on=keys, suffixes=('_actual', '_expected'),
                           validate='one_to_one')
    assert len(matched) == 72
    for field in ['eligible_updates', 'over18_pct', 'over25_pct', 'p99_interval_ms', 'fps']:
        equal('live scopes:' + field, matched[field + '_actual'], matched[field + '_expected'])
    old_o = pd.read_csv(root / 'reference/secondary_omnibus.csv')
    old_c = pd.read_csv(root / 'reference/secondary_pairwise.csv')
    for tag in ['replay', 'live_all', 'live_task_questionnaire']:
        o = pd.read_csv(root / 'results' / (tag + '_omnibus.csv'))
        keys = ['population', 'metric']
        joined = o.merge(old_o, on=keys, suffixes=('_actual', '_expected'),
                         validate='one_to_one')
        assert len(joined) == len(o)
        for field in ['n', 'friedman_chi2', 'friedman_p', 'kendall_W']:
            equal(tag + ':' + field, joined[field + '_actual'], joined[field + '_expected'])
        c = pd.read_csv(root / 'results' / (tag + '_pairwise.csv'))
        joined = c.merge(old_c, on=keys + ['first', 'second'],
                         suffixes=('_actual', '_expected'), validate='one_to_one')
        assert len(joined) == len(c)
        for field in ['n', 'mean', 'bootstrap_low', 'bootstrap_high',
                      'signed_rank_p', 'holm_p_within_outcome']:
            equal(tag + ':' + field, joined[field + '_actual'], joined[field + '_expected'])
    f = pd.read_csv(root / 'results/exploratory_forecast_summary.csv')
    old = pd.read_csv(root / 'reference/exploratory_forecast_summary.csv')
    old = old.loc[old.subset.eq('advance_available')]
    f = f.merge(old, on=['method', 'horizon_frames', 'subset'],
                suffixes=('_actual', '_expected'), validate='one_to_one')
    assert len(f) == 12
    for field in ['participants', 'total_targets', 'positive_targets',
                  'mae_ms', 'mean_ap', 'participants_with_ap']:
        equal('frozen model transfer:' + field, f[field + '_actual'], f[field + '_expected'])
    effects = pd.read_csv(root / 'results/forecast_gbdt_minus_tcn_h5.csv').iloc[0]
    old = pd.read_csv(root / 'reference/exploratory_forecast_paired_effects.csv')
    old = old.loc[old.subset.eq('advance_available') & old.horizon_frames.eq(5) &
                  old['first'].eq('gbdt') & old['second'].eq('tcn') &
                  old.metric.eq('average_precision')].iloc[0]
    for a, e in [('n', 'n'), ('mean', 'mean'), ('ci_t_low', 'ci95_low'), ('ci_t_high', 'ci95_high')]:
        equal('GBDT minus TCN H5:' + a, effects[a], old[e])
    q = pd.read_csv(root / 'results/questionnaire_nine_outcome_correction.csv')
    equal('nine-outcome correction', q.holm_across_nine_outcomes.min(), .4122568260332835,
          tolerance=1e-6)
    controller = json.loads((root / 'results/controller_summary.json').read_text())
    for field, value in {'predictive_policy_cuts': 75, 'forecast_triggered_cuts': 22,
                         'fallback_cuts': 53, 'matched_forecast_trials': 19,
                         'earlier': 18, 'later': 1, 'unmatched_forecast_trials': 3,
                         'matched_fallback_trials': 52, 'same_pose_fallback_trials': 44,
                         'different_pose_fallback_trials': 8,
                         'observed_expensive_job_after_forecast_cut': 12,
                         'no_observed_expensive_job': 10, 'reference_exceeds5_in_next5': 9}.items():
        equal('controller:' + field, controller[field], value)
    equal('median forecast lead', controller['median_lead_ms'], 85.4043)
    costs = pd.read_csv(root / 'results/inference_cost.csv').set_index('condition')
    for policy, calls, total, maximum in [('predictive_tcn', 3302, 1750.7086, 3.4422),
                                           ('reactive_tcn_shadow', 4321, 2287.267, 2.6879)]:
        equal(policy + ':calls', costs.loc[policy, 'calls'], calls)
        equal(policy + ':outer inference ms', costs.loc[policy, 'outer_total_ms'], total, 1e-5)
        equal(policy + ':maximum inference ms', costs.loc[policy, 'max_call_ms'], maximum, 1e-5)
        equal(policy + ':terminal-inclusive poses', costs.loc[policy, 'all_replay_poses'], 14865)
    live = pd.read_csv(root / 'results/live_predictive_switch_causes.csv').groupby('cause').cuts.sum()
    equal('live forecast cuts', live['predictive'], 28)
    equal('live fallback cuts', live['reactive_fallback'], 37)
    actual = json.loads((root / 'audit/spike_figure_facts.json').read_text())
    expected = json.loads((root / 'reference/spike_figure_facts.json').read_text())
    for field in ['source_time_lead_ms', 'predictive_cut_forecast_h5_ms',
                  'predictive_cut_previous_fine_ms', 'fixed_fine_work_at_exact_h5_ms']:
        equal('illustration:' + field, actual[field], expected[field])
    result = pd.DataFrame(checks)
    result.to_csv(root / 'audit/paper_reproduction_checks.csv', index=False)
    environment = {'python': sys.version, 'platform': platform.platform(),
                   'bootstrap_seed': 20261125, 'bootstrap_resamples': 10000,
                   'development_training_seed': 4103,
                   'participant_data_used_for_model_fitting': False,
                   'packages': {p: importlib.metadata.version(p) for p in
                                ['numpy', 'pandas', 'scipy', 'matplotlib', 'torch', 'scikit-learn']}}
    (root / 'audit/execution_environment.json').write_text(json.dumps(environment, indent=2) + '\n')
    print(f'{len(result)} groups of paper-number checks passed.')
    return result
