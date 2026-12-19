# Forecasting and Adaptive Computation in AR

Reproducibility materials for *Forecasting and Adaptive Computation in Interactive Augmented Reality: A Matched-Motion Evaluation*.

- **Paper_Analysis.ipynb:** self-contained analysis code, results, numerical tables, and analytical figures.
- **data/:** twelve-participant logs, replay measurements, frozen model inputs, and analysis metadata.

## Run

Use Python 3.11 and install the dependencies:

```bash
pip install numpy==1.26.4 pandas==2.2.3 scipy==1.17.1 matplotlib==3.6.2 torch==2.7.1 scikit-learn==1.5.2 jupyterlab
jupyter lab Paper_Analysis.ipynb
```

Select **Restart Kernel and Run All Cells**. Keep the notebook beside the `data` folder. Generated files are saved in `outputs/`.

The analyses cover 372 original replay trials and 558 exploratory extension trials using motions from the same twelve participants. Models and thresholds remain frozen; no training is performed.

Development training recordings and Unity application source are not included.
