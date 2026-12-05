using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using UnityEngine;
using Stopwatch=System.Diagnostics.Stopwatch;

/// <summary>Separate offline audit of both service modes on exactly the same selected poses.</summary>
public sealed class S07ReplayQuality
{
    private struct Endpoint {public Vector2 offset;public float lower;}
    private struct Sample {public bool valid;public Vector3 landing;public float margin;}
    private struct Reference {public bool feasible,complete;public Vector3 end;public float score,margin;}
    private struct Audit {public bool valid;public float score,margin;}
    private readonly S07ReplayData.Pack pack;private readonly string packSha;
    private readonly Transform root;private readonly S04ClearanceGeometry geometry;private readonly Transform[] blocks=new Transform[3];private readonly Collider[] colliders=new Collider[3];
    private readonly S05ClearancePlanner planner=new S05ClearancePlanner();
    private readonly Dictionary<Vector3,Sample> cache=new Dictionary<Vector3,Sample>(100000);
    private readonly Endpoint[] options;private readonly StreamWriter writer,recordWriter;
    private readonly Dictionary<string,List<string[]>> records=new Dictionary<string,List<string[]>>();private string[] recordHeader;
    private int recordedRows,recordedProjectionDisagreements;private string recordedInput="";
    private readonly List<int[]> cases=new List<int[]>();private int cursor,layout=-1,incomplete,rows,sourceDisagreements;
    private readonly double began;private readonly string stem;
    public bool Complete=>cursor>=cases.Count;public int Cases=>cases.Count;public int Done=>cursor;public string LogStem=>stem;
    public S07ReplayQuality(S07ReplayData.Pack input,string hash,Material basis,string destination,string recordedFrames="")
    {
        pack=input;packSha=hash;stem=destination;began=Time.realtimeSinceStartupAsDouble;
        root=new GameObject("S07 OFFLINE QUALITY ONLY").transform;root.gameObject.hideFlags=HideFlags.DontSave;
        geometry=new S04ClearanceGeometry(root,basis);
        for(int i=0;i<3;i++)
        {
            var item=GameObject.CreatePrimitive(PrimitiveType.Cube);item.name="Quality shape "+i;item.transform.SetParent(root,false);item.transform.localScale=S07ReplayData.Sizes[i];
            item.GetComponent<Renderer>().sharedMaterial=new Material(basis);blocks[i]=item.transform;colliders[i]=item.GetComponent<Collider>();geometry.RegisterBlock(colliders[i]);
        }
        var all=new HashSet<Vector2>{Vector2.zero};
        foreach(int grid in new[]{12,24,48})for(int z=0;z<grid;z++)for(int x=0;x<grid;x++)all.Add(new Vector2(Mathf.Lerp(-.12f,.12f,x/(float)(grid-1)),Mathf.Lerp(-.12f,.12f,z/(float)(grid-1))));
        options=all.Select(p=>new Endpoint{offset=p,lower=p.sqrMagnitude}).OrderBy(p=>p.lower).ThenBy(p=>p.offset.x).ThenBy(p=>p.offset.y).ToArray();
        for(int t=0;t<pack.traces.Length;t++)if(pack.traces[t].role=="evaluation")
        {var poses=pack.traces[t].poses;for(int p=0;p<poses.Length;p+=5)cases.Add(new[]{t,p});if((poses.Length-1)%5!=0)cases.Add(new[]{t,poses.Length-1});}
        writer=new StreamWriter(stem+"_quality.csv");
        writer.WriteLine("pack_sha256,trace_id,source_session,layout,block,pose_index,source_frame,service_mode,source_weight_ms,start_valid,source_start_valid,original_route_feasible,original_route_complete,audit64_valid,audit64_margin_m,audit64_score,reference_feasible,reference_complete,reference_margin_m,reference_score,reference_objective_gap,endpoint_deviation_mm,feasible_reference_but_no_guidance,quality_queries,reference_endpoints");
        if(!string.IsNullOrEmpty(recordedFrames))
        {
            recordedInput=recordedFrames;string[] lines=File.ReadAllLines(recordedFrames);recordHeader=lines[0].Split(',');
            var summary=File.ReadAllLines(recordedFrames.Substring(0,recordedFrames.Length-"_frames.csv".Length)+"_summary.txt").Where(s=>s.Contains("=")).ToDictionary(s=>s.Substring(0,s.IndexOf('=')),s=>s.Substring(s.IndexOf('=')+1));
            if(summary["pack_sha256"]!=packSha || summary["status"]!="complete")throw new InvalidOperationException("Recorded route input is not a complete matching replay.");
            root.SetPositionAndRotation(JsonUtility.FromJson<Vector3>(summary["replay_root_position"]),JsonUtility.FromJson<Quaternion>(summary["replay_root_rotation"]));
            foreach(string line in lines.Skip(1))
            {
                string[] row=line.Split(',');if(row[Column("stage")]!="evaluation")continue;
                string key=row[Column("trace_id")]+"/"+row[Column("pose_index")];
                if(!records.TryGetValue(key,out List<string[]> values)){values=new List<string[]>();records.Add(key,values);}values.Add(row);
            }
            recordWriter=new StreamWriter(stem+"_recorded_routes.csv");
            recordWriter.WriteLine("pack_sha256,trace_id,source_session,layout,block,pose_index,trial_serial,schedule_index,condition,repetition,position,service_mode,recorded_projection_valid,reference_projection_valid,recorded_route_feasible,audit64_valid,audit64_margin_m,audit64_score,reference_feasible,reference_complete,reference_objective_gap,endpoint_deviation_mm,feasible_reference_but_no_guidance");
        }
    }
    private int Column(string name){int i=Array.IndexOf(recordHeader,name);if(i<0)throw new InvalidOperationException("Recorded route column missing: "+name);return i;}
    private Sample Evaluate(Vector3 desired,Vector3 size,Quaternion rotation,Collider held,ref int queries)
    {
        if(cache.TryGetValue(desired,out Sample result))return result;
        result.valid=geometry.TryLanding(desired,size,rotation,held,out result.landing,ref queries);
        if(result.valid)result.margin=geometry.InflationClearance(result.landing,size,rotation,held,ref queries);
        cache.Add(desired,result);return result;
    }
    private Audit AuditEnd(Vector3 start,Vector3 predicted,Vector3 end,Vector3 size,Quaternion rotation,Collider held,bool startValid,Vector3 supported,ref int queries)
    {
        Audit result=default;if(!startValid)return result;
        result.valid=true;result.margin=geometry.InflationClearance(supported,size,rotation,held,ref queries);
        for(int i=1;i<=64;i++)
        {Sample s=Evaluate(Vector3.Lerp(start,end,i/64f),size,rotation,held,ref queries);if(!s.valid){result.valid=false;return result;}result.margin=Mathf.Min(result.margin,s.margin);}
        float distance=Vector3.ProjectOnPlane(end-predicted,root.up).sqrMagnitude;
        result.score=distance+3*Mathf.Pow(S04ClearanceGeometry.DesiredMargin-result.margin,2);return result;
    }
    private Reference ReferencePlan(Vector3 start,Vector3 predicted,Vector3 size,Quaternion rotation,Collider held,bool valid,Vector3 supported,ref int queries)
    {
        var result=new Reference{complete=true,score=float.PositiveInfinity};if(!valid)return result;
        float initial=geometry.InflationClearance(supported,size,rotation,held,ref queries);
        if(Vector3.ProjectOnPlane(predicted-start,root.up).sqrMagnitude<.000001f)
            return new Reference{complete=true,feasible=true,end=supported,margin=initial,score=3*Mathf.Pow(S04ClearanceGeometry.DesiredMargin-initial,2)};
        long began=Stopwatch.GetTimestamp();float lower=3*Mathf.Pow(S04ClearanceGeometry.DesiredMargin-initial,2);
        foreach(Endpoint endpoint in options)
        {
            if(result.feasible && endpoint.lower+lower>result.score)break;
            if((Stopwatch.GetTimestamp()-began)*1000d/Stopwatch.Frequency>5000){result.complete=false;break;}
            Vector3 end=predicted+root.right*endpoint.offset.x+root.forward*endpoint.offset.y;
            Audit audit=AuditEnd(start,predicted,end,size,rotation,held,true,supported,ref queries);
            if(!audit.valid || audit.score>=result.score)continue;
            result.feasible=true;result.score=audit.score;result.margin=audit.margin;
            Sample last=Evaluate(end,size,rotation,held,ref queries);result.end=last.landing;
        }
        return result;
    }
    private static string Number(double value)=>double.IsNaN(value)||double.IsInfinity(value)?"":value.ToString("R",CultureInfo.InvariantCulture);
    public void Step()
    {
        if(Complete)return;int[] c=cases[cursor];var trace=pack.traces[c[0]];var pose=trace.poses[c[1]];
        if(layout!=trace.layout)
        {
#if UNITY_EDITOR
            // The unchanged S04 helper uses deferred Destroy, which is valid in Play mode.
            // Release the previous audit mesh immediately before rebuilding in edit mode.
            if(!Application.isPlaying && geometry.Surface.sharedMesh!=null)UnityEngine.Object.DestroyImmediate(geometry.Surface.sharedMesh);
#endif
            S07ReplayData.RestoreGeometry(geometry,pack.geometries[trace.layout]);layout=trace.layout;
        }
        S07ReplayData.ApplyPose(pose,blocks,colliders);Physics.SyncTransforms();cache.Clear();
        Vector3 start=root.TransformPoint(pose.position),predicted=root.TransformPoint(pose.predicted),size=S07ReplayData.Sizes[trace.block];Quaternion rotation=root.rotation*Quaternion.Euler(0,pose.yaw,0);Collider held=colliders[trace.block];
        int queries=0;bool valid=geometry.TryLanding(start,size,rotation,held,out Vector3 supported,ref queries);
        if(valid!=(pose.features[23]>.5f))sourceDisagreements++;
        // Complete the independent endpoint/path reference before scoring either mode.
        Reference reference=ReferencePlan(start,predicted,size,rotation,held,valid,supported,ref queries);
        if(!reference.complete)incomplete++;
        foreach(int mode in new[]{1,2})
        {
            int routeQueries=0;var route=planner.Plan(geometry,start,predicted,size,rotation,held,valid,supported,mode,ref routeQueries);
            Audit audit=route.Feasible?AuditEnd(start,predicted,route.End,size,rotation,held,valid,supported,ref queries):default;
            double gap=reference.complete && reference.feasible && route.Feasible && audit.valid?audit.score-reference.score:double.NaN;
            double deviation=reference.complete && reference.feasible && route.Feasible && audit.valid?Vector3.Distance(route.End,reference.end)*1000d:double.NaN;
            writer.WriteLine(FormattableString.Invariant($"{packSha},{trace.id},{trace.session},{trace.layout},{trace.block},{c[1]},{pose.sourceFrame},{mode},{pose.sourceIntervalMs:R},{(valid?1:0)},{(pose.features[23]>.5f?1:0)},{(route.Feasible?1:0)},{(route.Complete?1:0)},{(audit.valid?1:0)},{Number(audit.valid?audit.margin:double.NaN)},{Number(audit.valid?audit.score:double.NaN)},{(reference.feasible?1:0)},{(reference.complete?1:0)},{Number(reference.feasible?reference.margin:double.NaN)},{Number(reference.feasible?reference.score:double.NaN)},{Number(gap)},{Number(deviation)},{(reference.complete && reference.feasible && !route.Feasible?1:0)},{queries+routeQueries},{options.Length}"));rows++;
        }
        if(recordWriter!=null)
        {
            if(!records.TryGetValue(trace.id+"/"+c[1],out List<string[]> actual) || actual.Count!=9)throw new InvalidOperationException("Missing recorded route repetitions.");
            foreach(string[] row in actual)
            {
                bool offered=row[Column("route_feasible")]=="1",recordedValid=row[Column("projection_valid")]=="1";
                if(recordedValid!=valid)recordedProjectionDisagreements++;
                Vector3 end=root.TransformPoint(new Vector3(float.Parse(row[Column("route_end_x")],CultureInfo.InvariantCulture),float.Parse(row[Column("route_end_y")],CultureInfo.InvariantCulture),float.Parse(row[Column("route_end_z")],CultureInfo.InvariantCulture)));
                Audit audit=offered?AuditEnd(start,predicted,end,size,rotation,held,valid,supported,ref queries):default;
                double gap=reference.complete && reference.feasible && offered && audit.valid?audit.score-reference.score:double.NaN;
                double deviation=reference.complete && reference.feasible && offered && audit.valid?Vector3.Distance(end,reference.end)*1000:double.NaN;
                recordWriter.WriteLine(FormattableString.Invariant($"{packSha},{trace.id},{trace.session},{trace.layout},{trace.block},{c[1]},{row[Column("trial_serial")]},{row[Column("schedule_index")]},{row[Column("condition")]},{row[Column("repetition")]},{row[Column("position")]},{row[Column("service_mode")]},{(recordedValid?1:0)},{(valid?1:0)},{(offered?1:0)},{(audit.valid?1:0)},{Number(audit.valid?audit.margin:double.NaN)},{Number(audit.valid?audit.score:double.NaN)},{(reference.feasible?1:0)},{(reference.complete?1:0)},{Number(gap)},{Number(deviation)},{(reference.complete && reference.feasible && !offered?1:0)}"));recordedRows++;
            }
        }
        cursor++;if(cursor%10==0)writer.Flush();
        if(Complete)
        {
            writer.Flush();writer.Dispose();recordWriter?.Dispose();
            File.WriteAllLines(stem+"_quality_summary.txt",new[]{"protocol="+S07ReplayData.Protocol,"status=complete","pack_sha256="+packSha,"offline_only=true","evaluated_poses="+Cases,"rows="+rows,
                "path_audit_samples=64","reference_grid=48_plus_original_24_and_12","reference_unique_endpoints="+options.Length,"reference_time_limit_ms_per_pose=5000","incomplete_references="+incomplete,
                "source_projection_disagreements="+sourceDisagreements,"recorded_routes_audited="+recordedRows,"recorded_projection_disagreements="+recordedProjectionDisagreements,"recorded_input="+recordedInput,"elapsed_seconds="+(Time.realtimeSinceStartupAsDouble-began).ToString("R",CultureInfo.InvariantCulture),
                "reference=finite_sampled_union_not_exact_ground_truth_or_continuous_collision_guarantee","timing_run_unaffected=true"});
            Debug.Log("[S07 quality] COMPLETE: "+stem+"; "+Cases+" poses; incomplete reference "+incomplete);
        }
    }
    public void Dispose()
    {
        if(!Complete){writer.Dispose();recordWriter?.Dispose();}
        Mesh mesh=geometry.Surface.sharedMesh;Material[] owned=root.GetComponentsInChildren<Renderer>(true).SelectMany(r=>r.sharedMaterials).Where(m=>m!=null).Distinct().ToArray();
        UnityEngine.Object.DestroyImmediate(root.gameObject);if(mesh!=null)UnityEngine.Object.DestroyImmediate(mesh);
        foreach(Material material in owned)UnityEngine.Object.DestroyImmediate(material);
    }
}
