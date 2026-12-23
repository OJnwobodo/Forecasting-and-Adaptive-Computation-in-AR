# Forecaster Training and Model Selection

This directory contains the development recordings, training scripts and model-selection results for *Forecasting and Adaptive Computation in Interactive Augmented Reality: A Matched-Motion Evaluation*.

## Reproduce training

Use Python 3.11 and run the following commands from the repository root.

```powershell
python -m pip install -r development/requirements.txt
python development/reproduce_training.py
```

Training outputs are saved under `development/runs/`. Each run automatically verifies the generated models, predictions and performance metrics against the archived reference results.

## Development dataset

Five HoloLens 2 recording sessions were used for model development, independently of the twelve-participant evaluation.

| Dataset split | Sessions | Prediction windows |
|---|---:|---:|
| Training | 3 | 16,607 |
| Validation | 1 | 4,804 |
| Testing | 1 | 4,894 |
| **Total** | **5** | **26,305** |

## Model selection

Six forecasting methods were evaluated at one-frame (H1) and five-frame (H5) horizons. Model selection between gradient-boosted decision trees (GBDT) and temporal convolutional networks (TCN) used mean H1/H5 validation average precision (AP).

| Model | Validation AP |
|---|---:|
| GBDT | 0.3633 |
| **TCN** | **0.3921** |

The width-32 TCN was selected for deployment with an H5 warning threshold of 4.901585 ms.

The [evaluation plan](evaluation_plan.json), [validation results](validation_candidates.json) and [training verification report](training_comparison.json) document the development procedure and reproduced results.

The independent-user evaluation is available in [Paper_Analysis.ipynb](../Paper_Analysis.ipynb).
