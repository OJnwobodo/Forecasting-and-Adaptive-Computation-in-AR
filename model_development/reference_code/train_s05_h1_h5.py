"""Session-held-out S05 forecasting: causal GBDT, TCN and strong simple baselines."""
from pathlib import Path
import csv,hashlib,importlib.metadata,json,pickle,sys,time
import numpy as np
import pandas as pd
import torch
from torch import nn
from sklearn.ensemble import GradientBoostingRegressor
from sklearn.tree import DecisionTreeRegressor
from sklearn.metrics import average_precision_score,mean_absolute_error

HISTORY=32
HORIZONS=(1,5)
FEATURES=['service_mode','route_samples','route_possible_candidates','object_size_x','object_size_y','object_size_z',
    'local_pose_x','local_pose_y','local_pose_z','yaw_deg','local_velocity_x','local_velocity_z',
    'local_predicted_x','local_predicted_z','block_speed_mps','head_speed_mps','head_angular_dps',
    'nearby_blockers','geometry_triangles','active_obstacles','nearest_obstacle_m','ahead_obstacle_m',
    'ahead_obstacles','current_projection_valid','since_grab_s']
CHANNELS=FEATURES+['past_search_ms','past_frame_interval_ms','past_available','history_observed']
COST=CHANNELS.index('past_search_ms');AVAILABLE=CHANNELS.index('past_available');OBSERVED=CHANNELS.index('history_observed')
METHODS=('persistence','ema','trend','geometry_tree','gbdt','tcn')
SEED=4103

def sha(path): return hashlib.sha256(Path(path).read_bytes()).hexdigest()
def directory(root):
    path=Path(root)/'results/s05_model_comparison';path.mkdir(parents=True,exist_ok=True);return path
def read_plan(root): return json.loads((directory(root)/'evaluation_plan.json').read_text())

