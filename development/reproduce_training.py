"""Reproduce the original S05 development experiment, independently of the user study."""
import argparse
import csv
import hashlib
from importlib.metadata import version
import json
from pathlib import Path
import shutil
import subprocess
import sys
import tempfile

HERE = Path(__file__).resolve().parent
REFERENCE = HERE.parent / "data"
RESULTS = Path("results/s05_model_comparison")
RAW = Path("data/clearance_demand_reference/headset")


def load(path):
    return json.loads(path.read_text(encoding="utf-8-sig"))


def sha(path):
    with path.open("rb") as stream:
        return hashlib.file_digest(stream, "sha256").hexdigest()


def require(condition, message):
    if not condition:
        raise ValueError(message)


def inputs(manifest):
    """Check all identities before running any archived script."""
    plan = load(HERE / "evaluation_plan.json")
    frozen = load(REFERENCE / "model_development/selection_freeze.json")
    checks = {}
    groups = ("training_sessions", "validation_sessions", "test_sessions")
    ids = [session for group in groups for session in plan[group]]
    require([len(plan[group]) for group in groups] == [3, 1, 1] and len(set(ids)) == 5,
            "Expected five disjoint sessions split 3/1/1.")
    require(all(plan[key] == frozen[key] for key in groups), "Unexpected session assignment.")
    for item in manifest["original_files"]:
        src = HERE / item["path"]
        digest = sha(src)
        require(digest == item["sha256"], f"Archive mismatch in {src.name}")
        if item["freeze_field"]:
            require(digest == frozen[item["freeze_field"]], f"Freeze mismatch in {src.name}")
        if src.suffix == ".py":
            checks[Path("scripts") / src.name] = src
    checks[RESULTS / "evaluation_plan.json"] = HERE / "evaluation_plan.json"
    hashes = manifest["recordings_sha256"]
    for session in ids:
        for suffix in ("frames.csv", "events.csv", "geometry.jsonl", "summary.txt"):
            name = f"S05_ClearanceDemand_WSAPlayerARM_{session}_{suffix}"
            src = HERE / "recordings" / name
            require(sha(src) == hashes[name], f"Recording mismatch in {name}")
            if session in plan["test_sessions"] and suffix == "frames.csv":
                require(hashes[name] == plan["test_frame_sha256"], "Unexpected test frames.")
            checks[RAW / name] = src
    return checks


def prepare(files, parent):
    parent.mkdir(parents=True, exist_ok=True)
    workspace = Path(tempfile.mkdtemp(prefix="s05_", dir=parent))
    for relative, source in files.items():
        dest = workspace / relative
        dest.parent.mkdir(parents=True, exist_ok=True)
        shutil.copyfile(source, dest)
    return workspace


def run(workspace):
    print(f"Training workspace: {workspace}", flush=True)
    freeze = workspace / RESULTS / "selection_freeze.json"
    trainer = workspace / "scripts/train_s05_h1_h5.py"
    exporter = workspace / "scripts/export_s05_tcn_candidate.py"
    with (workspace / "run.log").open("x", encoding="utf-8") as log:
        def execute(script, *args):
            command = [sys.executable, "-B", "-u", str(script), str(workspace), *args]
            with subprocess.Popen(command, cwd=workspace, stdout=subprocess.PIPE,
                                  stderr=subprocess.STDOUT, text=True) as proc:
                for line in proc.stdout:
                    print(line, end="", flush=True)
                    print(line, end="", file=log, flush=True)
                if proc.wait():
                    raise RuntimeError(f"{script.name} failed. See {workspace / 'run.log'}")

        execute(trainer, "development")
        saved = sha(freeze)
        execute(trainer, "test")
        require(sha(freeze) == saved, "Selection changed during the held-out test.")
        execute(exporter)
        require(sha(freeze) == saved, "Selection changed during candidate export.")


