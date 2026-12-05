# Forecasting and Adaptive Computation in Interactive Augmented Reality

## Paper reproducibility: twelve completed participants

Start with [Paper_Analysis.ipynb](Paper_Analysis.ipynb). The executed notebook reproduces the paper's results from the included raw records, with tables, figures, model-transfer evaluation, and numerical checks.

The evaluation data contain **only P001–P012: twelve independent completed participants**, 36 live blocks, 31 eligible neutral motions, and 372 replay trials. The 180 original session files are unchanged and identified by SHA-256 in [data/raw_manifest.csv](data/raw_manifest.csv). Earlier pilots, unfinished sessions, duplicate downloads, unrelated analyses, and optional figures are not evaluation inputs.

### Run the complete analysis

Use Python 3.11 with the versions in [requirements.txt](requirements.txt):

    python -m venv .venv
    python -m pip install -r requirements.txt
    python reproduce.py

Activate the virtual environment before installing dependencies. On Windows, its interpreter can also be called directly:

    .venv\Scripts\python.exe -m pip install -r requirements.txt
    .venv\Scripts\python.exe reproduce.py

The runner executes every notebook code cell in order using CPython and saves the executed notebook, including rich tables and PNG figures. It does not require a Jupyter server. The execution method is explicitly recorded in notebook metadata and [audit/notebook_execution.json](audit/notebook_execution.json).

Alternatively, open the notebook in an existing Jupyter or VS Code Python environment with the numerical requirements installed and choose **Run All**. The cells use ordinary Python; no machine-specific paths, external study folders, online data retrieval, Unity installation, or headset are needed to reproduce the recorded-data analysis.

Full execution includes session auditing and CPU inference over all evaluation windows. Its runtime depends on the machine. The included Unity project is needed only to inspect or rebuild the apparatus.

### What the notebook reproduces

| Notebook section | Paper content |
|---|---|
| 2–3 | Cohort coverage, build/model identity, causal timing checks, replay input alignment, allocation and eligibility |
| 4 | Two planned primary comparisons, t intervals, two-test Holm adjustment, planned participant-bootstrap sensitivity |
| 5 | Replay timing, fine-mode exposure, pooled descriptive counts, shadow comparisons and inference costs |
| 6 | Live outcomes, questionnaires, all-update/held-update denominators and missing-rate handling |
| 7 | Forecast/fallback switch counts, paired source-time leads, selected-trial diagnostics and live switch causes |
| 8 | Exploratory independent-user transfer of six frozen H1/H5 forecasters |
| 9 | Exploratory runtime-filtered and P008-exclusion sensitivities described in the Methods |
| 10 | The three analytical Results figures |
| 11 | The three paper tables and Supplementary Table S1 channels/settings |
| 12 | Numerical checks against the frozen values used in the paper |

See [paper_output_map.csv](paper_output_map.csv) for exact filenames and manuscript labels.

### Figures

The notebook generates only these analytical figures, as vector PDF, editable SVG, and PNG:

- [Matched replay timing and retained detail](figs/01_matched_replay_timing_and_detail.pdf): label **fig:replay-timing**. Absolute-condition means use percentile participant-bootstrap intervals; these are distinct from paired policy-effect intervals.
- [Planned primary comparisons](figs/02_preplanned_participant_effects.pdf): label **fig:primary**. Paired mean effects use the planned t-based intervals.
- [Spike and adaptation example](figs/07_spike_and_adaptation.pdf): label **fig:spike-adaptation**. The post hoc selection rule, candidate trials, source extract, and provenance are exported.

Static manuscript illustrations are also included:

- [Architecture](figs/Overview_architecture.pdf), with editable SVG/draw.io sources under docs.
- [Unity preparation and device experiment montage](figs/Hololens_Experiment.png), faithfully rendered from [the supplied source PDF](docs/Experiment.drawio.pdf); editable embedded draw.io content is retained.

Upload the relevant PDFs/PNG to the manuscript's figs folder. The optional live per-participant plot and forecasting-ranking plot are not generated or included as paper figures.

### Models and development provenance

The participants are an independent evaluation cohort. **Do not fit or recalibrate models on these twelve people when reproducing the paper.**

[models](models/) contains the deployed TCN JSON, normalization and parity assets, plus the two frozen geometry-tree and GBDT model pairs. The model artifacts predate this cohort. Hashes, original selection rules, hyperparameters, search candidates, and development split identities are retained under [model_development](model_development/).

The original development training code is provided there as provenance, separate from the notebook. The earlier development recordings are outside this twelve-participant dataset and are not included. The notebook reproduces frozen-model inference and every reported independent-user evaluation; it does not recreate training weights from participant recordings.

The two serialized sklearn artifacts are loaded only after verification against their recorded frozen hashes. Python TCN predictions are checked against export parity cases and actual logged on-device shadow calls.

### Measurement and statistical definitions

- The independent unit is the participant, not a frame, trace, replay, or overlapping forecast window.
- Replay repetitions are averaged within trace; eligible traces are then averaged equally within participant.
- Replay fine share is source-motion-time weighted within trial.
- Terminal poses are excluded from following-interval denominators but their inference calls are retained.
- Whole-block live timing and held-object timing have separate denominators. Undefined rates are missing, not zero; zero-throughput completed blocks remain included.
- Primary inference is the planned paired t analysis with one two-test Holm family. Bootstrap intervals are the planned sensitivity.
- Additional Friedman, signed-rank, questionnaire-family, anticipation, transfer, and runtime-filtered analyses remain labelled exploratory. Nonsignificance is not equivalence.
- Per-call inference time, total inference exposure, and decision time have distinct meanings; inference is already inside decision time. Cost summaries come from recorded on-device stopwatches, not the notebook computer's inference runtime.

The immutable [analysis plan](context/frozen_protocol/analysis_plan.txt) and [cohort-selection decision record](context/cohort_selection_decisions.json) document scope and deviations. This completed-cohort bundle does not establish total enrollment or represent unfinished records as additional people.

### Files and integrity

- [data](data/): twelve-person selection manifest and immutable original records.
- [src](src/): readable analysis, statistical, inference, and figure implementations.
- [results](results/): derived trial/trace/participant data and reported analyses.
- [tables](tables/): paper tables in CSV/LaTeX and Supplementary Table S1 inputs.
- [figs](figs/): manuscript figures only.
- [reference](reference/): frozen paper comparison values, used only for validation after calculations.
- [audit](audit/): per-session audits, numerical checks, environment and execution receipt.
- [unity-project](unity-project/): frozen Unity apparatus snapshot, including its original supporting code and local package dependencies. It is not a second analysis dataset.
- [docs](docs/): measurement/data dictionary, apparatus notes, editable static illustrations and provenance.
- [paper](paper/): the agreed Results and Discussion text and figure/table snippets.

The raw-to-result pipeline does not calculate from the reference tables. Final [MANIFEST.csv](MANIFEST.csv) and [SHA256SUMS](SHA256SUMS) identify the packaged files. Re-execution updates the execution receipt, generated outputs, and manifest.

To prepare GitHub, add the **whole extracted repository** using Git or GitHub Desktop, not the notebook alone. Keep the data, model assets, source modules, and requirements alongside it. No data are automatically uploaded by any script.

