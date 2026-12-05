using System;
using System.Collections.Generic;
using UnityEngine;

/// <summary>Authored support geometry for an engineering qualification, not live spatial mapping.</summary>
public sealed class S04ClearanceGeometry : IDisposable
{
    public const float HalfWidth = .55f, HalfDepth = .36f, DesiredMargin = .04f;
    public readonly Transform Root;
    public int Layout { get; private set; }
    public int ObstacleCount { get; private set; }
    public int TriangleCount { get; private set; }
    public int SaturatedQueries { get; private set; }
    private int activeSeed;
    public readonly MeshCollider Surface;
    private readonly GameObject surfaceObject;
    private readonly GameObject[] obstacleObjects = new GameObject[36];
    private readonly HashSet<Collider> blockers = new HashSet<Collider>();
    private readonly Collider[] overlap = new Collider[128];
    private readonly List<Material> ownedMaterials = new List<Material>();
    private Mesh mesh;

    public S04ClearanceGeometry(Transform root, Material basis)
    {
        Root = root;
        surfaceObject = new GameObject("Authored support surface - qualification proxy");
        surfaceObject.transform.SetParent(root, false);
        surfaceObject.AddComponent<MeshFilter>();
        surfaceObject.AddComponent<MeshRenderer>().sharedMaterial = MakeMaterial(basis, new Color(.58f, .66f, .73f));
        Surface = surfaceObject.AddComponent<MeshCollider>();
        Material obstacleMaterial = MakeMaterial(basis, new Color(.92f, .32f, .15f));
        for (int i = 0; i < obstacleObjects.Length; i++)
        {
            var item = obstacleObjects[i] = GameObject.CreatePrimitive(PrimitiveType.Cube);
            item.name = "Clearance obstacle " + i;
            item.transform.SetParent(root, false);
            item.GetComponent<Renderer>().sharedMaterial = obstacleMaterial;
            blockers.Add(item.GetComponent<Collider>());
            item.SetActive(false);
        }
    }

    private Material MakeMaterial(Material basis, Color color)
    {
        var material = new Material(basis) { color = color };
        ownedMaterials.Add(material);
        return material;
    }

    public void RegisterBlock(Collider block) => blockers.Add(block);
    public static Vector3 TargetLocal(int id) => new Vector3(.30f, 0, (id - 1) * .22f);

    public void Build(int layout, int seed)
    {
        activeSeed = seed;
        Layout = layout;
        BuildSurface(layout);
        var random = new System.Random(seed + layout * 997);
        ObstacleCount = layout == 0 ? 4 : layout == 1 ? 16 : 32;
        for (int i = 0; i < obstacleObjects.Length; i++)
        {
            GameObject item = obstacleObjects[i];
            item.SetActive(i < ObstacleCount);
            if (i >= ObstacleCount) continue;
            Vector3 position = Vector3.zero;
            for (int attempt = 0; attempt < 500; attempt++)
            {
                position = new Vector3(-.10f + (float)random.NextDouble() * .58f, 0,
                    -.31f + (float)random.NextDouble() * .62f);
                bool clear = true;
                for (int target = 0; target < 3; target++)
                    if (Vector3.Distance(position, TargetLocal(target)) < .115f) clear = false;
                for (int other = 0; other < i; other++)
                    if (Vector2.Distance(new Vector2(position.x, position.z),
                        new Vector2(obstacleObjects[other].transform.localPosition.x,
                            obstacleObjects[other].transform.localPosition.z)) < .035f) clear = false;
                if (clear) break;
            }
            float height = .035f + .065f * (float)random.NextDouble();
            item.transform.localPosition = position + Vector3.up * (height * .5f);
            item.transform.localScale = new Vector3(.018f + .022f * (float)random.NextDouble(),
                height, .018f + .022f * (float)random.NextDouble());
            item.transform.localRotation = Quaternion.Euler(0, random.Next(4) * 45, 0);
        }
        Physics.SyncTransforms();
    }

