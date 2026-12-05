using System;
using UnityEngine;
public static class S08StudyLayout
{
    [Serializable] private sealed class Obstacle {public Vector3 position,size;public Quaternion rotation;}
    [Serializable] private sealed class Snapshot {public Vector3[] vertices;public int[] triangles;public Obstacle[] obstacles;}
    [Serializable] private sealed class Definition {public string source="authored_geometry_not_live_spatial_mapping";public int studyLayout;public Vector3[] vertices;public int[] triangles;public Obstacle[] obstacles;}
    public static void Apply(S04ClearanceGeometry geometry,int layout,int seed,bool preferFrozen=true)
    {
        if(layout!=0&&layout!=1)throw new ArgumentOutOfRangeException(nameof(layout));
        geometry.Build(layout==0?2:1,seed);
        TextAsset frozen=preferFrozen?Resources.Load<TextAsset>("s08_layout"+layout):null;
        if(frozen!=null)
        {
            Definition d=JsonUtility.FromJson<Definition>(frozen.text);
            if(d.studyLayout!=layout||d.obstacles.Length!=geometry.ObstacleCount)throw new InvalidOperationException("Frozen geometry schema differs.");
            Mesh mesh=geometry.Surface.sharedMesh;geometry.Surface.sharedMesh=null;
            mesh.vertices=d.vertices;mesh.triangles=d.triangles;mesh.RecalculateBounds();mesh.RecalculateNormals();geometry.Surface.sharedMesh=mesh;
            for(int i=0;i<d.obstacles.Length;i++)
            {Transform o=geometry.Root.Find("Clearance obstacle "+i);o.localPosition=d.obstacles[i].position;o.localRotation=d.obstacles[i].rotation;o.localScale=d.obstacles[i].size;}
            Physics.SyncTransforms();return;
        }
        if(preferFrozen&&!Application.isEditor)throw new InvalidOperationException("Frozen study layout asset is missing.");
        if(layout==1)
        {
            // Independently authored L1 positions; no tuning on participant outcomes.
            Vector2[] positions={new Vector2(-.12f,-.29f),new Vector2(-.12f,-.12f),new Vector2(-.12f,.08f),new Vector2(-.12f,.29f),new Vector2(.02f,-.30f),new Vector2(.02f,-.16f),new Vector2(.02f,.04f),new Vector2(.02f,.28f),new Vector2(.16f,-.29f),new Vector2(.16f,-.08f),new Vector2(.16f,.10f),new Vector2(.16f,.30f),new Vector2(-.25f,-.02f),new Vector2(-.25f,.18f),new Vector2(.09f,-.22f),new Vector2(.09f,.20f)};
            for(int i=0;i<positions.Length;i++)
            {
                Transform obstacle=geometry.Root.Find("Clearance obstacle "+i);
                if(obstacle==null)throw new InvalidOperationException("Missing authored obstacle.");
                float height=.04f+(i%3)*.012f;
                obstacle.localPosition=new Vector3(positions[i].x,height*.5f,positions[i].y);
                obstacle.localScale=new Vector3(.025f,height,.035f);
                obstacle.localRotation=Quaternion.Euler(0,(i%2)*45,0);
            }
            Physics.SyncTransforms();
        }
    }
    public static string StableDefinition(string snapshot,int studyLayout)
    {
        Snapshot value=JsonUtility.FromJson<Snapshot>(snapshot);
        return JsonUtility.ToJson(new Definition{studyLayout=studyLayout,vertices=value.vertices,triangles=value.triangles,obstacles=value.obstacles});
    }
}
