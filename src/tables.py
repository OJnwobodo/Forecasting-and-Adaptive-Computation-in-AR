"""CSV and LaTeX outputs for the tables and definitions used in the paper."""
from pathlib import Path
import json
import numpy as np
import pandas as pd
from .paper import load, REPLAY, LIVE
from .frozen_predictors import CHANNELS

NAMES = {'fixed_fine': 'Fixed fine', 'reactive': 'Reactive',
         'reactive_tcn_shadow': r'\shortstack[l]{Reactive +\\TCN shadow}',
         'predictive_tcn': 'Predictive TCN'}


def write_table(path, caption, label, headings, rows, align):
    text = ('\\begin{table}[!t]\n\\centering\n\\footnotesize\n'
            '\\setlength{\\tabcolsep}{2pt}\n\\renewcommand{\\arraystretch}{1.15}\n'
            '\\caption{' + caption + '}\n\\label{' + label + '}\n'
            '\\begin{tabular}{@{}' + align + '@{}}\n\\toprule\n' +
            ' & '.join(headings) + '\\\\\n\\midrule\n' +
            ''.join(' & '.join(str(v) for v in row) + '\\\\\n' for row in rows) +
            '\\bottomrule\n\\end{tabular}\n\\end{table}\n')
    Path(path).write_text(text, encoding='utf-8')