def load_session(root,stamp):
    """Only called for the test session after selection_freeze.json is written."""
    root=Path(root);sys.path.insert(0,str(root/'scripts'))
    from audit_s05_reference import prepare_labels,check_label_alignment
    check_label_alignment()
    stem='S05_ClearanceDemand_WSAPlayerARM_'+stamp
    raw=root/'data/clearance_demand_reference/headset'
    summary=dict(line.split('=',1) for line in (raw/(stem+'_summary.txt')).read_text().splitlines() if '=' in line)
    f=pd.read_csv(raw/(stem+'_frames.csv'))
    e=pd.read_csv(raw/(stem+'_events.csv'),keep_default_na=False)
    geo=[json.loads(s) for s in (raw/(stem+'_geometry.jsonl')).read_text().splitlines()]
    assert summary['status']=='complete' and summary['recording_coverage_complete']=='true'
    assert len(f)==int(summary['frames']) and not f.batch_frame.duplicated().any()
    assert f.batch_frame.diff().dropna().eq(1).all()
    assert f.native_build_flags.eq(6).all() and f.editor_smoke.eq(0).all()
    held=f[f.held==1]
    assert held.reference_job_complete.eq(1).all() and f.emergency_cutoff.eq(0).all()
    assert (held.feature_started_ticks<=held.feature_cutoff_ticks).all()
    assert (held.feature_cutoff_ticks<=held.job_started_ticks).all()
    assert (held.job_started_ticks<=held.job_ended_ticks).all()
    assert held.reference_job_id.is_unique and f.buffer_saturations.eq(0).all()
    assert (f.physics_queries==f.feature_queries+f.protected_queries+f.search_queries).all()
    assert (f.executed_candidates==f.landing_executed_candidates+f.route_executed_candidates).all()
    assert (f.executed_candidates<=f.requested_candidates).all()
    assert f[f.held==0].executed_candidates.eq(0).all()
    measured=(held.job_ended_ticks-held.job_started_ticks)*1000/int(summary['stopwatch_frequency_hz'])
    assert np.abs(measured-held.search_work_ms).max()<.00002
    assert not ((f.route_visible==1)&(f.route_feasible==0)).any()
    assert len(geo)==3 and {g['layout'] for g in geo}=={0,1,2}
    assert all(g['seed']==20261120 for g in geo)
    ends=e[e.event=='phase_end'];assert len(ends)==9
    assert not e.event.eq('grab_cancelled_boundary').any()
    assert not e.event.str.contains('application_pause|application_resume').any()
    releases=e[(e.practice.astype(int)==0)&e.event.isin(['placed','miss'])]
    assert int(releases.event.eq('placed').sum())==int(summary['placed'])
    assert int(releases.event.eq('miss').sum())==int(summary['misses'])
    for _,end in ends.iterrows():
        phase=int(end.phase);r=releases[releases.phase.astype(int)==phase]
        assert float(end.phase_held_s)>=8 and int(float(end.phase_attempts))==len(r)>=3
        assert set(r.block)=={'A','B','C'} and int(float(end.phase_criteria_met))==1
    labels=prepare_labels(f)
    recorded=labels[labels.device_reference_eligible]
    windows=[];metadata=[]
    for _,g in recorded.groupby(['phase','held_block','grab','service_mode','layout'],sort=False):
        g=g.sort_values('batch_frame')
        assert g.batch_frame.diff().dropna().eq(1).all()
        current=g[FEATURES].to_numpy(np.float32)
        n=len(g)
        past=np.r_[0,g.search_work_ms.to_numpy()[:-1]].astype(np.float32)
        interval=np.r_[0,g.frame_interval_ms.to_numpy()[:-1]].astype(np.float32)
        available=np.r_[0,np.ones(max(0,n-1))].astype(np.float32)
        values=np.column_stack([current,past,interval,available,np.ones(n,dtype=np.float32)])
        assert np.isfinite(values).all()
        for j,(_,row) in enumerate(g.iterrows()):
            if not(row.label_valid_h1 and row.label_valid_h5): continue
            w=np.zeros((HISTORY,len(CHANNELS)),np.float32)
            recent=values[max(0,j-HISTORY+1):j+1]
            w[-len(recent):]=recent
            windows.append(w)
            metadata.append(dict(session=stamp,phase=int(row.phase),layout=int(row.layout),block=row.held_block,
                grab=int(row.grab),service_mode=int(row.service_mode),frame=int(row.batch_frame),
                feature_cutoff_ticks=int(row.feature_cutoff_ticks),job_started_ticks=int(row.job_started_ticks),
                time_s=float(row.batch_realtime_s),last_search_ms=float(past[j]),past_available=int(available[j]),
                y_h1=float(row.target_search_ms_h1),y_h5=float(row.target_search_ms_h5),
                elapsed_h1_ms=float(row.horizon_elapsed_ms_h1),elapsed_h5_ms=float(row.horizon_elapsed_ms_h5),
                following_interval_ms=float(row.frame_interval_ms),
                future_interval_h1_ms=float(row.target_frame_interval_ms_h1),future_interval_h5_ms=float(row.target_frame_interval_ms_h5)))
    x=np.stack(windows);m=pd.DataFrame(metadata)
    y=m[['y_h1','y_h5']].to_numpy(np.float32)
    assert np.isfinite(y).all() and (y>=0).all()
    # Current cost is never an input. The latest cost is shifted by exactly one frame in the same grab.
    assert np.allclose(x[:,-1,COST],m.last_search_ms)
    for horizon in HORIZONS:
        lookup=f.set_index('batch_frame').search_work_ms
        assert np.allclose(lookup.reindex(m.frame+horizon).to_numpy(),m[f'y_h{horizon}'])
    return dict(x=x,y=y,meta=m,raw=f,events=e,summary=summary)

def combine(runs):
    return dict(x=np.concatenate([r['x'] for r in runs]),y=np.concatenate([r['y'] for r in runs]),
        meta=pd.concat([r['meta'] for r in runs],ignore_index=True))

def tree_features(x):
    parts=[x[:,-1,:len(FEATURES)],x[:,-1,AVAILABLE,None]]
    for lag in (1,2,5,10,20,32):
        parts.append(x[:,-lag,[COST,CHANNELS.index('past_frame_interval_ms')]])
    for size in (8,32):
        parts.extend([x[:,-size:,COST].mean(axis=1)[:,None],x[:,-size:,COST].std(axis=1)[:,None]])
        for name in ('ahead_obstacle_m','nearest_obstacle_m','block_speed_mps','local_velocity_x','local_velocity_z'):
            index=CHANNELS.index(name)
            parts.extend([x[:,-size:,index].mean(axis=1)[:,None],(x[:,-1,index]-x[:,-size,index])[:,None]])
    return np.concatenate(parts,axis=1)

