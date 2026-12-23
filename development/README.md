# Reproduce forecaster training

From the repository root, use Python 3.11 and run

```powershell
python -m pip install -r development/requirements.txt
python development/reproduce_training.py
```

Each run creates a new folder under `development/runs/` and prints its path. It writes the console log to `run.log`, the comparison with the original experiment to `training_comparison.json`, and the predictions, metrics, selection record and models to `results/s05_model_comparison/`. The paper's evaluation notebook continues to use the published frozen models.

## Reproduced results

The [comparison report](training_comparison.json) records an exact match for all 14 archived outputs on Windows, including checkpoints, predictions, thresholds and the TCN candidate export. The validation rule selected the width-32 TCN with a mean H1/H5 AP of 0.3921. The best GBDT configuration scored 0.3633. The TCN's H5 warning threshold was 4.901585 ms.

On the single held-out development session, TCN AP was 0.4982 at H1 and 0.5494 at H5 across 1,528 eligible fine-search origins. The paper's independent-user transfer analysis uses a separate cohort.

## Data and procedure

The 20 inputs in [recordings](recordings/) come from five headset sessions collected before the twelve-participant evaluation. Each session has a frame log, event log, geometry file and summary. The sessions remain intact across splits.

| Split | Sessions | Windows with H1 and H5 targets |
| --- | ---: | ---: |
| Training | 3 | 16,607 |
| Validation | 1 | 4,804 |
| Held-out development test | 1 | 4,894 |

1. The runner verifies the original code and recording hashes against [the manifest](source_manifest.json) and checks the session assignments against [the frozen selection record](../data/model_development/selection_freeze.json).
2. The [archived trainer](reference_code/train_s05_h1_h5.py) tries two geometry-tree depths, four GBDT configurations and two TCN widths from the [evaluation plan](evaluation_plan.json). The TCN uses training-only normalisation, 25 epochs of Adam at 0.001, batches of up to 256 and seed 4103.
3. The trainer selects between GBDT and TCN by mean H1/H5 validation average precision (AP) on advance-eligible fine-search frames. Lower mean absolute error across fine-search frames breaks ties. It calibrates a threshold for each of the six methods at each horizon using validation negatives, then saves the selection before evaluating the held-out session.
4. The [exporter](reference_code/export_s05_tcn_candidate.py) writes the TCN candidate and checks NumPy against PyTorch on 64 windows. The runner compares the learned tensors, normalisation, inputs and thresholds with the [deployed model](../data/models/s06_tcn.json). The headset's C# parity diagnostics are separate measurements.

The [development validation scores](validation_candidates.json) use a previous-work input of at most 5 ms, including zero-initialised first frames. The independent-user transfer analysis additionally requires previous-work availability.

## Verify a run

The runner compares 14 regenerated files with archived SHA-256 hashes and reports numerical checks separately. A difference produces a nonzero exit code. File formats, line endings and floating-point calculations can vary across platforms. The reference environment used Python 3.11.3 on Windows with CPU PyTorch.

To recheck a completed run, use `python development/reproduce_training.py --check-run PATH_TO_RUN` with the printed run folder. For a faster check of the archived code and frozen assets without fitting, use `python development/verify_development.py`. That command writes `verification_report.json`.

The training workflow uses the label functions from [the audit helper](reference_code/audit_s05_reference.py). Its separate collection audit requires additional project metadata and Unity source. The Unity project and headset build are outside the scope of this package.