def export_tables(root):
    root = Path(root)
    out = root / 'tables'
    out.mkdir(exist_ok=True)
    replay = load(root, 'table_replay').set_index('condition')
    rows = []
    for c in REPLAY:
        r = replay.loc[c]
        rows.append([NAMES[c], f'{r.over18_mean_pct:.2f} ({r.over18_sd_pct:.2f})',
                     f'{r.over25_mean_pct:.2f} ({r.over25_sd_pct:.2f})',
                     f'{r.fine_share_mean_pct:.2f}',
                     f'{r.inference_mean_per_trial_ms:.2f}' if r.inference_mean_per_trial_ms else '0'])
    write_table(out / 'table_replay.tex',
        'Matched-replay outcomes. Entries are participant means, with SDs in parentheses for interval rates. '
        'All policies include twelve participants and 93 trials. Fine share uses recorded source-motion time; '
        'inference per trial includes terminal-pose calls and uses participant weighting.',
        'tab:replay', ['Policy', r'\shortstack{$E_{18}$\\(\%)}',
        r'\shortstack{$E_{25}$\\(\%)}', r'\shortstack{$S_{\mathrm{fine}}$\\(\%)}',
        r'\shortstack{Inference\\per trial (ms)}'], rows, 'lrrrr')
    replay.reset_index().to_csv(out / 'table_replay.csv', index=False)
    live, scope = load(root, 'live_participant_condition'), load(root, 'live_timing_scopes')
    rows, machine = [], []
    for label, field in [('Successful placements', 'successful_placements'),
                         ('Failed releases', 'failed_releases'), ('Timeouts', 'timeouts'),
                         ('Workload (0--100)', 'raw_tlx_mean'),
                         ('Usefulness (1--7)', 'usefulness_1to7'),
                         ('Discomfort (0--10)', 'discomfort_0to10')]:
        values = [live.loc[live.condition.eq(c), field].mean() for c in LIVE]
        rows.append([label] + [f'{v:.2f}' for v in values])
        machine.append({'measure': field, 'aggregation': 'participant mean',
                        **dict(zip(LIVE, values))})
    for kind, field, operation, label in [
        ('all', 'over18_pct', 'mean', r'$E_{18}^{\mathrm{live,all}}$ (\%)'),
        ('all', 'over25_pct', 'mean', r'$E_{25}^{\mathrm{live,all}}$ (\%)'),
        ('all', 'over25_pct', 'median', r'$E_{25}^{\mathrm{live,all}}$ median (\%)'),
        ('held', 'over25_pct', 'count', r'Held-update participant $n$'),
        ('held', 'over18_pct', 'mean', r'$E_{18}^{\mathrm{live,held}}$ (\%)'),
        ('held', 'over25_pct', 'mean', r'$E_{25}^{\mathrm{live,held}}$ (\%)')]:
        values = [getattr(scope.loc[scope.scope.eq(kind) & scope.condition.eq(c), field],
                          operation)() for c in LIVE]
        rows.append([label] + [str(int(v)) if operation == 'count' else f'{v:.2f}' for v in values])
        machine.append({'measure': kind + '_' + field, 'aggregation': operation,
                        **dict(zip(LIVE, values))})
    pd.DataFrame(machine).to_csv(out / 'table_live.csv', index=False)
    write_table(out / 'table_live.tex',
        'Live outcomes. Unless marked as medians or sample counts, entries are participant means. '
        'Task, questionnaire, and all-update summaries include twelve participants per policy. '
        'Held-update rates use the eligible participant counts shown. Workload is the adapted raw '
        'NASA-TLX-style composite; usefulness and discomfort are separate custom items.',
        'tab:live', ['Measure', 'Fixed fine', 'Reactive', 'Predictive'], rows, 'lrrr')
    forecast = load(root, 'exploratory_forecast_summary')
    rows, machine = [], []
    for method, name in [('persistence', 'Persistence'), ('ema', 'EMA'), ('trend', 'Trend'),
                         ('geometry_tree', 'Geometry tree'), ('gbdt', 'GBDT'), ('tcn', 'TCN')]:
        g = forecast.loc[forecast.method.eq(method)].set_index('horizon_frames')
        values = [g.loc[1, 'mean_ap'], g.loc[5, 'mean_ap'],
                  g.loc[1, 'mae_ms'], g.loc[5, 'mae_ms']]
        rows.append([name] + [f'{v:.3f}'.removeprefix('0') for v in values])
        machine.append({'method': method, **dict(zip(
            ['h1_ap', 'h5_ap', 'h1_mae_ms', 'h5_mae_ms'], values)),
                        'ap_participant_n': int(g.loc[1, 'participants_with_ap']),
                        'mae_participant_n': int(g.loc[1, 'participants'])})
    pd.DataFrame(machine).to_csv(out / 'table_forecast.csv', index=False)
    write_table(out / 'table_forecast.tex',
        'Exploratory forecast transfer on advance-available fixed-fine replay origins. '
        'AP values are means over nine eligible participants; MAE values are means over twelve. '
        'All methods and thresholds were frozen before the user recordings.',
        'tab:forecast', ['Method', 'H1 AP', 'H5 AP',
                         r'\shortstack{H1 MAE\\(ms)}', r'\shortstack{H5 MAE\\(ms)}'], rows, 'lrrrr')
    freeze = json.loads((root / 'model_development/selection_freeze.json').read_text())
    model_path = root / 'models/s06_tcn.json'
    flat = json.loads(model_path.read_text())
    parameters = sum(len(l['weight']) + len(l['bias']) for l in flat['layers'])
    parameters += len(flat['outputWeight']) + len(flat['outputBias'])
    settings = {'TCN layers': 4, 'TCN width': 32, 'Kernel size': 3,
                'Dilations': '1, 2, 4, 8', 'History buffer': 32, 'Receptive field': 31,
                'Learned parameters': parameters, 'JSON asset bytes': model_path.stat().st_size,
                'Epochs': 25, 'Optimizer': 'Adam', 'Learning rate': .001,
                'Batch size': 256, 'Development seed': 4103,
                'GBDT estimators': 160, 'GBDT depth': 3, 'GBDT learning rate': .05,
                'GBDT minimum leaf size': 20, 'Geometry-tree depth': 3,
                'H1 target': 'work at exactly t+1', 'H5 target': 'work at exactly t+5',
                'Participant data used for fitting': False}
    pd.DataFrame([{'index': i, 'channel': c,
                   'role': 'current context' if i < 25 else 'causal history or availability'}
                  for i, c in enumerate(CHANNELS)]).to_csv(out / 'S1_input_channels.csv', index=False)
    pd.DataFrame([{'setting': k, 'value': v} for k, v in settings.items()]).to_csv(
        out / 'S1_model_settings.csv', index=False)
    specification = [{'section': 'Input', 'item': f'{i}: {c}',
                      'value': 'current context' if i < 25 else 'causal history / availability'}
                     for i, c in enumerate(CHANNELS)]
    specification += [{'section': 'Setting', 'item': k, 'value': str(v)}
                      for k, v in settings.items()]
    pd.DataFrame(specification).to_csv(out / 'S1_forecaster_specification.csv', index=False)
    def esc(s):
        return str(s).replace('_', r'\_').replace('&', r'\&').replace('%', r'\%')
    tex = (r'\begingroup\footnotesize' + '\n' +
           r'\begin{longtable}{@{}p{.12\textwidth}p{.36\textwidth}p{.42\textwidth}@{}}' + '\n' +
           r'\caption{Forecaster inputs and frozen development/deployment settings.}\label{tab:s1}\\' + '\n' +
           r'\toprule Category & Item & Definition or value\\\midrule\endfirsthead' + '\n' +
           r'\toprule Category & Item & Definition or value\\\midrule\endhead' + '\n' +
           ''.join(' & '.join(esc(row[k]) for k in ['section', 'item', 'value']) +
                   '\\\\\n' for row in specification) +
           '\\bottomrule\n\\end{longtable}\n\\endgroup\n')
    (out / 'S1_forecaster_specification.tex').write_text(tex, encoding='utf-8')
    assert parameters == 12194 and model_path.stat().st_size == 253967
    (root / 'results/model_configuration.json').write_text(json.dumps(settings, indent=2) + '\n')
    print('Exported the three paper tables and Supplementary Table S1 inputs/settings.')
    return pd.DataFrame(machine)
