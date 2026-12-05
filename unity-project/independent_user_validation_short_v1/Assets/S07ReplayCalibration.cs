using System;
using System.Collections.Generic;
using UnityEngine;

public static class S07ReplayCalibration
{
    public struct Observation
    {public int trace,pose;public double weight,pastWork,h5;public bool available;}
    [Serializable] public sealed class Candidate
    {public double thresholdMs,coarseFraction,absoluteDifference;}
    [Serializable] public sealed class Frozen
    {
        public string protocol,modelSha,packSha,protocolSha,manifestSha,session;
        public bool editorSmoke;public int nativeBuildFlags,calibrationTraces,calibrationPoses;
        public long frozenTicks;public double targetCoarseFraction,reactiveThresholdMs,reactiveCoarseFraction,absoluteExposureDifference;
        public Candidate[] candidates;
    }
    public static Frozen Select(List<Observation> rows,S07ReplayData.Pack pack,string packSha,string session,bool smoke,int flags,long tick)
    {
        double total=0,target=0;int trace=-1;bool cut=false;var seen=new HashSet<int>();
        foreach(Observation row in rows)
        {
            if(pack.traces[row.trace].role!="calibration")throw new InvalidOperationException("Evaluation entered calibration.");
            seen.Add(row.trace);if(row.trace!=trace){trace=row.trace;cut=false;}
            cut|=(row.available && row.pastWork>pack.reactiveFallbackMs)||row.h5>=pack.thresholdH5;
            total+=row.weight;if(cut)target+=row.weight;
        }
        if(seen.Count!=5 || total<=0)throw new InvalidOperationException("Calibration trace coverage incomplete.");
        target/=total;double best=double.PositiveInfinity,chosen=double.NaN,coarseBest=0;
        var candidates=new List<Candidate>();
        foreach(double threshold in pack.thresholds)
        {
            trace=-1;cut=false;double coarse=0;
            foreach(Observation row in rows)
            {if(trace!=row.trace){trace=row.trace;cut=false;}cut|=row.available && row.pastWork>threshold;if(cut)coarse+=row.weight;}
            coarse/=total;double error=Math.Abs(coarse-target);candidates.Add(new Candidate{thresholdMs=threshold,coarseFraction=coarse,absoluteDifference=error});
            if(error<best-1e-12 || Math.Abs(error-best)<=1e-12 && (double.IsNaN(chosen)||threshold>chosen))
            {best=error;chosen=threshold;coarseBest=coarse;}
        }
        return new Frozen{protocol=S07ReplayData.Protocol,session=session,editorSmoke=smoke,nativeBuildFlags=flags,
            modelSha=pack.modelSha,packSha=packSha,protocolSha=pack.protocolSha,manifestSha=pack.manifestSha,
            calibrationTraces=5,calibrationPoses=rows.Count,frozenTicks=tick,targetCoarseFraction=target,
            reactiveThresholdMs=chosen,reactiveCoarseFraction=coarseBest,absoluteExposureDifference=best,candidates=candidates.ToArray()};
    }
    public static void Check(S07ReplayData.Pack pack)
    {
        var rows=new List<Observation>();
        for(int t=0;t<5;t++)for(int i=0;i<3;i++)rows.Add(new Observation{trace=t,pose=i,weight=1,available=i>0,pastWork=i==2?6:0,h5=i==1?10:0});
        var a=Select(rows,pack,"check","check",true,-1,1);
        if(a.calibrationTraces!=5 || a.targetCoarseFraction<.66 || double.IsNaN(a.reactiveThresholdMs))throw new InvalidOperationException("Calibration self-check failed.");
        rows[0]=new Observation{trace=5,weight=1};bool rejected=false;
        try{Select(rows,pack,"check","check",true,-1,1);}catch(InvalidOperationException){rejected=true;}
        if(!rejected)throw new InvalidOperationException("Calibration accepted evaluation input.");
    }
}
