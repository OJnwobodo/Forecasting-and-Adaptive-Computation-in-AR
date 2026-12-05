"""Participant-level primary and labelled exploratory tests."""
from itertools import combinations
import numpy as np
import pandas as pd
from scipy import stats
SEED=20261125
def holm(values):
    p = np.asarray(values, float)
    result = np.full(len(p), np.nan)
    valid = np.flatnonzero(np.isfinite(p))
    order = valid[np.argsort(p[valid], kind='stable')]
    last = 0.0
    for rank, i in enumerate(order):
        last = max(last, min(1.0, (len(order) - rank) * p[i]))
        result[i] = last
    return result

def exact_signed_rank(d):
    """Two-sided paired sign enumeration of Wilcoxon ranks; zero_method=wilcox."""
    d = np.asarray(d, float)
    d = d[np.isfinite(d) & (d != 0)]
    if not len(d):
        return (0.0, 1.0, 0)
    assert len(d) <= 20, 'Enumeration intended for this small cohort.'
    ranks2 = np.rint(2 * stats.rankdata(abs(d), method='average')).astype(np.int64)
    total = int(ranks2.sum())
    observed_plus = int(ranks2[d > 0].sum())
    observed = min(observed_plus, total - observed_plus)
    subsets = np.arange(2 ** len(d), dtype=np.uint32)[:, None] >> np.arange(len(d), dtype=np.uint32) & 1
    plus = subsets @ ranks2
    p = float(np.mean(np.minimum(plus, total - plus) <= observed))
    return (observed / 2, p, len(d))

def paired_values(d):
    d = np.asarray(d, float)
    d = d[np.isfinite(d)]
    if not len(d):
        return {'n': 0, 'mean': np.nan, 'ci_t_low': np.nan, 'ci_t_high': np.nan, 'bootstrap_low': np.nan, 'bootstrap_high': np.nan, 't_p': np.nan}
    mean = float(d.mean())
    sd = float(d.std(ddof=1)) if len(d) > 1 else np.nan
    half = float(stats.t.ppf(0.975, len(d) - 1) * sd / np.sqrt(len(d))) if len(d) > 1 else np.nan
    boot = np.random.default_rng(SEED).choice(d, (10000, len(d)), replace=True).mean(axis=1)
    return {'n': len(d), 'mean': mean, 'ci_t_low': mean - half, 'ci_t_high': mean + half, 'bootstrap_low': float(np.quantile(boot, 0.025)), 'bootstrap_high': float(np.quantile(boot, 0.975)), 't_p': float(stats.ttest_1samp(d, 0).pvalue) if len(d) > 1 and sd > 0 else np.nan}

def policy_tests(table, metrics, order, population):
    omnibus, contrasts = ([], [])
    for metric in metrics:
        p = table.pivot(index='participant_code', columns='condition', values=metric).reindex(columns=order)
        complete = p.dropna()
        if len(complete):
            test = stats.friedmanchisquare(*(complete[c] for c in order))
            chi, pv = (float(test.statistic), float(test.pvalue))
        else:
            chi, pv = (np.nan, np.nan)
        omnibus.append({'population': population, 'metric': metric, 'n': len(complete), 'friedman_chi2': chi, 'friedman_p': pv, 'kendall_W': chi / (len(complete) * (len(order) - 1)) if len(complete) else np.nan})
        family = []
        for first, second in combinations(order, 2):
            d = (p[second] - p[first]).dropna()
            w, probability, nonzero = exact_signed_rank(d)
            family.append({'population': population, 'metric': metric, 'first': first, 'second': second, 'direction': 'second minus first', **paired_values(d), 'signed_rank_W': w, 'signed_rank_nonzero_n': nonzero, 'signed_rank_p': probability})
        adjusted = holm([row['signed_rank_p'] for row in family])
        for row, value in zip(family, adjusted):
            row['holm_p_within_outcome'] = value
            contrasts.append(row)
    return (omnibus, contrasts)
