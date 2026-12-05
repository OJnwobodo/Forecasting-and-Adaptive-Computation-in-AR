using System;
using System.Collections.Generic;
using System.Globalization;
using System.Security.Cryptography;
using UnityEngine;

public static class S07ReplayData
{
    public const string Protocol="s07_matched_cost_replay_v1";
    public static readonly string[] Conditions={"matched_reactive","matched_reactive_tcn_shadow","predictive_tcn"};
    public static readonly Vector3[] Sizes={new Vector3(.075f,.045f,.06f),new Vector3(.14f,.045f,.05f),new Vector3(.10f,.045f,.10f)};
    [Serializable] public sealed class Obstacle { public Vector3 position,size; public Quaternion rotation; }
    [Serializable] public sealed class Geometry { public int layout,seed;public Vector3[] vertices;public int[] triangles;public Obstacle[] obstacles; }
    [Serializable] public sealed class BlockState { public Vector3 position;public float yaw;public bool enabled; }
    [Serializable] public sealed class Pose
    { public int sourceFrame;public double sourceIntervalMs,sourceTime;public Vector3 position,predicted;public float yaw;public float[] features;public BlockState[] blocks; }
    [Serializable] public sealed class Trace
    { public string id,session,role;public int layout,block,grab;public Pose[] poses; }
    [Serializable] public sealed class Run
    { public int trace,condition,repetition,position;public string stage; }
    [Serializable] public sealed class Pack
    {
        public string schema,protocolSha,manifestSha,modelSha;public int seed;
        public double thresholdH5,reactiveFallbackMs,warmupSeconds,settleSeconds;
        public double[] thresholds;public Geometry[] geometries;public Trace[] traces;public Run[] schedule;
    }
    public static string Sha(byte[] bytes)
    { using(var sha=SHA256.Create())return BitConverter.ToString(sha.ComputeHash(bytes)).Replace("-","").ToLowerInvariant(); }
    public static Pack Load(TextAsset asset)
    {
        if(asset==null)throw new InvalidOperationException("Replay input asset missing.");
        Pack p=JsonUtility.FromJson<Pack>(asset.text);
        if(p.schema!="s07_replay_pack_v1" || p.traces.Length!=20 || p.schedule.Length!=140 || p.geometries.Length!=3)
            throw new InvalidOperationException("Replay pack schema/count mismatch.");
        int calibration=0,evaluation=0;
        for(int i=0;i<p.traces.Length;i++)
        {
            Trace t=p.traces[i];if(t.role=="calibration")calibration++;else if(t.role=="evaluation")evaluation++;else throw new InvalidOperationException("Bad trace role.");
            if(t.poses.Length<32 || t.block<0 || t.block>2 || t.layout<0 || t.layout>2)throw new InvalidOperationException("Incomplete trace.");
            foreach(Pose pose in t.poses)
                if(pose.features.Length!=25 || pose.blocks.Length!=3 || pose.sourceIntervalMs<=0 ||
                    pose.features[0]!=2 || pose.features[1]!=8 || pose.features[2]!=577)
                    throw new InvalidOperationException("Invalid replay features.");
            if(t.role=="evaluation")for(int condition=0;condition<3;condition++)
            {
                bool[] positions=new bool[3];int count=0;
                foreach(Run run in p.schedule)if(run.trace==i && run.condition==condition)
                {if(run.position<0 || run.position>2 || positions[run.position])throw new InvalidOperationException("Unbalanced schedule.");positions[run.position]=true;count++;}
                if(count!=3)throw new InvalidOperationException("Missing scheduled repetition.");
            }
        }
        if(calibration!=5 || evaluation!=15)throw new InvalidOperationException("Calibration/test split mismatch.");
        for(int i=0;i<p.schedule.Length;i++)
        {
            Run r=p.schedule[i];
            if(r.trace<0 || r.trace>=20 || (i<5 ? r.stage!="calibration" || p.traces[r.trace].role!="calibration" || r.condition!=-1 :
                r.stage!="evaluation" || p.traces[r.trace].role!="evaluation" || r.condition<0 || r.condition>2))
                throw new InvalidOperationException("Calibration/evaluation boundary mismatch.");
        }
        return p;
    }
    public static void RestoreGeometry(S04ClearanceGeometry geometry,Geometry source)
    {
        geometry.Build(source.layout,source.seed);
        var mesh=geometry.Surface.sharedMesh;Vector3[] actual=mesh.vertices;
        if(actual.Length!=source.vertices.Length || mesh.triangles.Length!=source.triangles.Length || geometry.ObstacleCount!=source.obstacles.Length)
            throw new InvalidOperationException("Geometry topology mismatch.");
        // Native and editor floating-point floor boundaries can generate different terraces.
        // Restore the logged surface itself, rather than relying on seed regeneration.
        geometry.Surface.sharedMesh=null;mesh.Clear();mesh.vertices=source.vertices;mesh.triangles=source.triangles;
        mesh.RecalculateNormals();mesh.RecalculateBounds();geometry.Surface.sharedMesh=mesh;
        for(int i=0;i<source.obstacles.Length;i++)
        {
            Transform item=geometry.Root.Find("Clearance obstacle "+i);Obstacle recorded=source.obstacles[i];
            if(item==null)throw new InvalidOperationException("Source obstacle missing.");
            item.localPosition=recorded.position;item.localRotation=recorded.rotation;item.localScale=recorded.size;
        }
        Physics.SyncTransforms();
    }
    public static void ApplyPose(Pose pose,Transform[] blocks,Collider[] colliders)
    {
        for(int i=0;i<3;i++)
        {blocks[i].localPosition=pose.blocks[i].position;blocks[i].localRotation=Quaternion.Euler(0,pose.blocks[i].yaw,0);colliders[i].enabled=pose.blocks[i].enabled;}
    }
}

