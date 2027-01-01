using System.Diagnostics.CodeAnalysis;
using System.Reflection;

namespace UnrealSharp.Core;

public static class NativeTypeRegistry
{
    public const DynamicallyAccessedMemberTypes Constructors =
        DynamicallyAccessedMemberTypes.PublicConstructors | DynamicallyAccessedMemberTypes.NonPublicConstructors;

#if !WITH_EDITOR
    private static readonly Dictionary<Assembly, Dictionary<string, Entry>> Types = [];

    private readonly struct Entry([DynamicallyAccessedMembers(Constructors)] Type type)
    {
        [DynamicallyAccessedMembers(Constructors)]
        public readonly Type Type = type;
    }
#endif

    public static void RegisterBindings(Action register)
    {
#if !WITH_EDITOR
        register();
#endif
    }

    public static void Register([DynamicallyAccessedMembers(Constructors)] Type type)
    {
#if !WITH_EDITOR
        if (!Types.TryGetValue(type.Assembly, out var entries))
        {
            Types.Add(type.Assembly, entries = new(StringComparer.Ordinal));
        }
        entries[type.FullName!] = new Entry(type);
#endif
    }

    [return: DynamicallyAccessedMembers(Constructors)]
    public static Type? Find(Assembly assembly, string fullName)
    {
#if !WITH_EDITOR
        return Types.TryGetValue(assembly, out var types) && types.TryGetValue(fullName, out var entry) ? entry.Type : null;
#else
        return assembly.GetType(fullName);
#endif
    }

    [return: DynamicallyAccessedMembers(Constructors)]
    [UnconditionalSuppressMessage("Trimming", "IL2073", Justification = "Type handles originate from RegisterManagedType or Find, both of which preserve constructors.")]
    internal static Type? FromHandle(nint handle) => GCHandleUtilities.GetObjectFromHandlePtr<Type>(handle);
}
