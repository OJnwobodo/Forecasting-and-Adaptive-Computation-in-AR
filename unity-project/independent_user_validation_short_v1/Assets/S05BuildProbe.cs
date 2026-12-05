using System.Runtime.InteropServices;
using UnityEngine;

/// <summary>Reports native preprocessor flags, separate from Unity's Development Build setting.</summary>
public static class S05BuildProbe
{
#if UNITY_WSA && !UNITY_EDITOR
    [DllImport("__Internal",CallingConvention=CallingConvention.Cdecl)]
    private static extern int S05NativeBuildFlags();
#endif
    public static int Flags { get; private set; }=-1;
    public static void Initialize()
    {
#if UNITY_WSA && !UNITY_EDITOR
        Flags=S05NativeBuildFlags();
#else
        Flags=-1;
#endif
    }
    public static bool DebugMacro => Flags>=0 && (Flags&1)!=0;
    public static bool NDebugMacro => Flags>=0 && (Flags&2)!=0;
    public static bool Arm64Macro => Flags>=0 && (Flags&4)!=0;
    public static bool CanCollectConfiguration(int flags,bool editor) => editor || (flags>=0 && (flags&1)==0 && (flags&4)!=0);
    public static bool CanCollect => CanCollectConfiguration(Flags,Application.isEditor);
}