    [Serializable] private sealed class ObstacleSnapshot { public Vector3 position; public Quaternion rotation; public Vector3 size; }
    [Serializable] private sealed class Snapshot
    {
        public string geometrySource="authored_mesh_and_collider_proxies";
        public int layout,seed,frame;
        public double realtime;
        public Vector3 rootPosition;
        public Quaternion rootRotation;
        public Vector3[] vertices;
        public int[] triangles;
        public ObstacleSnapshot[] obstacles;
    }
    public string CaptureSnapshot()
    {
        var snapshot=new Snapshot { layout=Layout,seed=activeSeed,frame=Time.frameCount,
            realtime=Time.realtimeSinceStartupAsDouble,rootPosition=Root.position,rootRotation=Root.rotation,
            vertices=mesh.vertices,triangles=mesh.triangles,obstacles=new ObstacleSnapshot[ObstacleCount] };
        for (int i=0;i<ObstacleCount;i++) snapshot.obstacles[i]=new ObstacleSnapshot {
            position=obstacleObjects[i].transform.localPosition,rotation=obstacleObjects[i].transform.localRotation,
            size=obstacleObjects[i].transform.localScale };
        return JsonUtility.ToJson(snapshot);
    }

    private void BuildSurface(int layout)
    {
        int columns = layout == 0 ? 1 : layout == 1 ? 24 : 48;
        int rows = layout == 0 ? 1 : layout == 1 ? 16 : 32;
        var vertices = new Vector3[(columns + 1) * (rows + 1)];
        var triangles = new List<int>(columns * rows * 6);
        for (int z = 0; z <= rows; z++)
            for (int x = 0; x <= columns; x++)
            {
                float px = Mathf.Lerp(-HalfWidth, HalfWidth, x / (float)columns);
                float pz = Mathf.Lerp(-HalfDepth, HalfDepth, z / (float)rows);
                // Three small authored terraces in the central working area.
                // The pick-up strip and target slots remain flat and supported.
                float y = layout == 2 && px > -.08f && px < .15f
                    ? .006f * ((Mathf.FloorToInt((pz + HalfDepth) / .09f) % 3) == 1 ? 1 : 0) : 0;
                vertices[z * (columns + 1) + x] = new Vector3(px, y, pz);
            }
        for (int z = 0; z < rows; z++)
            for (int x = 0; x < columns; x++)
            {
                float px = Mathf.Lerp(-HalfWidth, HalfWidth, (x + .5f) / columns);
                float pz = Mathf.Lerp(-HalfDepth, HalfDepth, (z + .5f) / rows);
                bool hole = layout > 0 && px > -.055f && px < .045f && pz > .08f && pz < .15f;
                hole |= layout == 2 && px > .07f && px < .145f && pz > -.19f && pz < -.12f;
                if (hole) continue;
                int a = z * (columns + 1) + x, b = a + 1, c = a + columns + 1, d = c + 1;
                triangles.Add(a); triangles.Add(c); triangles.Add(b);
                triangles.Add(b); triangles.Add(c); triangles.Add(d);
            }
        Surface.sharedMesh = null;
        if (mesh != null) UnityEngine.Object.Destroy(mesh);
        mesh = new Mesh { name = "Qualification surface layout " + layout };
        mesh.vertices = vertices;
        mesh.triangles = triangles.ToArray();
        mesh.RecalculateNormals();
        mesh.RecalculateBounds();
        TriangleCount = triangles.Count / 3;
        surfaceObject.GetComponent<MeshFilter>().sharedMesh = mesh;
        Surface.sharedMesh = mesh;
    }

    private bool Supported(Vector3 world, out RaycastHit hit, ref int queries)
    {
        queries++;
        Vector3 local = Root.InverseTransformPoint(world);
        Vector3 origin = Root.TransformPoint(new Vector3(local.x, .20f, local.z));
        return Surface.Raycast(new Ray(origin, -Root.up), out hit, .40f) &&
               Vector3.Dot(hit.normal, Root.up) >= .97f;
    }

    private bool Clear(Vector3 position, Vector3 size, Quaternion rotation, Collider held, float margin, ref int queries)
    {
        queries++;
        int count = Physics.OverlapBoxNonAlloc(position, size * .5f + new Vector3(margin, 0, margin),
            overlap, rotation, ~0, QueryTriggerInteraction.Ignore);
        if (count == overlap.Length) { SaturatedQueries++; return false; }
        for (int i = 0; i < count; i++)
            if (overlap[i] != held && blockers.Contains(overlap[i])) return false;
        return true;
    }