class TemporalConv(nn.Module):
    def __init__(self,width):
        super().__init__();self.convs=nn.ModuleList()
        inputs=len(CHANNELS)
        for d in (1,2,4,8):
            self.convs.append(nn.Conv1d(inputs,width,3,dilation=d));inputs=width
        self.output=nn.Linear(width,2)
    def forward(self,x):
        for conv,d in zip(self.convs,(1,2,4,8)):
            x=torch.relu(conv(nn.functional.pad(x,(2*d,0))))
        return self.output(x[:,:,-1])

def simple_predictions(x):
    last=x[:,-1,COST].astype(np.float64);ema=np.zeros(len(x))
    for i,w in enumerate(x):
        known=(w[:,AVAILABLE]>0)&(w[:,OBSERVED]>0)
        v=w[known,COST]
        if not len(v): continue
        s=float(v[0])
        for value in v[1:]: s=.2*value+.8*s
        ema[i]=s
    out={'persistence':np.repeat(last[:,None],2,axis=1),'ema':np.repeat(ema[:,None],2,axis=1)}
    p=np.zeros((len(x),2))
    for i,w in enumerate(x):
        v=w[(w[:,AVAILABLE]>0)&(w[:,OBSERVED]>0),COST][-8:]
        if len(v)<2: p[i]=v[-1] if len(v) else 0;continue
        z=np.arange(len(v));slope=np.sum((z-z.mean())*(v-v.mean()))/np.sum((z-z.mean())**2)
        intercept=v.mean()-slope*z.mean()
        # Known work ends at t-1; target t+H lies H+1 indices after that job.
        p[i]=[intercept+slope*(len(v)-1+h+1) for h in HORIZONS]
    out['trend']=np.clip(p,0,500)
    return out

def population(meta,advance=False,mode=2):
    mask=meta.service_mode.eq(mode).to_numpy()
    if advance: mask &= meta.last_search_ms.le(5).to_numpy()
    return mask

def selection_metric(data,pred):
    mask=population(data['meta'],True)
    scores=[]
    for col in range(2):
        truth=data['y'][mask,col]>5
        assert truth.any() and (~truth).any(),'Validation needs both spike and non-spike frames.'
        scores.append(float(average_precision_score(truth,pred[mask,col])))
    return float(np.mean(scores)),-float(np.abs(data['y'][population(data['meta'])]-pred[population(data['meta'])]).mean())

