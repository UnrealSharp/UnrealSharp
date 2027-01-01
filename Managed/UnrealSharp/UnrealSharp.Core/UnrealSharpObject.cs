using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace UnrealSharp.Core;

/// <summary>
/// Represents a UObject in Unreal Engine. Don't inherit from this class directly, use a CoreUObject.Object instead.
/// </summary>
public class UnrealSharpObject : IDisposable
{
    internal static unsafe IntPtr Create(IntPtr typeHandle, IntPtr nativeObjectPtr, IntPtr constructionTarget)
    {
        Type typeToCreate = NativeTypeRegistry.FromHandle(typeHandle)
            ?? throw new InvalidOperationException("The provided type handle does not point to a valid type.");
        const BindingFlags bindingFlags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance;
        ConstructorInfo? foundDefaultCtor = typeToCreate.GetConstructor(bindingFlags, Type.EmptyTypes);
            
        if (foundDefaultCtor == null)
        {
            LogUnrealSharpCore.LogError("Failed to find default constructor for type: " + typeToCreate.FullName);
            return IntPtr.Zero;
        }
            
        delegate*<object, void> foundConstructor = (delegate*<object, void>) foundDefaultCtor.MethodHandle.GetFunctionPointer();
            
        UnrealSharpObject createdObject = (UnrealSharpObject) RuntimeHelpers.GetUninitializedObject(typeToCreate);
        createdObject.NativeObject = constructionTarget;

        foundConstructor(createdObject);
        createdObject.NativeObject = nativeObjectPtr;

        return GCHandle.ToIntPtr(GCHandleUtilities.AllocateStrongPointer(createdObject, typeToCreate.Assembly));
    }
    
    /// <summary>
    /// The pointer to the UObject that this C# object represents.
    /// </summary>
    public IntPtr NativeObject { get; private set; }
    
    /// <inheritdoc />
    public virtual void Dispose()
    {
        NativeObject = IntPtr.Zero;
        GC.SuppressFinalize(this);
    }
}
