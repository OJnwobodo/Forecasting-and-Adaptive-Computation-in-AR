"""Illustrative workload/control timeline from immutable, audited replay logs.

Default: regenerate from the included trace extract. To repeat selection from
the complete evidence package, pass --source-root PATH. Selection is post hoc
for a mechanism illustration, not an estimate of cohort benefit.
"""
from __future__ import annotations

import argparse
import hashlib
import json
from pathlib import Path

import numpy as np
import pandas as pd
import matplotlib
matplotlib.use('Agg')
import matplotlib.pyplot as plt
from matplotlib.patches import Patch


PLOTTED = ['fixed_fine', 'reactive', 'predictive_tcn']
NAMES = {'fixed_fine': 'Fixed fine reference', 'reactive': 'Reactive',
         'predictive_tcn': 'Predictive'}
COLORS = {'fixed_fine': '#555555', 'reactive': '#0072B2',
          'predictive_tcn': '#009E73'}


def sha(path):
    h = hashlib.sha256()
    with Path(path).open('rb') as f:
        for b in iter(lambda: f.read(1024 * 1024), b''):
            h.update(b)
    return h.hexdigest()


def extract(root: Path, bundle: Path):
    keys = ['participant_code', 'trace_id', 'repetition']
    cuts_path = root / 'results/replay_cuts.csv'
    selected_path = root / 'results/selected_sessions.csv'
    protocol_path = root / 'context/frozen_protocol/protocol.json'
    cuts = pd.read_csv(cuts_path)
    people = pd.read_csv(selected_path).set_index('participant_code')
    protocol = json.loads(protocol_path.read_text())
    pred = cuts.loc[cuts.condition.eq('predictive_tcn') & cuts.cause.eq('predictive')]
    reactive = cuts.loc[cuts.condition.eq('reactive')]
    candidates = pred.merge(reactive, on=keys, suffixes=('_pred', '_react'))
    candidates['lead_ms'] = 1000 * (candidates.source_time_s_react - candidates.source_time_s_pred)
    lookups = {}
    needed = ['study_stage', 'condition', 'study_trace', 'study_repetition',
              'study_pose_index', 'search_work_ms']
    for participant in candidates.participant_code.unique():
        path = root / 'data/raw_original' / (people.loc[participant, 'stem'] + '_frames.csv')
        f = pd.read_csv(path, usecols=needed, low_memory=False)
        f = f.loc[f.study_stage.eq('Replay') & f.condition.eq('fixed_fine')]
        lookups[participant] = f.set_index(['study_trace', 'study_repetition', 'study_pose_index']).search_work_ms
    candidates['reference_exact_h5_ms'] = [
        float(lookups[r.participant_code].get((r.trace_id, r.repetition, r.pose_index_pred + 5), np.nan))
        for r in candidates.itertuples()]
    candidates['illustration_eligible'] = (
        candidates.lead_ms.gt(0) & candidates.reference_exact_h5_ms.gt(5))
    eligible = candidates.loc[candidates.illustration_eligible].copy()
    assert len(eligible), 'No example meets the documented illustration criteria.'
    median = float(eligible.lead_ms.median())
    eligible['distance_to_median_ms'] = (eligible.lead_ms - median).abs().round(6)
    chosen = eligible.sort_values(['distance_to_median_ms', *keys], kind='stable').iloc[0]
    participant = str(chosen.participant_code)
    stem = str(people.loc[participant, 'stem'])
    source = root / 'data/raw_original' / (stem + '_frames.csv')
    f = pd.read_csv(source, low_memory=False)
    trace = f.loc[f.study_stage.eq('Replay') & f.study_trace.eq(chosen.trace_id)
                  & f.study_repetition.eq(chosen.repetition)].copy()
    columns = ['participant_code', 'session_id', 'study_stage', 'study_trace',
               'study_repetition', 'condition', 'study_pose_index', 'source_relative_s',
               'next_source_delta_s', 'has_next_source_pose', 'service_mode',
               'search_work_ms', 'frame_interval_ms', 'tcn_valid', 'pred_h1_ms',
               'pred_h5_ms', 'model_past_available', 'model_past_work_ms',
               'cut_this_frame', 'cut_cause', 'inference_ms', 'decision_ms']
    trace = trace[columns].sort_values(['condition', 'study_pose_index'])
    data = bundle / 'results/spike_example'
    data.mkdir(parents=True, exist_ok=True)
    trace_path = data / 'selected_replay_trace.csv'
    trace.to_csv(trace_path, index=False, float_format='%.17g')
    candidates.to_csv(data / 'illustration_candidates.csv', index=False, float_format='%.17g')
    metadata = {
        'purpose': 'Post-hoc mechanism illustration; no cohort effect estimate.',
        'selection_rule': (
            'Among forecast-triggered predictive cuts with a matched reactive cut, '
            'a positive source-time lead, and >5 ms work at exactly H5 in the '
            'separately executed fixed-fine reference, choose the example nearest '
            'the median positive lead. Round distances to 6 decimals, then break '
            'ties by participant, trace, and repetition.'),
        'forecast_triggered_cuts': int(len(pred)),
        'matched_reactive_cuts': int(len(candidates)),
        'illustration_eligible': int(len(eligible)),
        'eligible_median_lead_ms': median,
        'participant_code': participant, 'trace_id': str(chosen.trace_id),
        'repetition': int(chosen.repetition),
        'layout': str(people.loc[participant, 'assigned_layout']),
        'source_relative_path': 'data/raw_original/' + source.name,
        'source_sha256': sha(source), 'cuts_sha256': sha(cuts_path),
        'selected_sessions_sha256': sha(selected_path),
        'selected_trace_sha256': sha(trace_path),
        'reactive_threshold_ms': float(protocol['reactive_threshold_ms']),
        'predictive_threshold_ms': float(protocol['predictive_h5_threshold_ms']),
        'time_axis': 'Recorded source-motion time; not replay wall time or motion-to-photon latency.',
        'reference_caveat': ('Fixed-fine work is a separately measured replay execution, '
                             'not an observed unadapted outcome of the predictive execution.'),
        'unchanged': ['raw files', 'cohort selection', 'models', 'controller thresholds',
                      'primary estimates']}
    (data / 'provenance.json').write_text(json.dumps(metadata, indent=2) + '\n')
    return metadata


