using System;
using System.Collections.Generic;
using UnityEngine;
using Stopwatch = System.Diagnostics.Stopwatch;

/// <summary>Exact endpoint ranking over finitely sampled, fixed-orientation table paths.
/// This is guidance, not a continuous collision guarantee. Each unique sample is tested once per job.</summary>
public sealed class S05ClearancePlanner
{
    private struct Endpoint { internal Vector2 Offset; internal float Lower; }
    private struct Sample { internal bool Valid; internal Vector3 Landing; internal float Margin; }
    public struct Result
    {
        public bool Feasible, Complete, EmergencyCutoff;
        public int EvaluatedCandidates, PossibleCandidates, UniqueSamples, CacheHits, PrunedCandidates;
        public Vector3 End;
        public float Margin, Score;
        public Vector3[] Path;
        public int PathCount;
    }
    private readonly Dictionary<Vector3,Sample> cache = new Dictionary<Vector3,Sample>(6000);
    private readonly Endpoint[] coarse = Build(12), fine = Build(24);
    private readonly Vector3[] route = new Vector3[9];
    private static readonly double TickMs=1000d/Stopwatch.Frequency;
    public const double EmergencyWallMs=500;
    public static int CandidateCount(int mode) => mode==1 ? 145 : mode==2 ? 577 : 0;
    public static int Samples(int mode) => mode==1 ? 4 : mode==2 ? 8 : 0;

    private static Endpoint[] Build(int grid)
    {
        var list=new List<Endpoint>(1+grid*grid) { new Endpoint { Offset=Vector2.zero,Lower=0 } };
        for(int z=0;z<grid;z++) for(int x=0;x<grid;x++)
        {
            Vector2 offset=new Vector2(Mathf.Lerp(-.12f,.12f,x/(float)(grid-1)),Mathf.Lerp(-.12f,.12f,z/(float)(grid-1)));
            list.Add(new Endpoint { Offset=offset,Lower=offset.sqrMagnitude });
        }
        list.Sort((a,b)=>a.Lower.CompareTo(b.Lower));
        return list.ToArray();
    }

    private Sample Evaluate(S04ClearanceGeometry geometry,Vector3 desired,Vector3 size,Quaternion rotation,
        Collider held,ref int queries,ref int hits)
    {
        if(cache.TryGetValue(desired,out Sample value)) { hits++; return value; }
        value.Valid=geometry.TryLanding(desired,size,rotation,held,out value.Landing,ref queries);
        if(value.Valid) value.Margin=geometry.InflationClearance(value.Landing,size,rotation,held,ref queries);
        cache.Add(desired,value);
        return value;
    }

    public Result Plan(S04ClearanceGeometry geometry,Vector3 start,Vector3 predicted,Vector3 size,
        Quaternion rotation,Collider held,bool startValid,Vector3 startLanding,int mode,ref int queries)
    {
        cache.Clear();
        Endpoint[] options=mode==1 ? coarse : fine;
        int samples=Samples(mode),hits=0;
        var result=new Result { Complete=true,PossibleCandidates=options.Length,Score=float.PositiveInfinity,Path=route };
        if(!startValid || samples==0) return result;
        long began=Stopwatch.GetTimestamp();
        float initialMargin=geometry.InflationClearance(startLanding,size,rotation,held,ref queries);
        float sharedLower=3*Mathf.Pow(S04ClearanceGeometry.DesiredMargin-initialMargin,2);
        // A zero-length look-ahead is already answered by protected current-pose validation.
        if(Vector3.ProjectOnPlane(predicted-start,geometry.Root.up).sqrMagnitude<.000001f)
        {
            result.Feasible=true;result.End=startLanding;result.Margin=initialMargin;result.Score=sharedLower;
            result.PathCount=1;route[0]=startLanding;return result;
        }
        for(int index=0;index<options.Length;index++)
        {
            Endpoint option=options[index];
            // The start-point margin bounds every path, so include it in exact pruning.
            if(result.Feasible && option.Lower+sharedLower>result.Score)
            { result.PrunedCandidates=options.Length-index;break; }
            if((Stopwatch.GetTimestamp()-began)*TickMs>EmergencyWallMs)
            { result.Complete=false;result.EmergencyCutoff=true;break; }
            result.EvaluatedCandidates++;
            Vector3 end=predicted+geometry.Root.right*option.Offset.x+geometry.Root.forward*option.Offset.y;
            float margin=initialMargin;
            bool feasible=true;
            Vector3 last=startLanding;
            for(int step=1;step<=samples;step++)
            {
                Vector3 point=Vector3.Lerp(start,end,step/(float)samples);
                Sample value=Evaluate(geometry,point,size,rotation,held,ref queries,ref hits);
                if(!value.Valid) { feasible=false;break; }
                last=value.Landing;margin=Mathf.Min(margin,value.Margin);
            }
            if(!feasible) continue;
            float score=option.Lower+3*Mathf.Pow(S04ClearanceGeometry.DesiredMargin-margin,2);
            if(score>=result.Score) continue;
            result.Feasible=true;result.Score=score;result.End=last;result.Margin=margin;
            result.PathCount=samples+1;route[0]=startLanding;
            for(int step=1;step<=samples;step++)
            {
                // Reuse computed samples for the displayed winning path; no new physics queries.
                Vector3 key=Vector3.Lerp(start,end,step/(float)samples);
                route[step]=cache[key].Landing;
            }
        }
        result.UniqueSamples=cache.Count;result.CacheHits=hits;
        // A partially searched recommendation is not presented as a complete optimum.
        if(!result.Complete) { result.Feasible=false;result.PathCount=0; }
        return result;
    }

#if UNITY_EDITOR
    public void Check(S04ClearanceGeometry geometry)
    {
        if(coarse.Length!=145 || fine.Length!=577 || coarse[0].Lower!=0 || fine[0].Lower!=0)
            throw new InvalidOperationException("Planner candidate topology failed.");
        int q=0;
        // Keep the fixture off the source strip occupied by the task's A/B/C colliders.
        Vector3 point=geometry.Root.TransformPoint(new Vector3(-.28f,.1f,-.22f));
        Vector3 size=new Vector3(.075f,.045f,.06f);
        bool valid=geometry.TryLanding(point,size,geometry.Root.rotation,null,out Vector3 landing,ref q);
        if(!valid) throw new InvalidOperationException("Planner test source pose is not supported.");
        var trivial=Plan(geometry,point,point,size,geometry.Root.rotation,null,true,landing,2,ref q);
        if(!trivial.Complete || !trivial.Feasible || trivial.EvaluatedCandidates!=0)
            throw new InvalidOperationException("Zero-length route repeated unnecessary candidate work.");
        var path=Plan(geometry,point,point+geometry.Root.right*.03f,size,geometry.Root.rotation,null,true,landing,2,ref q);
        if(!path.Complete || !path.Feasible || path.PathCount!=9 || path.EvaluatedCandidates<1)
            throw new InvalidOperationException("Open-table fine path failed.");
        var blocked=Plan(geometry,point,point+geometry.Root.right*.03f,size,geometry.Root.rotation,null,false,landing,1,ref q);
        if(blocked.Feasible || blocked.EvaluatedCandidates!=0)
            throw new InvalidOperationException("Invalid start produced a feasible path.");
        Debug.Log("[Clearance demand] PLANNER CHECKS PASSED: declared unique endpoints; zero-length reuse; sampled supported path; invalid-start rejection.");
    }
#endif
}
