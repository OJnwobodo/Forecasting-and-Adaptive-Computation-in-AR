"""Export frozen TCN weights and independently verify causal NumPy inference."""
from pathlib import Path
import json,sys
import numpy as np
import torch

def numpy_forecast(bundle,windows):
    a=np.asarray(windows,np.float32)
    x=((a-np.asarray(bundle['normalization']['x_mean'],np.float32))/np.asarray(bundle['normalization']['x_scale'],np.float32)).copy()
    available=bundle['channels'].index('past_available');observed=bundle['channels'].index('history_observed')
    x[:,:,available]=a[:,:,available];x[:,:,observed]=a[:,:,observed];x[a[:,:,observed]==0]=0
    for layer in bundle['convolutions']:
        weight=np.asarray(layer['weight'],np.float32);bias=np.asarray(layer['bias'],np.float32)
        z=np.zeros((len(x),x.shape[1],len(bias)),np.float32)+bias
        for k in range(3):
            shift=(2-k)*layer['dilation']
            if shift: z[:,shift:]+=np.einsum('nti,oi->nto',x[:,:-shift],weight[:,:,k])
            else: z+=np.einsum('nti,oi->nto',x,weight[:,:,k])
        x=np.maximum(0,z)
    output=bundle['output']
    y=x[:,-1]@np.asarray(output['weight'],np.float32).T+np.asarray(output['bias'],np.float32)
    y=y*np.asarray(bundle['normalization']['y_scale'])+np.asarray(bundle['normalization']['y_mean'])
    return np.clip(y,0,500)

def export(root):
    root=Path(root);sys.path.insert(0,str(root/'scripts'));import train_s05_h1_h5 as model
    out=model.directory(root);freeze=json.loads((out/'selection_freeze.json').read_text());plan=model.read_plan(root)
    assert freeze['selected_learned_family']=='tcn','Export only the learned family selected before the test.'
    assert model.sha(root/'scripts/train_s05_h1_h5.py')==freeze['script_sha256']
    for name,digest in freeze['artifacts'].items():assert model.sha(out/'models'/name)==digest
    torch.set_num_threads(2)
    net=model.TemporalConv(freeze['selected_configs']['tcn']['width'])
    net.load_state_dict(torch.load(out/'models/tcn.pt',map_location='cpu',weights_only=True));net.eval()
    norm=json.loads((out/'models/tcn_normalization.json').read_text())
    bundle=dict(schema='s05_tcn_causal_v1',candidate_only=True,deployed_to_unity=False,
        channels=model.CHANNELS,window_frames=model.HISTORY,horizons_frames=list(model.HORIZONS),
        current_feature_cutoff='Before current reference search; measured cost/interval are from the previous completed job.',
        history_reset='New grab/phase/service/layout; zero padding with observation and past-availability masks.',
        convolutions=[dict(weight=c.weight.detach().numpy().tolist(),bias=c.bias.detach().numpy().tolist(),
            dilation=d,kernel=3,operation='causal cross-correlation, left zero padding, ReLU') for c,d in zip(net.convs,(1,2,4,8))],
        output=dict(weight=net.output.weight.detach().numpy().tolist(),bias=net.output.bias.detach().numpy().tolist()),
        normalization=norm,forecast_clip_ms=[0,500],
        calibrated_alert_thresholds_ms=freeze['alert_thresholds_ms']['tcn'],
        source_checkpoint_sha256=freeze['artifacts']['tcn.pt'],selection_freeze_sha256=model.sha(out/'selection_freeze.json'),
        use_note='Candidate for a later headset parity/shadow test. The S03 GBDT loader cannot load this schema.')
    path=out/'models/tcn_s05_h1_h5_candidate.json';path.write_text(json.dumps(bundle,separators=(',',':'))+'\n')
    # Cover both training and final-test histories, including cold-start masks.
    a=model.load_session(root,plan['training_sessions'][0]);b=model.load_session(root,plan['test_sessions'][0])
    windows=np.concatenate([r['x'][np.linspace(0,len(r['x'])-1,32,dtype=int)] for r in (a,b)])
    expected=model.tcn_predict(net,windows,norm)
    actual=numpy_forecast(json.loads(path.read_text()),windows)
    error=float(np.max(np.abs(expected-actual)));assert error<.001
    (out/'models/tcn_s05_parity_windows.json').write_text(json.dumps(dict(
        windows=windows.tolist(),expected_ms=expected.tolist(),horizons_frames=[1,5],channels=model.CHANNELS,
        provenance='32 evenly spaced origins from the first training session and 32 from the final test, chosen only for numerical parity; no model fitting.'))+'\n')
    report=dict(windows=len(windows),maximum_absolute_difference_ms=error,tolerance_ms=.001,
        independent_implementation='NumPy causal convolutions compared with the frozen PyTorch model.',
        headset_parity_tested=False,unity_installed=False,candidate_sha256=model.sha(path))
    (out/'candidate_export_parity.json').write_text(json.dumps(report,indent=2)+'\n')
    return report

if __name__=='__main__': print(json.dumps(export(Path(sys.argv[1])),indent=2))
