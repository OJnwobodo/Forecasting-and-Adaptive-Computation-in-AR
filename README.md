# Forecasting and Adaptive Computation in AR

Reproducibility materials for *Forecasting and Adaptive Computation in Interactive Augmented Reality: A Matched-Motion Evaluation*.

## Reproduce the paper's results

[Paper_Analysis.ipynb](Paper_Analysis.ipynb) analyses twelve participants, 372 planned replay trials and 558 exploratory replay trials. It uses the frozen models in [data](data/) and regenerates five numerical tables and five analytical figures.

From the repository root, use Python 3.11 in a fresh environment.

```bash
python -m pip install numpy==1.26.4 pandas==2.2.3 scipy==1.17.1 matplotlib==3.6.2 torch==2.7.1 scikit-learn==1.5.2 ipython==8.31.0 matplotlib-inline==0.1.7 jupyterlab
python -m jupyter lab Paper_Analysis.ipynb
```

Select **Restart Kernel and Run All Cells**. Keep the notebook beside `data/`. The 39 code cells write results to `outputs/`, including verification reports in `outputs/audit/`. Section 11 estimates valid-route availability for each policy. Sections 14 and 15 check the manuscript results.

## Reproduce model development

The separate [development workflow](development/README.md) uses five earlier headset sessions to retrain and compare the forecasters. The [validation scores](development/validation_candidates.json) show why we selected the TCN. Training is optional for the evaluation notebook.

```bash
python development/reproduce_training.py
```

The Unity application, headset build, and authored illustrations are outside this release.
