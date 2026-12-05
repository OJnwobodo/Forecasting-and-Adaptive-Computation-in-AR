// Compiled in the generated IL2CPP project, so the flags reflect the native VS configuration.
extern "C" __declspec(dllexport) int __cdecl S05NativeBuildFlags()
{
    int flags=0;
#if defined(_DEBUG)
    flags|=1;
#endif
#if defined(NDEBUG)
    flags|=2;
#endif
#if defined(_M_ARM64)
    flags|=4;
#endif
    return flags;
}
