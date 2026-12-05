"""Audit uncapped reference jobs and prepare causal H1/H5 labels. No model is fitted."""
from pathlib import Path
import csv,hashlib,json
import numpy as np
import pandas as pd

# Physical/current settings and measurements available before this job only.
FEATURES=['service_mode','route_samples','route_possible_candidates','object_size_x','object_size_y','object_size_z',
    'local_pose_x','local_pose_y','local_pose_z','yaw_deg','local_velocity_x','local_velocity_z',
    'local_predicted_x','local_predicted_z','block_speed_mps','head_speed_mps','head_angular_dps',
    'nearby_blockers','geometry_triangles','active_obstacles','nearest_obstacle_m','ahead_obstacle_m',
    'ahead_obstacles','current_projection_valid','since_grab_s']
EXCLUDED=['phase','elapsed_phase_s','batch_realtime_s','batch_frame','reference_job_id','search_work_ms',
    'route_work_ms','executed_candidates','scan_cursor','route_feasible','route_visible','preview_input_age_ms',
    'job_ended_ticks','frame_interval_ms']

def prepare_labels(frame):
    """Retain every row. Labels are NaN when a horizon crosses a grab/service/geometry boundary."""
    frame=frame.sort_values(['session_id','batch_frame']).copy()
    assert not frame.duplicated(['session_id','batch_frame']).any()
    groups=['session_id','phase','held_block','grab','service_mode']
    for lag in (1,3,5):
        value=frame.search_work_ms.where(frame.reference_job_complete==1)
        frame[f'search_ms_lag{lag}']=value.groupby([frame[c] for c in groups],dropna=False).shift(lag)
    for horizon in (1,5):
        future=frame.groupby('session_id',sort=False).shift(-horizon)
        valid=(frame.held==1)&(frame.reference_job_complete==1)&(future.held==1)&(future.reference_job_complete==1)
        valid &= future.batch_frame.eq(frame.batch_frame+horizon)
        for col in ('phase','held_block','grab','service_mode','layout'):
            valid &= future[col].eq(frame[col])
        valid &= frame.emergency_cutoff.eq(0)&future.emergency_cutoff.eq(0)
        frame[f'label_valid_h{horizon}']=valid
        frame[f'target_search_ms_h{horizon}']=future.search_work_ms.where(valid)
        frame[f'target_frame_interval_ms_h{horizon}']=future.frame_interval_ms.where(valid)
        frame[f'target_over5ms_h{horizon}']=(future.search_work_ms>5).astype(float).where(valid)
        frame[f'horizon_elapsed_ms_h{horizon}']=((future.batch_realtime_s-frame.batch_realtime_s)*1000).where(valid)
    # This flag is deliberately separate from label validity: editor/practice/debug/censored rows remain inspectable.
    flags=frame.native_build_flags
    native_ok=flags.ge(0)&((flags.astype('int64')&1)==0)&((flags.astype('int64')&4)!=0)
    frame['device_reference_eligible']=frame.editor_smoke.eq(0)&frame.practice.eq(0)&frame.held.eq(1)&native_ok&frame.reference_job_complete.eq(1)&frame.emergency_cutoff.eq(0)
    return frame

def check_label_alignment():
    # Independent fixed sequence: H1 and H5 must point forward, and cannot cross a grab boundary.
    n=14
    toy=pd.DataFrame(dict(session_id=['test']*n,batch_frame=np.arange(n),phase=[0]*n,layout=[0]*n,
        held_block=['A']*n,grab=[1]*7+[2]*7,service_mode=[2]*n,held=[1]*n,
        reference_job_complete=[1]*n,emergency_cutoff=[0]*n,search_work_ms=np.arange(n,dtype=float),
        frame_interval_ms=[16.67]*n,batch_realtime_s=np.arange(n)/60,editor_smoke=[0]*n,practice=[0]*n,native_build_flags=[6]*n))
    output=prepare_labels(toy)
    assert output.loc[0,'target_search_ms_h1']==1 and output.loc[0,'target_search_ms_h5']==5
    assert not output.loc[3,'label_valid_h5'] and not output.loc[6,'label_valid_h1']
    assert output.loc[7,'target_search_ms_h5']==12 and np.isnan(output.loc[0,'search_ms_lag1'])

