"""Generate precisely the three analytical figures included in the manuscript."""
from pathlib import Path
import matplotlib
matplotlib.use('Agg')
import matplotlib.pyplot as plt
import pandas as pd
import numpy as np
from . import replay_figure, spike_figure


def primary_figure(root):
    root = Path(root)
    points = pd.read_csv(root / 'results/primary_paired_differences.csv')
    effects = pd.read_csv(root / 'results/primary_comparisons.csv').set_index('metric')
    plt.rcParams.update({'font.family': 'DejaVu Sans', 'font.size': 8.5,
                         'axes.labelsize': 8.5, 'axes.titlesize': 9,
                         'axes.spines.top': False, 'axes.spines.right': False,
                         'pdf.fonttype': 42, 'svg.fonttype': 'none'})
    fig, axes = plt.subplots(1, 2, figsize=(7.1, 3.65))
    fig.subplots_adjust(left=.16, right=.985, bottom=.19, top=.88, wspace=.55)
    for ax, metric, title, xlabel in zip(
        axes, ['A_fine_share_pp', 'B_successful_placements_per75s'],
        ['Retained fine-mode time', 'Successful placements'],
        ['Predictive minus reactive (pp)', 'Predictive minus reactive (placements)']):
        g = points.loc[points.metric.eq(metric)].sort_values('participant_code')
        s = effects.loc[metric]
        assert len(g) == 12
        ax.axvline(0, color='#8D9499', lw=.9)
        ax.scatter(g.difference, np.arange(len(g)), color='#2D6D8A', s=21, zorder=4)
        ax.errorbar(s['mean'], -1.7,
                    xerr=[[s['mean'] - s.ci_t_low], [s.ci_t_high - s['mean']]],
                    fmt='D', ms=4.5, color='#222222', capsize=3, zorder=5)
        ax.axhline(-.8, color='#DEE2E5', lw=.7)
        ax.set_yticks([-1.7] + list(range(len(g))),
                      ['Mean (95% CI)'] + g.participant_code.tolist())
        ax.set_ylim(len(g) - .4, -2.7)
        ax.set_xlabel(xlabel)
        ax.set_title(title + f"\nHolm-adjusted p = {s.holm_two_primary:.3f}", pad=8)
        ax.grid(axis='x', color='#E5E8EA', lw=.55)
    for letter, ax in zip(['a', 'b'], axes):
        ax.text(-.18, 1.08, letter, transform=ax.transAxes,
                fontsize=11, fontweight='bold', ha='left')
    for ext in ['pdf', 'svg', 'png']:
        fig.savefig(root / 'figs' / f'02_preplanned_participant_effects.{ext}',
                    dpi=300, facecolor='white')
    plt.close(fig)


def all_figures(root):
    root = Path(root)
    replay_figure.main(root)
    primary_figure(root)
    spike_figure.extract(root, root)
    facts = spike_figure.plot(root)
    assert facts['participant_code'] == 'P007' and facts['trace_id'] == 'N02'
    assert facts['repetition'] == 2
    print('Generated three paper figures: replay, primary contrasts, and the post hoc mechanism example.')
    return facts