def plot(bundle: Path):
    data = bundle / 'results/spike_example'
    meta = json.loads((data / 'provenance.json').read_text())
    path = data / 'selected_replay_trace.csv'
    assert sha(path) == meta['selected_trace_sha256'], 'Trace extract changed.'
    f = pd.read_csv(path)
    groups = {c: f.loc[f.condition.eq(c)].sort_values('study_pose_index') for c in f.condition.unique()}
    ref = groups['fixed_fine']
    for c, g in groups.items():
        np.testing.assert_array_equal(g.study_pose_index, ref.study_pose_index)
        np.testing.assert_allclose(g.source_relative_s, ref.source_relative_s, atol=1e-9)
        assert not (np.diff(g.service_mode.to_numpy()) > 0).any(), 'Coarse latch restored.'
        assert g.cut_this_frame.sum() <= 1
    assert ref.service_mode.eq(2).all()
    transitions = {}
    for c in ['reactive', 'predictive_tcn']:
        cut = groups[c].loc[groups[c].cut_this_frame.eq(1)]
        assert len(cut) == 1
        transitions[c] = cut.iloc[0]
        assert cut.service_mode.eq(1).all()
    pc, rc = transitions['predictive_tcn'], transitions['reactive']
    assert pc.cut_cause == 'predictive' and pc.tcn_valid == 1
    assert pc.model_past_available == 1 and pc.model_past_work_ms <= meta['reactive_threshold_ms']
    assert pc.pred_h5_ms >= meta['predictive_threshold_ms']
    assert rc.model_past_work_ms > meta['reactive_threshold_ms']
    target = ref.loc[ref.study_pose_index.eq(pc.study_pose_index + 5)].iloc[0]
    assert target.search_work_ms > 5
    lead = float(1000 * (rc.source_relative_s - pc.source_relative_s))
    assert lead > 0
    end = min(float(ref.source_relative_s.max()), float(rc.source_relative_s) + .35)
    window = (0., end)
    plt.rcParams.update({'font.family': 'DejaVu Sans', 'font.size': 8.5,
                         'axes.spines.top': False, 'axes.spines.right': False,
                         'pdf.fonttype': 42, 'svg.fonttype': 'none'})
    fig, axes = plt.subplots(3, 1, figsize=(7.1, 5.25), sharex=True,
                             gridspec_kw={'height_ratios': [1.35, 1.15, 1.]})
    fig.subplots_adjust(left=.12, right=.985, top=.95, bottom=.12, hspace=.45)
    for c in PLOTTED:
        g = groups[c]
        g = g.loc[g.source_relative_s.between(*window)]
        axes[0].plot(g.source_relative_s, g.search_work_ms, color=COLORS[c],
                     label=NAMES[c], lw=1.5, marker='o', ms=2.2)
    axes[0].axhline(5, color='#333333', lw=.9, ls='--', label='5 ms work threshold')
    axes[0].set_ylabel('Search work (ms)')
    axes[0].set_title('(a) Measured search-job duration', loc='left', fontsize=9, pad=5)
    axes[0].legend(loc='upper right', ncol=1, fontsize=7.6, frameon=True,
                   facecolor='white', edgecolor='white', framealpha=.96)
    max_work = max(g.loc[g.source_relative_s.between(*window), 'search_work_ms'].max()
                   for c, g in groups.items() if c in PLOTTED)
    axes[0].set_ylim(0, max(7, max_work * 1.33))

    g = groups['predictive_tcn']
    mask = g.tcn_valid.eq(1) & g.source_relative_s.between(*window)
    axes[1].plot(g.loc[mask, 'source_relative_s'], g.loc[mask, 'pred_h5_ms'],
                 color=COLORS['predictive_tcn'], ls='--', marker='o', ms=3, lw=1.5,
                 label='H5 forecast at issue time')
    for c in ['reactive', 'predictive_tcn']:
        g = groups[c]
        mask = g.model_past_available.eq(1) & g.source_relative_s.between(*window)
        axes[1].plot(g.loc[mask, 'source_relative_s'], g.loc[mask, 'model_past_work_ms'],
                     color=COLORS[c] if c == 'reactive' else '#777777', lw=1.1,
                     label='Past fine work: ' + ('reactive' if c == 'reactive' else 'predictive'))
    axes[1].axhline(meta['predictive_threshold_ms'], color='#333333', ls=':', lw=1,
                   label='H5 trigger: 4.90 ms')
    axes[1].scatter([pc.source_relative_s], [pc.pred_h5_ms], color=COLORS['predictive_tcn'], s=28, zorder=5)
    axes[1].annotate(f"Forecast {pc.pred_h5_ms:.2f} ms\npast fine work {pc.model_past_work_ms:.2f} ms",
                     xy=(pc.source_relative_s, pc.pred_h5_ms), xytext=(.48, .78),
                     textcoords='axes fraction', fontsize=8, va='top',
                     arrowprops={'arrowstyle': '->', 'lw': .8, 'color': COLORS['predictive_tcn']})
    axes[1].set_ylabel('Decision input (ms)')
    axes[1].set_title('(b) Inputs available before the current search', loc='left', fontsize=9, pad=5)
    axes[1].legend(loc='upper left', ncol=1, fontsize=7.3, frameon=True,
                   facecolor='white', edgecolor='white', framealpha=.96)
    axes[1].set_ylim(0, max(12, pc.pred_h5_ms * 1.28))

    fine, coarse = '#CFE0F1', '#F3D4AC'
    for y, c in zip([2, 1, 0], PLOTTED):
        cut = float(transitions[c].source_relative_s) if c in transitions else end
        axes[2].broken_barh([(0, min(cut, end))], (y, .58), facecolors=fine,
                            edgecolors='white', linewidth=.5)
        if cut < end:
            axes[2].broken_barh([(cut, end-cut)], (y, .58), facecolors=coarse,
                                edgecolors='white', linewidth=.5)
    axes[2].set_yticks([2.29, 1.29, .29], ['Fixed fine', 'Reactive', 'Predictive'])
    axes[2].set_ylim(-.15, 3.4)
    axes[2].annotate('', xy=(pc.source_relative_s, 3.02), xytext=(rc.source_relative_s, 3.02),
                     arrowprops={'arrowstyle': '<->', 'color': '#333333', 'lw': 1})
    axes[2].text((pc.source_relative_s+rc.source_relative_s)/2, 3.16,
                 f'{lead:.0f} ms earlier (source time)', ha='center', va='bottom', fontsize=8)
    axes[2].legend(handles=[Patch(facecolor=fine, label='Fine search'),
                            Patch(facecolor=coarse, label='Coarse search')],
                    loc='upper right', ncol=2, fontsize=7.8, frameon=False)
    axes[2].set_title('(c) Executed search mode', loc='left', fontsize=9, pad=5)
    axes[2].set_xlabel('Recorded source-motion time (s)')
    for ax in axes:
        ax.set_xlim(*window)
        ax.grid(axis='y', color='#E7E7E7', lw=.55, zorder=0)
        for c in ['predictive_tcn', 'reactive']:
            ax.axvline(float(transitions[c].source_relative_s), color=COLORS[c],
                       ls='--', lw=1, alpha=.8, ymax=.8 if ax is axes[2] else 1.)
    target_dir = bundle / 'figs'
    target_dir.mkdir(exist_ok=True)
    for extension in ['png', 'pdf', 'svg']:
        fig.savefig(target_dir / ('07_spike_and_adaptation.' + extension), dpi=300, facecolor='white')
    facts = {'participant_code': meta['participant_code'], 'trace_id': meta['trace_id'],
             'repetition': meta['repetition'], 'layout': meta['layout'],
             'predictive_cut_source_s': float(pc.source_relative_s),
             'reactive_cut_source_s': float(rc.source_relative_s), 'source_time_lead_ms': lead,
             'predictive_cut_forecast_h5_ms': float(pc.pred_h5_ms),
             'predictive_cut_previous_fine_ms': float(pc.model_past_work_ms),
             'fixed_fine_work_at_exact_h5_ms': float(target.search_work_ms),
             'fixed_fine_h5_source_s': float(target.source_relative_s),
             'reactive_cut_previous_fine_ms': float(rc.model_past_work_ms),
             'display_window_s': list(window), 'row_count': len(f),
             'quality_checks': 'source alignment, latching, thresholds, cut causes, exact-H5 reference, data hash: PASS'}
    (bundle / 'audit/spike_figure_facts.json').write_text(json.dumps(facts, indent=2) + '\n')
    plt.close(fig)
    return facts


if __name__ == '__main__':
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--bundle', type=Path, default=Path(__file__).resolve().parents[1])
    parser.add_argument('--source-root', type=Path)
    args = parser.parse_args()
    if args.source_root:
        extract(args.source_root, args.bundle)
    print(json.dumps(plot(args.bundle), indent=2))
