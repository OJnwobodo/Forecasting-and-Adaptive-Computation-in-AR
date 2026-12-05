using System;
using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using UnityEditor;
using UnityEngine;

// Fixed-destination archive transfer. No deletion, process launch or network I/O.
[InitializeOnLoad]
public static class S07ArchiveTransferEditor
{
    private const string Source="C:/Users/Onyeka/Documents/Codex/2026-11-11/us/work/s07-ui-v4-20261125-update";
    private const string Destination="E:/SnapBudgetReproducibility";
    private const string Manifest="S07_UI_V4_TRANSFER_MANIFEST.csv";
    private static readonly string Project=Directory.GetParent(Application.dataPath).FullName;
    private static readonly string Request=Path.Combine(Project,"Temp/S07ArchiveTransfer.request");
    private static readonly string Status=Path.Combine(Project,"Temp/S07ArchiveTransfer.status.json");
    private static double next;
    [Serializable] private sealed class Result{public string stage,message,manifestSha,utc,solution,notebookSha;public int files;}
    static S07ArchiveTransferEditor(){EditorApplication.update+=Tick;}
    private static string Hash(string path)
    {using(var input=File.OpenRead(path))using(var hash=SHA256.Create())return BitConverter.ToString(hash.ComputeHash(input)).Replace("-","").ToLowerInvariant();}
    private static string Inside(string root,string relative)
    {
        string prefix=Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar)+Path.DirectorySeparatorChar;
        string path=Path.GetFullPath(Path.Combine(root,relative));
        if(!path.StartsWith(prefix,StringComparison.OrdinalIgnoreCase))throw new InvalidOperationException("Archive path escapes its fixed directory.");
        return path;
    }
    private static void Tick()
    {
        if(EditorApplication.timeSinceStartup<next || EditorApplication.isCompiling || EditorApplication.isUpdating || EditorApplication.isPlayingOrWillChangePlaymode)return;
        next=EditorApplication.timeSinceStartup+1;if(!File.Exists(Request))return;
        string expected=File.ReadAllText(Request).Trim();File.Delete(Request);
        var result=new Result{stage="failed",utc=DateTime.UtcNow.ToString("o")};
        try
        {
            string manifest=Path.Combine(Source,Manifest);result.manifestSha=Hash(manifest);
            if(expected!=result.manifestSha)throw new InvalidOperationException("Archive manifest checksum differs from the requested checksum.");
            string[] lines=File.ReadAllLines(manifest);
            if(lines.Length<10 || lines[0]!="path,bytes,sha256")throw new InvalidOperationException("Archive manifest schema mismatch.");
            foreach(string line in lines)
            {
                if(line==lines[0])continue;string[] item=line.Split(',');
                if(item.Length!=3 || item[0].Contains("\"") || item[0].Contains(":"))throw new InvalidOperationException("Unsupported archive manifest row.");
                string from=Inside(Source,item[0]),to=Inside(Destination,item[0]);
                if(new FileInfo(from).Length!=long.Parse(item[1],CultureInfo.InvariantCulture) || Hash(from)!=item[2])throw new InvalidOperationException("Source checksum failed: "+item[0]);
                Directory.CreateDirectory(Path.GetDirectoryName(to));File.Copy(from,to,true);
                if(Hash(to)!=item[2])throw new InvalidOperationException("Destination checksum failed: "+item[0]);
                result.files++;
            }
            string targetManifest=Inside(Destination,Manifest);File.Copy(manifest,targetManifest,true);
            if(Hash(targetManifest)!=result.manifestSha)throw new InvalidOperationException("Destination manifest checksum failed.");
            result.solution="E:/ClearanceReplayFinalBuild/ReadyV4/LatencyGym.sln";
            if(!File.Exists(result.solution))throw new InvalidOperationException("ReadyV4 solution is missing.");
            result.notebookSha=Hash(Inside(Destination,"22_s07_forward_controls_and_table_placement.ipynb"));
            result.stage="complete";result.message="Copied and SHA-256 verified all archive files on E:.";
        }
        catch(Exception error){result.message=error.ToString();Debug.LogException(error);}
        File.WriteAllText(Status,JsonUtility.ToJson(result,true));Debug.Log("[S07 archive] "+result.stage+": "+result.message);
    }
}
