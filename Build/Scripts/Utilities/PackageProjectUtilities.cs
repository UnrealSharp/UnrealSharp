using System.IO;
using AutomationTool;

namespace UnrealSharp.Automation.Utilities;

internal static class PackageProjectUtilities
{
    public static string GetPath(BuildCommand command)
    {
        string Name = $"{command.GetProjectName()}.Package";
        return Path.Combine(command.GetProjectScriptFolder(), Name, $"{Name}.csproj");
    }
}
