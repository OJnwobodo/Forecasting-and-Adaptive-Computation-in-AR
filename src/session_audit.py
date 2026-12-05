"""Audit one S08 session without treating frames or replays as participants.

Usage: python audit_s08_user_session.py --stem /path/S08_UserStudy_... --out /path/results --allow-editor
The output location is explicit. This script neither uploads nor collects data.
"""
from __future__ import annotations
import argparse
import csv
import hashlib
import json
import re
from collections import defaultdict
from pathlib import Path
from statistics import mean

MODEL_SHA='31e4fb0d3a9f767395128197acdb74d947e834fc26fedbb2b726af87c36d9d26'
CONDITIONS=('fixed_fine','reactive','reactive_tcn_shadow','predictive_tcn')


def read_csv(path):
    with path.open(newline='',encoding='utf-8-sig') as f:
        reader=csv.DictReader(f); rows=list(reader)
        if any(None in row or any(v is None for v in row.values()) for row in rows):
            raise ValueError(f'CSV width differs: {path.name}')
        return rows


def audit(stem: Path,out: Path,allow_editor=False):
    paths=sorted(p for p in stem.parent.glob(stem.name+'*') if p.is_file())
    path=lambda suffix:Path(str(stem)+suffix)
    meta=json.loads(path('_session.json').read_text(encoding='utf-8-sig'))
    assert meta['modelSha']==MODEL_SHA,'Unexpected model'
    assert meta.get('buildIdentityVersion') in ['s08_user_study_release_1','s08_user_study_short_v1'],'Not an identified participant release'
    short=meta.get('buildIdentityVersion')=='s08_user_study_short_v1'
    final_pilot=meta.get('apparatusVersion')=='s08_final_pilot_1_3'
    expected_blocks,expected_traces=(3,3) if short else (6,6)
    opportunity_seconds=75 if short else 90
    assert meta.get('targetEnrolled')==12 and re.fullmatch('[0-9a-f]{64}',meta.get('runtimeSourceSha',''))
    repository=Path(__file__).resolve().parent.parent
    if not (repository/'unity-project').exists():repository=repository/'outputs/SnapBudgetReproducibility'
    profile='independent_user_validation_short_v1' if short else 'independent_user_validation'
    identity_path=repository/f'unity-project/{profile}/Assets/Resources/s08_build_identity.json'
    if identity_path.exists():
        expected=json.loads(identity_path.read_text(encoding='utf-8-sig'))
        assert meta['runtimeSourceSha']==expected['sourceSha'] and meta['buildIdentitySha']==hashlib.sha256(identity_path.read_bytes()).hexdigest(),'Wrong runtime/config identity'
    technical=meta['mode']=='technical_qualification'
    assert 1<=meta['enrollmentSlot']<=12
    assert meta['participant']==('T' if technical else 'P')+f"{meta['enrollmentSlot']:03d}"
    if meta['nativeBuildFlags']==-1:
        assert allow_editor and technical,'Editor session is not participant evidence'
    else:
        assert meta['nativeBuildFlags']==6,'Expected native ARM64 and NDEBUG probe flags 6'
        assert not meta['debuggerAttached'],'Debugger attached'
        assert meta['portalPreview']=='closed','Preview must be explicitly recorded closed'
        receipt_path=repository/f'results/{profile}/implementation/native_build_receipt.json'
        if receipt_path.exists():
            receipt=json.loads(receipt_path.read_text())
            normalize=lambda value:value.replace('-','').lower()
            assert normalize(meta['unityBuildGuid'])==normalize(receipt['unityBuildGuid']),'A different Unity export was deployed'
    if meta['status']!='complete':
        out.mkdir(parents=True,exist_ok=True)
        with (out/'input_manifest.csv').open('w',newline='',encoding='utf-8') as f:
            w=csv.writer(f);w.writerow(['filename','bytes','sha256'])
            for source in paths:w.writerow([source.name,source.stat().st_size,hashlib.sha256(source.read_bytes()).hexdigest()])
        report={'session_id':meta['sessionId'],'participant_code':meta['participant'],
                'data_class':'editor_or_device_technical_check' if technical else 'participant_session',
                'independent_evaluation_participants':0 if technical else 1,
                'status':meta['status'],'complete_primary_pair':False,'retained_partial_session':True,
                'note':'Partial records are retained in the disposition accounting; no complete-pair effect is fabricated.'}
        (out/'audit_report.json').write_text(json.dumps(report,indent=2)+'\n',encoding='utf-8')
        return report
    frames=read_csv(path('_frames.csv')); blocks=read_csv(path('_blocks.csv'))
    attempts=read_csv(path('_attempts.csv')); questions=read_csv(path('_questionnaire.csv'))
    actions=read_csv(path('_actions.csv')) if final_pilot else []
    if final_pilot:
        assert actions,'Missing UI action audit'
        assert all(r['debounced'] in ['0','1'] and r['source'] for r in actions)
        assert all(r['technical_qualification']==('1' if technical else '0') for r in actions if r['stage']!='Setup')
        for r in attempts:
            if r['raw_goal_met']=='':continue
            assert r['raw_goal_met'] in ['0','1'] and r['scored_goal_met'] in ['0','1']
            assert not (r['raw_goal_met']=='1' and r['used_preview']=='1'),'Correct raw landing was overwritten'
            if r['outcome']=='success':assert r['scored_goal_met']=='1'
            assert float(r['raw_position_error_m'])>=0 and float(r['raw_orientation_error_deg'])>=0 and float(r['validation_ms'])>=0
        summary=path('_summary.txt').read_text()
        values=dict(line.split('=',1) for line in summary.splitlines() if '=' in line)
        assert all(int(values[f'practice_success_{letter}'])>=2 for letter in 'abc')
    runs=read_csv(path('_replay_runs.csv')); trace_status=read_csv(path('_trace_status.csv'))
    schedule=read_csv(path('_replay_schedule.csv'))
    replay_events=[r for r in read_csv(path('_events.csv')) if r['event'] in ['replay_prepared','replay_trial_start']]
    pack=json.loads(path('_neutral_traces.json').read_text(encoding='utf-8-sig'))
    traces={t['id']:t for t in pack['traces']}
    assert len(traces)==expected_traces and len(trace_status)==expected_traces,'Neutral recording coverage'
    geometry={}
    for layout in range(2):
        p=path(f'_L{layout}_geometry.json');raw=p.read_bytes()
        assert hashlib.sha256(raw).hexdigest()==meta[f'geometry{layout}Sha'],'Geometry hash mismatch'
        geometry[layout]=json.loads(raw.decode('utf-8-sig'))
    assert len(blocks)==expected_blocks
    observed_layouts={b['layout'] for b in blocks}
    assert observed_layouts==({f"L{(meta['allocationCell']-1)//6}"} if short else {'L0','L1'})
    for layout in observed_layouts:
        assert {b['condition'] for b in blocks if b['layout']==layout}=={'fixed_fine','reactive','predictive_tcn'}
    assert len(questions)==1+8*expected_blocks and sum(q['block_index']=='0' for q in questions)==1
    for index in range(1,expected_blocks+1):
        group=[q for q in questions if q['block_index']==str(index)]
        assert len(group)==8 and {int(q['item_index']) for q in group}==set(range(8))
    eligible=[t for t in traces.values() if len(t['poses'])>=2 and t['poses'][-1]['t']>0]
    assert len(runs)==len(schedule)==len(eligible)*12
    assert all(r['status']=='complete' for r in runs),'Incomplete replay trial'
    assert len(replay_events)==2*len(runs),'Missing replay preparation/start events'
    minimum_settle=.049 if meta['nativeBuildFlags']==-1 else .249
    for prepared,started in zip(replay_events[::2],replay_events[1::2]):
        assert prepared['event']=='replay_prepared' and started['event']=='replay_trial_start'
        assert float(started['realtime_s'])-float(prepared['realtime_s'])>=minimum_settle,'Setup contaminated replay timing'
    replay_groups=defaultdict(list)
    for row in frames:
        assert int(row['physics_queries'])==int(row['feature_queries'])+int(row['protected_queries'])+int(row['search_queries'])
        assert row['technical_qualification']==('1' if technical else '0')
        if row['tcn_valid']=='1':
            assert row['condition'] not in ['fixed_fine','reactive']
            assert int(row['feature_cutoff_ticks'])<=int(row['inference_started_ticks'])<=int(row['inference_ended_ticks'])<=int(row['job_started_ticks'])
            assert row['service_mode']!='1' or row['cut_this_frame']=='1','Forecast from censored coarse history'
        if row['study_stage']=='Neutral':
            assert row['route_visible']=='0'
        if row['study_stage']=='Replay' and row['study_trace']:
            key=(row['study_trace'],row['condition'],int(row['study_repetition']))
            if row['study_pose_index']=='0':assert row['geometry_transition']=='0'
            replay_groups[key].append(row)
            trace=traces[row['study_trace']]; pose=trace['poses'][int(row['study_pose_index'])]
            features=[float(v) for v in row['model_features'].split(';')]
            assert len(features)==25
            expected=[pose['position']['x'],pose['position']['y'],pose['position']['z']]
            assert all(abs(a-b)<2e-5 for a,b in zip(features[6:9],expected)),'Pose changed across replay'
            assert abs(features[10]-pose['velocity']['x'])<2e-5 and abs(features[11]-pose['velocity']['z'])<2e-5
            assert abs(features[15]-pose['headSpeed'])<2e-5 and abs(features[16]-pose['headAngular'])<2e-5
            assert features[18]==len(geometry[trace['layout']]['triangles'])/3
            assert features[19]==len(geometry[trace['layout']]['obstacles'])
    for r in runs:
        key=(r['trace_id'],r['condition'],int(r['repetition']))
        group=replay_groups[key];count=int(r['pose_count'])
        assert [int(row['study_pose_index']) for row in group]==list(range(count)),key
        measured=[row for row in group if row['has_next_source_pose']=='1']
        assert len(measured)==count-1==int(r['evaluated_interval_count'])
        assert int(r['frames_over25'])==sum(float(row['frame_interval_ms'])>25 for row in measured)
        assert int(r['frames_over18'])==sum(float(row['frame_interval_ms'])>18 for row in measured)
        fine=sum(float(row['next_source_delta_s']) for row in measured if row['service_mode']=='2')
        total=sum(float(row['next_source_delta_s']) for row in measured)
        assert abs(fine-float(r['fine_source_s']))<2e-5 and abs(total-float(r['total_source_s']))<2e-5
    assert len(replay_groups)==len(runs)
    for block in blocks:
        a=[row for row in attempts if row['stage']=='Live' and row['live_block']==block['block_index']]
        assert len(a)==int(block['attempts_initiated'])
        assert sum(row['outcome']=='success' for row in a)==int(block['successful_placements'])
        if not technical:
            assert float(block['opportunity_window_s'])==opportunity_seconds
            assert all(float(row['cue_s'])-min(float(x['cue_s']) for x in a)<opportunity_seconds+.05 for row in a) if a else True
        assert all(float(row['duration_s'])<=15.0001 for row in a)
    out.mkdir(parents=True,exist_ok=True)
    with (out/'input_manifest.csv').open('w',newline='',encoding='utf-8') as f:
        writer=csv.writer(f);writer.writerow(['filename','bytes','sha256'])
        for p in paths:writer.writerow([p.name,p.stat().st_size,hashlib.sha256(p.read_bytes()).hexdigest()])
    rows=[]
    for r in runs:
        rows.append({'participant_code':meta['participant'],'trace_id':r['trace_id'],'layout':r['layout'],'condition':r['condition'],
                     'repetition':int(r['repetition']),
                     'fine_share_pct':100*float(r['fine_source_s'])/float(r['total_source_s']),
                     'over25_pct':100*int(r['frames_over25'])/int(r['evaluated_interval_count'])})
    with (out/'replay_trial_metrics.csv').open('w',newline='',encoding='utf-8') as f:
        writer=csv.DictWriter(f,fieldnames=list(rows[0]));writer.writeheader();writer.writerows(rows)
    report={'session_id':meta['sessionId'],'participant_code':meta['participant'],
            'data_class':'editor_or_device_technical_check' if technical else 'participant_session',
            'independent_evaluation_participants':0 if technical else 1,
            'status':meta['status'],'block_count':len(blocks),'neutral_trace_count':len(traces),
            'study_profile':'short_one_layout' if short else 'long_two_layouts','opportunity_window_s':opportunity_seconds,
            'eligible_neutral_traces':len(eligible),'replay_trials':len(runs),'frame_rows':len(frames),
            'questionnaire_rows':len(questions),'attempt_rows':len(attempts),
            'ui_action_rows':len(actions),'raw_vs_assisted_checked':final_pilot,
            'model_sha256':MODEL_SHA,'causal_timing_checked':True,'pose_context_parity_checked':True,
            'runtime_source_sha256':meta['runtimeSourceSha'],'build_identity_checked':True,
            'replay_endpoints_checked':True,'replay_setup_settling_checked':True,'query_accounting_checked':True,
            'note':'Qualification observations are excluded from participant effects. This audit does not estimate population benefits.'}
    (out/'audit_report.json').write_text(json.dumps(report,indent=2)+'\n',encoding='utf-8')
    return report


def main():
    p=argparse.ArgumentParser();p.add_argument('--stem',required=True,type=Path);p.add_argument('--out',required=True,type=Path);p.add_argument('--allow-editor',action='store_true')
    args=p.parse_args();print(json.dumps(audit(args.stem,args.out,args.allow_editor),indent=2))


if __name__=='__main__':main()