def compare(workspace, files, manifest):
    """Report exact file matches separately from the numerical comparisons."""
    import numpy as np
    import torch

    for relative, src in files.items():
        require(sha(workspace / relative) == sha(src), f"Workspace input changed: {relative}")
    result = workspace / RESULTS
    original = manifest["original_results_sha256"]
    actual = {name: sha(result / name) for name in original}
    changed = [key for key, value in actual.items() if value != original[key]]
    frozen = load(REFERENCE / "model_development/selection_freeze.json")
    new = load(result / "selection_freeze.json")
    reference = load(HERE / "validation_candidates.json")
    candidates = load(result / "validation_candidates.json")
    checks = {}
    checks["candidate_grid"] = (len(candidates) == len(reference) == 8 and
                                all((a["family"], a["config"]) == (b["family"], b["config"])
                                    for a, b in zip(candidates, reference)))
    checks["candidate_scores"] = candidates == reference
    checks["family_and_configurations"] = (
        new["selected_learned_family"] == frozen["selected_learned_family"] == "tcn" and
        new["selected_configs"] == frozen["selected_configs"])
    checks["all_thresholds"] = new["alert_thresholds_ms"] == frozen["alert_thresholds_ms"]
    checks["no_test_selection_or_refit"] = (
        new["test_not_used_for_selection"] and new["no_refit_after_validation"])
    checks["training_normalisation"] = (
        load(result / "models/tcn_normalization.json") ==
        load(REFERENCE / "models/tcn_normalization.json"))

    def weights(path):
        return torch.load(path, map_location="cpu", weights_only=True)

    learned = weights(result / "models/tcn.pt")
    deployed = weights(REFERENCE / "models/tcn.pt")
    checks["tcn_tensors"] = (learned.keys() == deployed.keys() and
                             all(torch.equal(learned[k], deployed[k]) for k in learned))
    candidate = load(result / "models/tcn_s05_h1_h5_candidate.json")
    headset = load(REFERENCE / "models/s06_tcn.json")
    layers = candidate["convolutions"]
    checks["deployed_weights"] = (
        len(layers) == len(headset["layers"]) == 4 and
        all(np.array_equal(np.ravel(layer[key]), target[key])
            for layer, target in zip(layers, headset["layers"]) for key in ("weight", "bias")) and
        np.array_equal(np.ravel(candidate["output"]["weight"]), headset["outputWeight"]) and
        np.array_equal(candidate["output"]["bias"], headset["outputBias"]))
    checks["deployed_inputs_and_thresholds"] = (
        candidate["channels"] == headset["channelNames"] and
        candidate["calibrated_alert_thresholds_ms"] == headset["thresholds"] and
        all(candidate["normalization"][k] == headset[j] for k, j in
            (("x_mean", "xMean"), ("x_scale", "xScale"), ("y_mean", "yMean"), ("y_scale", "yScale"))))
    checks["deployed_candidate_source_hash"] = (
        actual["models/tcn_s05_h1_h5_candidate.json"] == headset["sourceCandidateSha"])
    parity = load(result / "candidate_export_parity.json")
    checks["host_export_parity"] = (
        parity["windows"] == 64 and parity["maximum_absolute_difference_ms"] <= 0.001)

    with (result / "test_metrics.csv").open(newline="", encoding="utf-8-sig") as source:
        test = [dict(horizon=int(r["horizon"]), origins=int(r["n"]), positives=int(r["spikes"]),
                     average_precision=float(r["average_precision"]), mae_ms=float(r["mae_ms"]))
                for r in csv.DictReader(source) if r["method"] == "tcn" and
                r["service_mode"] == "2" and r["advance_only"] == "True"]
    checks["held_out_tcn_scores"] = test == manifest["original_development_test_tcn"]
    report = {
        "scope": "Five development sessions only. Independent-user data excluded.",
        "python": sys.version.split()[0],
        "packages": {k: version(k) for k in ("numpy", "pandas", "torch", "scikit-learn", "scipy")},
        "recording_files_checked": len(manifest["recordings_sha256"]),
        "selected_family": new["selected_learned_family"],
        "validation_candidates": candidates,
        "warning_thresholds_ms": new["alert_thresholds_ms"],
        "held_out_advance_eligible_fine_tcn": test,
        "host_export_maximum_absolute_difference_ms": parity["maximum_absolute_difference_ms"],
        "checks": checks,
        "result_sha256": actual,
        "files_differing_from_archive": changed,
        "exact_reproduction": all(checks.values()) and not changed,
    }
    output = workspace / "training_comparison.json"
    output.write_text(json.dumps(report, indent=2) + "\n", encoding="utf-8")
    print(f"Selected {report['selected_family'].upper()}. "
          f"{len(original) - len(changed)}/{len(original)} files match the original byte for byte.")
    print("Comparison report:", output)
    if not report["exact_reproduction"]:
        print("Differing files:", changed)
        print("Checks that differ:", [name for name, ok in checks.items() if not ok])
        raise SystemExit(1)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    option = parser.add_mutually_exclusive_group()
    option.add_argument("--output-dir", type=Path, default=HERE / "runs",
                        help="Directory for a fresh run subfolder.")
    option.add_argument("--check-run", type=Path,
                        help="Compare a completed workspace without retraining.")
    args = parser.parse_args()
    manifest = load(HERE / "source_manifest.json")
    files = inputs(manifest)
    if args.check_run:
        workspace = args.check_run.resolve()
    else:
        workspace = prepare(files, args.output_dir.resolve())
        run(workspace)
    compare(workspace, files, manifest)


if __name__ == "__main__":
    main()