def audit(root):
    root=Path(root);data=root/'data/clearance_demand_reference'
    source=root/'unity-source/clearance_demand_reference'
    for row in csv.DictReader((source/'manifest.csv').open(encoding='utf-8')):
        assert hashlib.sha256((source/row['path']).read_bytes()).hexdigest()==row['sha256'],row['path']
    for row in csv.DictReader((data/'manifest.csv').open(encoding='utf-8')):
        assert hashlib.sha256((data/row['path']).read_bytes()).hexdigest()==row['sha256'],row['path']
    output=root/'results/clearance_demand_reference';output.mkdir(parents=True,exist_ok=True)
    records=[];phases=[]
    for path in sorted(data.rglob('*_summary.txt')):
        summary=dict(line.split('=',1) for line in path.read_text().splitlines() if '=' in line)
        assert summary['protocol']=='clearance_demand_reference_v1'
        stem=path.name.removesuffix('_summary.txt')
        f=pd.read_csv(path.with_name(stem+'_frames.csv'))
        events=pd.read_csv(path.with_name(stem+'_events.csv'),keep_default_na=False)
        held=f[f.held==1]
        assert len(f)==int(summary['frames'])
        assert (held.feature_cutoff_ticks<=held.job_started_ticks).all()
        assert (held.feature_started_ticks<=held.feature_cutoff_ticks).all()
        assert (held.job_started_ticks<=held.job_ended_ticks).all()
        assert held.reference_job_id.is_unique
        assert (f.physics_queries==f.feature_queries+f.protected_queries+f.search_queries).all()
        assert (f.executed_candidates==f.landing_executed_candidates+f.route_executed_candidates).all()
        assert (f.executed_candidates<=f.requested_candidates).all()
        assert (f[f.held==0].executed_candidates==0).all()
        measured=(held.job_ended_ticks-held.job_started_ticks)*1000/int(summary['stopwatch_frequency_hz'])
        assert np.max(np.abs(measured-held.search_work_ms))<.00002
        assert not ((held.emergency_cutoff==1)&(held.reference_job_complete==1)).any()
        assert not ((held.route_visible==1)&((held.route_feasible==0)|(held.emergency_cutoff==1))).any()
        recorded=f[f.practice==0]
        for part,g in recorded.groupby('phase'):
            active=g[g.held==1]
            releases=events[(events.phase==part)&(events.practice==0)&events.event.isin(['placed','miss'])]
            covered=(active.frame_interval_ms.sum()/1000+1e-5>=float(summary['minimum_held_seconds']) and
                len(releases)>=3 and set(releases.block)=={'A','B','C'} and (active.executed_candidates>0).any())
            phases.append(dict(session=stem,editor_smoke=int(summary['editor_smoke']),phase=int(part),
                service=active.service_name.iloc[0],layout=int(active.layout.iloc[0]),frames=len(g),held_frames=len(active),
                held_seconds=float(active.frame_interval_ms.sum()/1000),attempts=len(releases),coverage_complete=bool(covered),
                fps=float(1000/g.frame_interval_ms.mean()),search_p50_ms=float(active.search_work_ms.median()),
                search_p95_ms=float(active.search_work_ms.quantile(.95)),search_max_ms=float(active.search_work_ms.max()),
                route_feasible_jobs=int(active.route_feasible.sum()),emergency_jobs=int(active.emergency_cutoff.sum())))
        assert not events.event.eq('grab_cancelled_boundary').any()
        assert len(path.with_name(stem+'_geometry.jsonl').read_text().splitlines())==3
        labels=prepare_labels(f)
        labels.to_csv(output/(stem+'_h1_h5_examples.csv'),index=False)
        records.append(dict(session=stem,editor_smoke=int(summary['editor_smoke']),frames=len(f),
            complete_jobs=int(held.reference_job_complete.sum()),emergency_jobs=int(held.emergency_cutoff.sum()),
            valid_h1=int(labels.label_valid_h1.sum()),valid_h5=int(labels.label_valid_h5.sum()),
            device_eligible_rows=int(labels.device_reference_eligible.sum()),trained_model=False))
    check_label_alignment()
    assert records,'No completed reference file set available'
    pd.DataFrame(records).to_csv(output/'sessions.csv',index=False)
    pd.DataFrame(phases).to_csv(output/'phases.csv',index=False)
    return records,phases

if __name__=='__main__':
    import sys
    rows,phases=audit(Path(sys.argv[1]));print(json.dumps(rows,indent=2));print(pd.DataFrame(phases).to_string(index=False))
