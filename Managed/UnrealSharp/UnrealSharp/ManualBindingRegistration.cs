using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;
using UnrealSharp.Core;
using UnrealSharp.Engine;
using UnrealSharp.EnhancedInput;
#if UE_5_5_OR_LATER
using UnrealSharp.CoreUObject;
#else
using UnrealSharp.StructUtils;
#endif

namespace UnrealSharp;

internal static class ManualBindingRegistration
{
    [SuppressMessage("Usage", "CA2255", Justification = "Handwritten bindings must be available to Unreal during module initialization.")]
    [DynamicDependency(nameof(FInstancedStruct.ToNative), typeof(FInstancedStruct))]
    [ModuleInitializer]
    internal static void Register()
    {
        NativeTypeRegistry.Register(typeof(FName));
        NativeTypeRegistry.Register(typeof(FInstancedStruct));
        NativeTypeRegistry.Register(typeof(EStreamingSourcePriority));
        NativeTypeRegistry.Register(typeof(ETriggerEvent));
        NativeTypeRegistry.Register(typeof(TMapReadOnly<,>));
    }
}