/// <summary>The same complete finite landing search as S06, with allocation-free candidate storage.</summary>
public sealed class S07LandingSearch
{
    private struct Candidate { public Vector2 offset;public int turn;public float lower; }
    public struct Result {public bool feasible;public Vector3 position;public Quaternion rotation;public float margin;public int executed,queries;}
    private readonly Candidate[] candidates;
    public S07LandingSearch()
    {
        var all=new List<Candidate>(2308);
        for(int turn=0;turn<4;turn++)
        {
            all.Add(new Candidate{offset=Vector2.zero,turn=turn,lower=turn==0?0:.0006f*turn});
            for(int z=0;z<24;z++)for(int x=0;x<24;x++)
            {Vector2 offset=new Vector2(Mathf.Lerp(-.16f,.16f,x/23f),Mathf.Lerp(-.16f,.16f,z/23f));all.Add(new Candidate{offset=offset,turn=turn,lower=offset.sqrMagnitude+(turn==0?0:.0006f*turn)});}
        }
        all.Sort((a,b)=>a.lower.CompareTo(b.lower));candidates=all.ToArray();
    }
    public Result Search(S04ClearanceGeometry geometry,Vector3 desired,Vector3 size,Quaternion rotation,Collider held)
    {
        Result result=default;float best=float.PositiveInfinity;
        foreach(Candidate c in candidates)
        {
            if(result.feasible && c.lower>best)break;result.executed++;
            Vector3 p=desired+geometry.Root.right*c.offset.x+geometry.Root.forward*c.offset.y;
            Quaternion q=Quaternion.AngleAxis(c.turn*45,geometry.Root.up)*rotation;
            if(!geometry.TryLanding(p,size,q,held,out Vector3 landing,ref result.queries))continue;
            float margin=geometry.InflationClearance(landing,size,q,held,ref result.queries);
            float score=c.lower+3*Mathf.Pow(S04ClearanceGeometry.DesiredMargin-margin,2);
            if(score<best){best=score;result.feasible=true;result.position=landing;result.rotation=q;result.margin=margin;}
        }
        return result;
    }
}
