# Frozen apparatus and model development

The apparatus snapshot is unity-project/independent_user_validation_short_v1. Open that folder as a Unity project using Unity 2022.3.38f1. Packages contains the local Mixed Reality dependency archives referenced by its manifest and package lock. Original third-party package notices are retained.

The included source/build identity and resource JSONs are the ones checked against the twelve sessions. Rebuilding the application is separate from reproducing the recorded-data analysis. A new export can have a new build GUID; do not identify it as the recorded binary solely from the project name.

The recorded configuration is an ARM64 Unity development build, with no managed debugger attached and Device Portal preview recorded as closed. Native probe flags 6 identify ARM64 and NDEBUG for the native probe; they do not turn the Unity development-build flag into a release-build claim.

Fine search has 577 candidate endpoints and eight path samples; coarse search has 145 endpoints and four samples. Mandatory placement validation is retained. The frozen policy uses measured past fine work and/or the H5 forecast, with one fine-to-coarse transition per grasp.

The deployed TCN JSON is models/s06_tcn.json, also retained in the apparatus Resources directory. It has 12,194 learned parameters and occupies 253,967 serialized bytes. Its four causal width-32, kernel-three layers use dilations 1, 2, 4 and 8. The 31-frame receptive field is represented in a zero-padded 32-frame buffer. Outputs are regression estimates in milliseconds, not probabilities or calibrated uncertainty intervals.

Models were developed using three earlier training sessions, one validation session and one held-out development test. These are not members of the twelve-person evaluation cohort. Their identities, settings and selection freeze are retained under model_development. The code there is development provenance; those earlier recordings are intentionally outside this twelve-person data bundle. Reproducing the paper's evaluation uses the supplied frozen assets and never trains on participant outcomes.

The inference-only implementations are src/frozen_predictors.py and the frozen Unity runtime source. Python evaluation checks export parity and 4,321 actual logged shadow calls. Each session summary also records its own 64-case initialization parity result.

