"""Preserve original S05 files and declare an entire-session model split."""
from pathlib import Path
import csv,hashlib,json,shutil

HERE=Path(__file__).resolve()
ROOT=HERE.parent.parent if HERE.parent.name=='scripts' else HERE.parents[1]/'outputs/SnapBudgetReproducibility'
DOWNLOADS=Path.home()/'Downloads'
STAMPS=['20261122_235652_744','20261123_125328_393','20261123_130324_831','20261123_131323_556','20261123_131934_251']
DATA=ROOT/'data/clearance_demand_reference';RAW=DATA/'headset'
OUT=ROOT/'results/s05_model_comparison';OUT.mkdir(parents=True,exist_ok=True)

def digest(p): return hashlib.sha256(p.read_bytes()).hexdigest()

def ingest():
    for stamp in STAMPS[1:]:
        stem='S05_ClearanceDemand_WSAPlayerARM_'+stamp
        records=[]
        for suffix in ('_frames.csv','_events.csv','_geometry.jsonl','_summary.txt'):
            source=DOWNLOADS/(stem+suffix);target=RAW/source.name
            assert source.exists()
            if target.exists(): assert digest(target)==digest(source)
            else: shutil.copy2(source,target)
            records.append(dict(source_path=str(source),archive_path=target.relative_to(ROOT).as_posix(),bytes=source.stat().st_size,sha256=digest(source)))
        summary=dict(line.split('=',1) for line in (RAW/(stem+'_summary.txt')).read_text().splitlines() if '=' in line)
        assert summary['protocol']=='clearance_demand_reference_v1' and summary['status']=='complete'
        assert summary['recording_coverage_complete']=='true' and summary['native_build_flags']=='6'
        assert summary['geometry_seed']=='20261120' and summary['route_emergency_jobs']=='0'
        context=dict(session=stem,review_date='2026-11-23',source_files=records,
            device_portal_preview='closed_throughout_user_confirmed',
            evidence='User confirmed Closed throughout all four for the four S05 sessions dated 23 November.',
            role=('validation' if stamp==STAMPS[3] else 'test' if stamp==STAMPS[4] else 'training'),
            native_build='Flags 6: non-Debug ARM64 with NDEBUG; Unity Development Build separately enabled.')
        (RAW/(stem+'_context.json')).write_text(json.dumps(context,indent=2)+'\n')
    duplicates=[]
    for name in ['S05_ClearanceDemand_WSAPlayerARM_20261122_235652_744_summary (1).txt',
                 'S05_ClearanceDemand_WSAPlayerARM_20261123_131323_556_geometry (1).jsonl',
                 'S05_ClearanceDemand_WSAPlayerARM_20261123_131323_556_summary (1).txt']:
        p=DOWNLOADS/name;q=DOWNLOADS/name.replace(' (1)','')
        assert digest(p)==digest(q)
        duplicates.append(dict(original_path=str(p),duplicate_of=str(q),sha256=digest(p),counted_as_new_run=False))
    (OUT/'duplicate_downloads.json').write_text(json.dumps(duplicates,indent=2)+'\n')
    with (DATA/'manifest.csv').open('w',newline='',encoding='utf-8') as stream:
        writer=csv.DictWriter(stream,fieldnames=['path','bytes','sha256']);writer.writeheader()
        for directory in ('editor_smoke','headset'):
            for p in sorted((DATA/directory).iterdir()):
                if p.is_file(): writer.writerow(dict(path=p.relative_to(DATA).as_posix(),bytes=p.stat().st_size,sha256=digest(p)))
    plan=dict(protocol='s05_h1_h5_offline_v1',declared_date='2026-11-23',
        training_sessions=STAMPS[:3],validation_sessions=[STAMPS[3]],test_sessions=[STAMPS[4]],
        split_unit='Entire independently launched headset session. No random frame split.',
        test_access_before_freeze='Only original-file hashes and configuration/completion summaries. No frame-level predictions, errors or label distributions inspected before selection freeze.',
        history_frames=32,horizons_frames=[1,5],target='Complete uncapped optional search work at exactly frame t+H. Causal cutoff before current frame t reference job.',
        scope='All three services train models; fine service is the primary warning evaluation. Coarse and landing are secondary.',
        primary_event_ms=5.0,primary_false_alarm_budget=.01,
        advance_eligible='Last completed search <=5 ms; current job result is not available at cutoff.',
        selection='Mean H1/H5 fine-service advance-eligible average precision on validation. MAE breaks ties. No post-test retuning or refit.',
        alert_calibration='Per-method/per-horizon validation-negative 99th percentile, moved above ties, on advance-eligible fine frames. Report actual test false-positive rates.',
        methods=['persistence','ema','trend','geometry_tree','gbdt','tcn'],
        gbdt_grid=[dict(n_estimators=n,max_depth=d) for n,d in [(80,2),(160,2),(80,3),(160,3)]],
        geometry_tree_depths=[2,3],tcn_widths=[16,32],tcn_epochs=25,
        seed=4103,causal_history_padding='Zero padding plus explicit observation/past-availability masks. Histories reset at grab/service/phase/layout boundaries.',
        inference_timing='Python CPU timing is descriptive host timing, not HoloLens overhead.',
        acceptance='An offline advantage is distinct from improved frame timing or useful guidance under closed-loop adaptation.',
        test_frame_sha256=digest(RAW/('S05_ClearanceDemand_WSAPlayerARM_'+STAMPS[4]+'_frames.csv')))
    p=OUT/'evaluation_plan.json'
    if p.exists(): assert json.loads(p.read_text())==plan,'Existing split differs; preserve the frozen experiment.'
    else: p.write_text(json.dumps(plan,indent=2)+'\n')
    print('Archived four new sessions; three duplicate downloads verified. Split: 3 training / 1 validation / 1 final test.')

if __name__=='__main__': ingest()
