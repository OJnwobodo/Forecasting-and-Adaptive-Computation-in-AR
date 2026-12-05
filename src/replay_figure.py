"""Publication figure from the frozen participant-level matched replay data.

The figure uses descriptive, absolute-condition percentile bootstrap intervals.
It does not change primary t-based comparisons or their Holm correction.
"""
from pathlib import Path
import hashlib
import json

import numpy as np
import pandas as pd
import matplotlib
matplotlib.use('Agg')
import matplotlib.pyplot as plt
from matplotlib.ticker import FixedLocator

ORDER = ['fixed_fine', 'reactive', 'reactive_tcn_shadow', 'predictive_tcn']
LABELS = ['Fixed fine', 'Reactive', 'Reactive +\nTCN shadow', 'Predictive\nTCN']
COLORS = ['#63676B', '#2D6D8A', '#A27A51', '#3F665B']
SEED = 20261125


def main(bundle):
    bundle = Path(bundle)
    figure_dir = bundle / 'figs'
    result_dir = bundle / 'results'
    figure_dir.mkdir(exist_ok=True)
    result_dir.mkdir(exist_ok=True)
    source = bundle / 'results/replay_participant_condition.csv'
    values = pd.read_csv(source)
    trials = pd.read_csv(bundle / 'results/replay_trial_values.csv')
    metrics = ['over25_pct', 'fine_share_pct']
    assert values.participant_code.nunique() == 12
    assert not values.duplicated(['participant_code', 'condition']).any()
    assert set(values.condition) == set(ORDER)
    # Check the nested aggregation used in Methods, without changing its weights.
    traces = trials.groupby(['participant_code', 'trace_id', 'condition'])[metrics].mean()
    nested = traces.groupby(['participant_code', 'condition']).mean().sort_index()
    saved = values.set_index(['participant_code', 'condition'])[metrics].sort_index()
    np.testing.assert_allclose(nested, saved, atol=1e-10)
    points = values[['participant_code', 'condition'] + metrics].copy()
    points.to_csv(result_dir / 'matched_replay_figure_points.csv', index=False)
    draws = np.random.default_rng(SEED).integers(0, 12, size=(10000, 12))
    summaries = []
    pivots = {}
    for metric in metrics:
        pivot = values.pivot(index='participant_code', columns='condition',
                             values=metric).reindex(columns=ORDER).sort_index()
        assert pivot.shape == (12, 4) and pivot.notna().all().all()
        a = pivot.to_numpy()
        boots = a[draws].mean(axis=1)
        lower, upper = np.quantile(boots, [.025, .975], axis=0)
        for i, policy in enumerate(ORDER):
            summaries.append({'metric': metric, 'condition': policy,
                              'participant_n': 12, 'mean': float(a[:, i].mean()),
                              'ci95_low': float(lower[i]), 'ci95_high': float(upper[i]),
                              'interval': 'percentile participant bootstrap, absolute condition',
                              'resamples': 10000, 'seed': SEED})
        pivots[metric] = pivot
    summary = pd.DataFrame(summaries)
    summary.to_csv(result_dir / 'matched_replay_figure_summary.csv', index=False)
    expected = {
        'over25_pct': [3.169776, .104400, .121137, .023543],
        'fine_share_pct': [100., 48.1986067414, 47.707224055, 44.0424132651]}
    for metric in metrics:
        np.testing.assert_allclose(pivots[metric].mean().to_numpy(),
                                   expected[metric], atol=1e-5)
    plt.rcParams.update({
        'font.family': 'DejaVu Sans', 'font.size': 8.7,
        'axes.labelsize': 9, 'axes.titlesize': 10, 'xtick.labelsize': 8,
        'ytick.labelsize': 8, 'axes.spines.top': False,
        'axes.spines.right': False, 'axes.linewidth': .7,
        'pdf.fonttype': 42, 'ps.fonttype': 42,
        'savefig.dpi': 300, 'svg.fonttype': 'none'})
    fig, axes = plt.subplots(1, 2, figsize=(7.1, 3.05))
    fig.subplots_adjust(left=.075, right=.97, bottom=.22, top=.88, wspace=.30)

    def draw(ax, metric, positions, policies, small=False):
        pivot = pivots[metric][policies]
        for row in pivot.to_numpy():
            ax.plot(positions, row, color='#B2B9BF', lw=.65 if small else .75,
                    marker='o', ms=2.3 if small else 2.8, alpha=.68, zorder=2)
        means = summary.loc[summary.metric.eq(metric)].set_index('condition')
        for x, policy in zip(positions, policies):
            row = means.loc[policy]
            i = ORDER.index(policy)
            ax.errorbar(x, row['mean'],
                        yerr=[[row['mean'] - row.ci95_low],
                              [row.ci95_high - row['mean']]],
                        fmt='D', ms=3.6 if small else 4.7, lw=1.1,
                        capsize=2.3, color=COLORS[i], zorder=5)
        ax.set_axisbelow(True)
        ax.grid(axis='y', color='#E0E4E7', lw=.55)

    draw(axes[0], 'over25_pct', np.arange(4), ORDER)
    draw(axes[1], 'fine_share_pct', np.arange(4), ORDER)
    for ax in axes:
        ax.set_xlim(-.25, 3.35)
        ax.set_xticks(np.arange(4), LABELS)
        ax.tick_params(axis='x', pad=5, length=3)
    axes[0].set_ylim(-.12, 8.1)
    axes[0].yaxis.set_major_locator(FixedLocator([0, 2, 4, 6, 8]))
    axes[0].set_ylabel('Application intervals > 25 ms (%)')
    axes[1].set_ylim(-3, 104)
    axes[1].yaxis.set_major_locator(FixedLocator([0, 20, 40, 60, 80, 100]))
    axes[1].set_ylabel('Fine-mode motion-time share (%)')
    axes[0].set_title('Application timing', loc='left', pad=9)
    axes[1].set_title('Retained computational detail', loc='left', pad=9)
    for letter, ax in zip(['a', 'b'], axes):
        ax.text(-.16, 1.055, letter, transform=ax.transAxes,
                fontsize=11, fontweight='bold', ha='left', va='bottom')
    # This inset occupies empty plot area and preserves a zero-based linear scale.
    inset = axes[0].inset_axes([.43, .43, .53, .49])
    draw(inset, 'over25_pct', np.arange(3), ORDER[1:], small=True)
    inset.set_xlim(-.18, 2.18)
    inset.set_ylim(-.02, .80)
    inset.set_xticks([0, 1, 2], ['React.', 'Shadow', 'Pred.'])
    inset.set_yticks([0, .4, .8])
    inset.tick_params(axis='both', labelsize=6.9, length=2, pad=2)
    inset.set_title('Adaptive policies (zoom)', fontsize=7.6, pad=4)
    fig.canvas.draw()
    renderer = fig.canvas.get_renderer()
    for ax in [*axes, inset]:
        texts = [*ax.get_xticklabels(), *ax.get_yticklabels(),
                 ax.xaxis.label, ax.yaxis.label, ax.title,
                 ax._left_title, *ax.texts]
        for label in texts:
            if label.get_visible() and label.get_text():
                box = label.get_window_extent(renderer)
                assert box.x0 >= 0 and box.y0 >= 0, label.get_text()
                assert box.x1 <= fig.bbox.width and box.y1 <= fig.bbox.height, label.get_text()
    for ext in ['pdf', 'svg', 'png']:
        fig.savefig(figure_dir / f'01_matched_replay_timing_and_detail.{ext}',
                    facecolor='white')
    plt.close(fig)
    caption = (
        r'\caption{Matched-motion replay under four policies (twelve participants). '
        r'(a) Application intervals above 25~ms; the inset enlarges the adaptive policies. '
        r'(b) Fine-mode share of recorded motion time. Grey lines connect participant '
        r'estimates; diamonds and error bars show participant means and 95\% percentile '
        r'bootstrap intervals (10{,}000 participant resamples). Repetitions were averaged '
        r'within trace, then eligible traces within participant. The intervals describe '
        r'absolute policy means, not paired policy effects.}')
    (bundle / 'matched_replay_caption.tex').write_text(caption + '\n', encoding='utf-8')
    snippet = (
        '\\begin{figure*}[!t]\n\\centering\n'
        '\\includegraphics[width=0.98\\textwidth]{figs/01_matched_replay_timing_and_detail.pdf}\n'
        + caption + '\n\\label{fig:replay-timing}\n\\end{figure*}\n')
    (bundle / 'matched_replay_figure_overleaf.tex').write_text(snippet, encoding='utf-8')
    (bundle / 'matched_replay_figure_provenance.json').write_text(json.dumps({
        'source': source.relative_to(bundle).as_posix(), 'source_sha256': hashlib.sha256(source.read_bytes()).hexdigest(),
        'participant_n': 12, 'traces': 31, 'repetitions_per_policy': 3,
        'trials_per_policy': 93, 'nested_aggregation_independently_verified': True,
        'absolute_condition_intervals': 'percentile participant bootstrap',
        'resamples': 10000, 'seed': SEED,
        'primary_tests_or_outcome_definitions_changed': False,
        'fine_share_is_source_time_weighted_not_pose_count': True
    }, indent=2) + '\n', encoding='utf-8')
    print(summary[['metric', 'condition', 'mean', 'ci95_low', 'ci95_high']].to_string(index=False))
    print('Saved matched-replay vector PDF/SVG, PNG, points, intervals, and Overleaf snippet.')


if __name__ == '__main__':
    main(Path(__file__).resolve().parents[1])
