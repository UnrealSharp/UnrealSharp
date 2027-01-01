using System;
using System.Text;

namespace UnrealSharp.Shared;

internal static class ModuleIdentity
{
    public const string Namespace = "UnrealSharp.Generated";

    public static string Marker(string assemblyName) =>
        "Module_" + BitConverter.ToString(Encoding.UTF8.GetBytes(assemblyName)).Replace("-", "");

    public static string FullName(string assemblyName) => Namespace + "." + Marker(assemblyName);
}