    /// <summary>Nine support samples and an oriented collision check. No work-count multiplier.</summary>
    public bool TryLanding(Vector3 desired, Vector3 size, Quaternion rotation, Collider held,
        out Vector3 landing, ref int queries)
    {
        landing = desired;
        if (!Supported(desired, out RaycastHit centre, ref queries)) return false;
        landing = centre.point + Root.up * (size.y * .5f + .003f);
        if (!Clear(landing, size, rotation, held, 0, ref queries)) return false;
        for (int z = -1; z <= 1; z++)
            for (int x = -1; x <= 1; x++)
            {
                if (x == 0 && z == 0) continue;
                Vector3 point = centre.point + rotation * new Vector3(x * size.x * .48f, 0, z * size.z * .48f);
                if (!Supported(point, out RaycastHit support, ref queries) ||
                    Mathf.Abs(Vector3.Dot(support.point - centre.point, Root.up)) > .0035f) return false;
            }
        return true;
    }

    public float InflationClearance(Vector3 position, Vector3 size, Quaternion rotation, Collider held, ref int queries)
    {
        float lower = 0, upper = DesiredMargin;
        // Conservative horizontal box-inflation clearance, not Euclidean distance.
        for (int step = 0; step < 4; step++)
        {
            float margin = (lower + upper) * .5f;
            if (Clear(position, size, rotation, held, margin, ref queries)) lower = margin;
            else upper = margin;
        }
        return lower;
    }

    public int NearbyObstacles(Vector3 position, Collider held, ref int queries)
    {
        queries++;
        int count = Physics.OverlapBoxNonAlloc(position, new Vector3(.22f, .20f, .22f),
            overlap, Root.rotation, ~0, QueryTriggerInteraction.Ignore);
        if (count == overlap.Length) SaturatedQueries++;
        int relevant = 0;
        for (int i = 0; i < count; i++)
            if (overlap[i] != held && blockers.Contains(overlap[i])) relevant++;
        return relevant;
    }

#if UNITY_EDITOR
    public void CheckGeometry()
    {
        Build(0, 17);
        foreach (GameObject obstacle in obstacleObjects) obstacle.SetActive(false);
        Physics.SyncTransforms();
        int q = 0;
        Vector3 shape = new Vector3(.14f, .045f, .05f);
        Vector3 centre = Root.TransformPoint(new Vector3(0, .1f, -.22f));
        if (!TryLanding(centre, shape, Root.rotation, null, out _, ref q))
            throw new InvalidOperationException("Supported empty pose was rejected.");
        if (TryLanding(Root.TransformPoint(new Vector3(.8f, .1f, 0)), shape, Root.rotation, null, out _, ref q))
            throw new InvalidOperationException("Unsupported pose was accepted.");
        for (int i = 0; i < 2; i++)
        {
            GameObject obstacle = obstacleObjects[i];
            obstacle.SetActive(true);
            obstacle.transform.localPosition = new Vector3(0, .05f, -.22f + (i == 0 ? -.065f : .065f));
            obstacle.transform.localScale = new Vector3(.22f, .10f, .03f);
            obstacle.transform.localRotation = Quaternion.identity;
        }
        Physics.SyncTransforms();
        if (!TryLanding(centre, shape, Root.rotation, null, out _, ref q))
            throw new InvalidOperationException("Long object should fit the narrow gap before rotation.");
        if (TryLanding(centre, shape, Root.rotation * Quaternion.Euler(0, 90, 0), null, out _, ref q))
            throw new InvalidOperationException("Rotated object should collide with the gap edges.");
        if (TryLanding(Root.TransformPoint(new Vector3(0, .1f, -.285f)), shape, Root.rotation, null, out _, ref q))
            throw new InvalidOperationException("Obstacle-overlapping pose was accepted.");
        Debug.Log("[Clearance qualification] GEOMETRY CHECKS PASSED: support; missing support; clear gap; rotated collision; blocked pose.");
    }
#endif

    public void Dispose()
    {
        if (mesh != null) UnityEngine.Object.Destroy(mesh);
        foreach (Material material in ownedMaterials) UnityEngine.Object.Destroy(material);
    }
}