def tcn_predict(model,x,norm):
    mean=np.asarray(norm['x_mean'],np.float32);scale=np.asarray(norm['x_scale'],np.float32)
    a=((x-mean)/scale).copy()
    a[:,:,AVAILABLE]=x[:,:,AVAILABLE];a[:,:,OBSERVED]=x[:,:,OBSERVED]
    a[x[:,:,OBSERVED]==0]=0
    model.eval();pred=[]
    with torch.no_grad():
        for batch in np.array_split(a,max(1,(len(a)+511)//512)):
            pred.append(model(torch.from_numpy(batch.transpose(0,2,1).copy())).numpy())
    y=np.concatenate(pred)*np.asarray(norm['y_scale'])+np.asarray(norm['y_mean'])
    return np.clip(y,0,500)

def fit_tcn(train,width,epochs):
    torch.manual_seed(SEED);rng=np.random.default_rng(SEED)
    x=train['x'];y=train['y'];real=x[x[:,:,OBSERVED]>0]
    xm=real.mean(axis=0);xs=np.maximum(real.std(axis=0),1e-5)
    ym=y.mean(axis=0);ys=np.maximum(y.std(axis=0),1e-5)
    a=((x-xm)/xs).copy();a[:,:,AVAILABLE]=x[:,:,AVAILABLE];a[:,:,OBSERVED]=x[:,:,OBSERVED];a[x[:,:,OBSERVED]==0]=0
    a=torch.from_numpy(a.transpose(0,2,1).copy());target=torch.from_numpy(((y-ym)/ys).astype(np.float32))
    model=TemporalConv(width);optim=torch.optim.Adam(model.parameters(),lr=.001)
    for epoch in range(epochs):
        model.train();losses=[]
        for indices in np.array_split(rng.permutation(len(y)),max(1,(len(y)+255)//256)):
            optim.zero_grad();loss=nn.functional.mse_loss(model(a[indices]),target[indices])
            loss.backward();nn.utils.clip_grad_norm_(model.parameters(),1.0);optim.step();losses.append(float(loss.detach()))
        if (epoch+1)%5==0: print('TCN width',width,'epoch',epoch+1,'training MSE',round(float(np.mean(losses)),5),flush=True)
    norm=dict(x_mean=xm.tolist(),x_scale=xs.tolist(),y_mean=ym.tolist(),y_scale=ys.tolist())
    return model,norm

def thresholds(data,pred):
    eligible=population(data['meta'],True);values=[]
    for col in range(2):
        negatives=eligible&(data['y'][:,col]<=5)
        q=np.quantile(pred[negatives,col],.99,method='higher')
        values.append(float(np.nextafter(float(q),np.inf)))
    return values

def metric_rows(data,predictions,calibration,split):
    rows=[]
    for method,pred in predictions.items():
        for col,h in enumerate(HORIZONS):
            for mode in (0,1,2):
                for advance in (False,True):
                    mask=population(data['meta'],advance,mode)
                    y=data['y'][mask,col];p=pred[mask,col];truth=y>5
                    alarm=p>=calibration[method][col]
                    tp=int((truth&alarm).sum());fp=int((~truth&alarm).sum());fn=int((truth&~alarm).sum())
                    rows.append(dict(split=split,method=method,horizon=h,service_mode=mode,advance_only=advance,
                        n=len(y),spikes=int(truth.sum()),mae_ms=float(np.abs(y-p).mean()),
                        p99_error_ms=float(np.quantile(np.abs(y-p),.99)),
                        average_precision=float(average_precision_score(truth,p)) if truth.any() else None,
                        threshold_ms=calibration[method][col],tp=tp,fp=fp,fn=fn,
                        recall=tp/(tp+fn) if tp+fn else None,precision=tp/(tp+fp) if tp+fp else None,
                        false_positive_rate=fp/int((~truth).sum()) if (~truth).any() else None,
                        fixed5_recall=float((p[truth]>5).mean()) if truth.any() else None,
                        fixed5_false_positive_rate=float((p[~truth]>5).mean()) if (~truth).any() else None))
    return pd.DataFrame(rows)

def development(root):
    root=Path(root);out=directory(root);plan=read_plan(root)
    torch.set_num_threads(2);torch.use_deterministic_algorithms(True)
    assert plan['history_frames']==HISTORY and plan['horizons_frames']==list(HORIZONS)
    models=out/'models';models.mkdir(exist_ok=True)
    train=combine([load_session(root,s) for s in plan['training_sessions']])
    val=combine([load_session(root,s) for s in plan['validation_sessions']])
    print('Development windows',len(train['x']),'validation windows',len(val['x']),flush=True)
    xt=tree_features(train['x']);xv=tree_features(val['x'])
    candidates=[];best={};predictions=simple_predictions(val['x'])
    for depth in plan['geometry_tree_depths']:
        fitted=[DecisionTreeRegressor(max_depth=depth,min_samples_leaf=40,random_state=SEED).fit(train['x'][:,-1,:len(FEATURES)],train['y'][:,col]) for col in range(2)]
        p=np.maximum(0,np.column_stack([m.predict(val['x'][:,-1,:len(FEATURES)]) for m in fitted]))
        score=selection_metric(val,p);cfg=dict(max_depth=depth)
        candidates.append(dict(family='geometry_tree',config=cfg,val_advance_ap=score[0],val_fine_mae_ms=-score[1]))
        if 'geometry_tree' not in best or score>best['geometry_tree'][0]: best['geometry_tree']=(score,cfg,fitted,p)
    for cfg in plan['gbdt_grid']:
        fitted=[GradientBoostingRegressor(**cfg,min_samples_leaf=20,learning_rate=.05,loss='squared_error',random_state=SEED).fit(xt,train['y'][:,col]) for col in range(2)]
        p=np.maximum(0,np.column_stack([m.predict(xv) for m in fitted]));score=selection_metric(val,p)
        candidates.append(dict(family='gbdt',config=cfg,val_advance_ap=score[0],val_fine_mae_ms=-score[1]))
        print('GBDT',cfg,'validation advance AP',round(score[0],4),flush=True)
        if 'gbdt' not in best or score>best['gbdt'][0]: best['gbdt']=(score,cfg,fitted,p)
    for width in plan['tcn_widths']:
        net,norm=fit_tcn(train,width,plan['tcn_epochs']);p=tcn_predict(net,val['x'],norm);score=selection_metric(val,p)
        cfg=dict(width=width,epochs=plan['tcn_epochs'])
        candidates.append(dict(family='tcn',config=cfg,val_advance_ap=score[0],val_fine_mae_ms=-score[1]))
        print('TCN',cfg,'validation advance AP',round(score[0],4),flush=True)
        if 'tcn' not in best or score>best['tcn'][0]: best['tcn']=(score,cfg,(net,norm),p)
    for family in ('geometry_tree','gbdt'):
        _,cfg,fitted,p=best[family];predictions[family]=p
        with (models/(family+'.pkl')).open('wb') as stream: pickle.dump(fitted,stream)
    net,norm=best['tcn'][2];predictions['tcn']=best['tcn'][3]
    torch.save(net.state_dict(),models/'tcn.pt');(models/'tcn_normalization.json').write_text(json.dumps(norm,indent=2)+'\n')
    calibration={name:thresholds(val,p) for name,p in predictions.items()}
    selected=max(('gbdt','tcn'),key=lambda name:best[name][0])
    validation=metric_rows(val,predictions,calibration,'validation')
    calibration_rows=validation[(validation.service_mode==2)&validation.advance_only]
    assert calibration_rows.false_positive_rate.le(.010001).all(),'Validation alarm calibration exceeds the declared budget.'
    validation.to_csv(out/'validation_metrics.csv',index=False)
    pd.DataFrame(candidates).to_json(out/'validation_candidates.json',orient='records',indent=2)
    valmeta=val['meta'].copy()
    for name,p in predictions.items():
        for col,h in enumerate(HORIZONS): valmeta[name+'_h'+str(h)]=p[:,col]
    valmeta.to_csv(out/'validation_predictions.csv',index=False)
    freeze=dict(protocol=plan['protocol'],selected_learned_family=selected,
        selected_configs={name:best[name][1] for name in best},alert_thresholds_ms=calibration,
        feature_channels=CHANNELS,history_frames=HISTORY,horizons_frames=list(HORIZONS),
        plan_sha256=sha(out/'evaluation_plan.json'),script_sha256=sha(root/'scripts/train_s05_h1_h5.py'),
        audit_helper_sha256=sha(root/'scripts/audit_s05_reference.py'),
        artifacts={p.name:sha(p) for p in sorted(models.iterdir()) if p.is_file()},
        training_sessions=plan['training_sessions'],validation_sessions=plan['validation_sessions'],test_sessions=plan['test_sessions'],
        test_not_used_for_selection=True,no_refit_after_validation=True,
        selection_reason='Largest mean H1/H5 fine-service advance-only validation AP. MAE breaks ties.',
        fixed_parameters=dict(learning_rate=.05,gbdt_min_samples_leaf=20,geometry_min_samples_leaf=40,
            tcn_learning_rate=.001,tcn_batch_size=256,tcn_dilations=[1,2,4,8],tcn_kernel=3,seed=SEED))
    (out/'selection_freeze.json').write_text(json.dumps(freeze,indent=2)+'\n')
    print('SELECTION FROZEN before loading the final session:',selected,flush=True)
    return freeze,validation

def forecast_frozen(root,data):
    out=directory(root);freeze=json.loads((out/'selection_freeze.json').read_text());modeldir=out/'models'
    assert sha(out/'evaluation_plan.json')==freeze['plan_sha256']
    assert sha(Path(root)/'scripts/train_s05_h1_h5.py')==freeze['script_sha256']
    assert sha(Path(root)/'scripts/audit_s05_reference.py')==freeze['audit_helper_sha256']
    for name,digest in freeze['artifacts'].items(): assert sha(modeldir/name)==digest
    predictions=simple_predictions(data['x'])
    for family in ('geometry_tree','gbdt'):
        # Only load locally created, hash-verified model artifacts.
        with (modeldir/(family+'.pkl')).open('rb') as stream: fitted=pickle.load(stream)
        x=tree_features(data['x']) if family=='gbdt' else data['x'][:,-1,:len(FEATURES)]
        predictions[family]=np.maximum(0,np.column_stack([m.predict(x) for m in fitted]))
    norm=json.loads((modeldir/'tcn_normalization.json').read_text())
    net=TemporalConv(freeze['selected_configs']['tcn']['width'])
    net.load_state_dict(torch.load(modeldir/'tcn.pt',map_location='cpu',weights_only=True))
    predictions['tcn']=tcn_predict(net,data['x'],norm)
    return predictions

def episode_metrics(runs,predictions,calibration):
    results=[];offset=0
    for run in runs:
        f=run['raw'];m=run['meta'];n=len(m)
        spike=f.practice.eq(0)&f.held.eq(1)&f.service_mode.eq(2)&f.search_work_ms.gt(5)
        same=f.phase.eq(f.phase.shift())&f.held_block.eq(f.held_block.shift())&f.grab.eq(f.grab.shift())&f.batch_frame.eq(f.batch_frame.shift()+1)
        starts=spike&(~spike.shift(fill_value=False)|~same);groups=starts.cumsum()
        episodes=[g for _,g in f[spike].groupby(groups[spike])]
        for episode,group in enumerate(episodes,1):
            first=group.iloc[0];last=group.iloc[-1]
            for col,h in enumerate(HORIZONS):
                eligible=(m.phase.eq(first.phase)&m.block.eq(first.held_block)&m.grab.eq(first.grab)&
                    m.frame.ge(first.batch_frame-h)&m.frame.lt(first.batch_frame)&
                    (m.frame+h).le(last.batch_frame)&m.last_search_ms.le(5))
                for method,p in predictions.items():
                    alarm=p[offset:offset+n,col]>=calibration[method][col]
                    hits=m[eligible&alarm]
                    lead=(float(first.job_started_ticks)-hits.feature_cutoff_ticks.to_numpy())/10000
                    results.append(dict(session=m.session.iloc[0],episode=episode,phase=int(first.phase),block=first.held_block,
                        grab=int(first.grab),onset_frame=int(first.batch_frame),method=method,horizon=h,
                        eligible_origins=int(eligible.sum()),hit=bool(len(hits)),lead_ms=float(lead.max()) if len(lead) else 0.))
        offset+=n
    return pd.DataFrame(results)

def final_test(root):
    out=directory(root);freeze=json.loads((out/'selection_freeze.json').read_text());plan=read_plan(root)
    assert freeze['test_not_used_for_selection'] and freeze['test_sessions']==plan['test_sessions']
    runs=[load_session(root,s) for s in plan['test_sessions']]
    test=combine(runs);pred=forecast_frozen(root,test)
    metrics=metric_rows(test,pred,freeze['alert_thresholds_ms'],'test');metrics.to_csv(out/'test_metrics.csv',index=False)
    meta=test['meta'].copy()
    for name,p in pred.items():
        for col,h in enumerate(HORIZONS): meta[name+'_h'+str(h)]=p[:,col]
    meta.to_csv(out/'test_predictions.csv',index=False)
    episodes=episode_metrics(runs,pred,freeze['alert_thresholds_ms']);episodes.to_csv(out/'test_episode_alerts.csv',index=False)
    primary=metrics[(metrics.service_mode==2)&metrics.advance_only]
    print('UNSEEN TEST: fine service, last completed work <=5 ms',flush=True)
    print(primary[['method','horizon','n','spikes','average_precision','recall','false_positive_rate','mae_ms']].to_string(index=False),flush=True)
    return metrics,episodes

if __name__=='__main__':
    root=Path(sys.argv[1]);stage=sys.argv[2] if len(sys.argv)>2 else 'all'
    if stage in ('development','all'): development(root)
    if stage in ('test','all'): final_test(root)
