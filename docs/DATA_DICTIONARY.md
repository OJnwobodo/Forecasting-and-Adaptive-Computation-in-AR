# Data and measurement dictionary

## Participants and files

P001–P012 identify twelve independent completed participants, as confirmed by the author. A session is a recording visit; its frames, attempts, traces, and replay repetitions are nested observations.

Each included recording stem has fifteen files:

| Suffix | Contents |
|---|---|
| _session.json | Participant/session identity, allocation, input mode, model/build/geometry hashes and runtime metadata |
| _summary.txt | Completion and practice counts, thresholds, parity diagnostics and summary fields |
| _frames.csv | Per-update timing, mode, features, model output and study/replay identifiers |
| _blocks.csv | Three completed live blocks and their opportunity-window outcomes |
| _attempts.csv | Cues, grabs, releases, timeout/cancel/success outcomes and raw/scored errors |
| _questionnaire.csv | Baseline discomfort plus eight post-block items for each live block |
| _actions.csv | UI commands and debounced contacts; these are not assumed to be accepted rotations |
| _events.csv | Protocol transitions and replay preparation/start events |
| _neutral_traces.json | Three neutral recording attempts and their recorded poses |
| _trace_status.csv | Eligibility/disposition information for neutral attempts |
| _replay_schedule.csv | Scheduled trace/policy/repetition combinations |
| _replay_runs.csv | Per-trial application summaries, independently checked against frame records |
| _L0_geometry.json / _L1_geometry.json | Authored geometry with recorded hash checks |
| _geometry.jsonl | Geometry observations retained with the original session |

Original raw files are unchanged. Derived results and annotations are saved elsewhere.

## Policies and key codes

Fixed fine executes the fine search. Reactive uses completed fine-search work above 5 ms. Predictive retains reactive fallback and adds the frozen H5 threshold (approximately 4.90 ms). Shadow runs the TCN under reactive decisions. A fine-to-coarse switch is latched until the interaction resets.

In frame records, service_mode 2 means fine and 1 means coarse. Conditions are fixed_fine, reactive, predictive_tcn, and reactive_tcn_shadow. Stages identify Setup, Practice, Neutral, Live, and Replay. cut_cause distinguishes predictive, reactive, and reactive_fallback decisions.

The authoritative serialized controller specification is context/frozen_protocol/protocol.json. Runtime thresholds and all identity checks also remain in each session's metadata/summary.

## Timing and inference

search_work_ms is elapsed time inside the optional search-job timer. Feature extraction, protected checks, and inference are outside that timer. decision_ms includes inference_ms. These are elapsed application-side measurements, not CPU utilization, GPU time, physical motion-to-photon latency, or a display deadline-miss counter.

For replay, has_next_source_pose identifies the rows with a following interval. E18 and E25 are 100 times the count strictly above the threshold divided by eligible finite positive intervals. Terminal-pose inference remains included in call counts and overhead.

Fine share uses next_source_delta_s and service_mode within an eligible trial, then the nested averaging described in the paper. A fraction of poses in fine mode is a different quantity and is not substituted.

Lead times compare source_relative_s at the first cuts of paired trace/repetition executions. Missing matched cuts remain undefined. source_relative_s is recorded motion time, not replay wall time.

## Forecasts

The 25 model_features fields are semicolon-separated in the frame CSV, in the order listed in tables/S1_input_channels.csv. Four additional channels encode previous search work, previous interval, past-work availability and history observation. Histories reset at motion/service boundaries and are zero padded.

H1 and H5 target search work exactly one and five frames ahead, not the maximum over the next five frames. The transfer evaluation uses only unadapted fixed-fine replays; the advance-available subset requires past_available and past_work_ms at most 5. All six predictors and their thresholds remain frozen.

AP is undefined for participants lacking either target class; nine contribute AP means. All twelve contribute MAE means. Pooled window prevalence and participant-mean AP have different weighting.

## Live task and questionnaires

Successful placements count scored successes among attempts initiated during the 75-second window, retaining zeros. Raw goal checks, scored checks and preview-assisted releases are separate. Missing grabs/releases do not become zero durations or zero errors.

The adapted raw workload composite is the unweighted mean of six confirmed 0–100 items: mental demand, physical demand, temporal demand, performance, effort and frustration. Performance was explained as 0 successful and 100 unsuccessful. Usefulness (1–7) and discomfort (0–10) are separate items. The author confirmed consistent explanations across the twelve completed participants.

Live all-update rates include finite positive intervals in the whole block. Held-update rates restrict this set to held objects. P002 predictive and P008 fixed-fine have no held updates: their held rates are undefined, while task outcomes and all-update timing remain included.

