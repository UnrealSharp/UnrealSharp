using System.Reflection;
using System.Runtime.InteropServices;
using UnrealSharp.Core;

namespace UnrealSharp.Plugins;

[StructLayout(LayoutKind.Sequential)]
public unsafe struct PluginsCallbacks
{
    public delegate* unmanaged<char*, NativeBool, IntPtr> LoadPlugin;
    public delegate* unmanaged<char*, void> UnloadPlugin;
    
    [UnmanagedCallersOnly]
    private static nint ManagedLoadPlugin(char* assemblyPath, NativeBool isCollectible)
    {
        Assembly? newPlugin = PluginLoader.LoadPlugin(new string(assemblyPath), isCollectible.ToManagedBool());

        if (newPlugin == null)
        {
            return IntPtr.Zero;
        };

        return GCHandle.ToIntPtr(GCHandleUtilities.AllocateStrongPointer(newPlugin, newPlugin));
    }

    [UnmanagedCallersOnly]
    private static void ManagedUnloadPlugin(char* assemblyPath)
    {
        PluginLoader.UnloadPlugin(new string(assemblyPath));
    }

    public static void Initialize(PluginsCallbacks* outCallbacks)
    {
        *outCallbacks = new PluginsCallbacks
        {
            LoadPlugin = &ManagedLoadPlugin,
#if WITH_EDITOR
            UnloadPlugin = &ManagedUnloadPlugin,
#endif
        };
    }
}
