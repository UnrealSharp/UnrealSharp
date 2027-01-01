using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using AutomationTool;
using UnrealSharp.Automation.BuildCommands;
using UnrealSharp.Shared;

namespace UnrealSharp.Automation.Utilities;

internal static class PackageProjectUtilities
{
    public static string GetPath(BuildCommand command)
    {
        string Name = $"{command.GetProjectName()}.Package";
        return Path.Combine(command.GetProjectScriptFolder(), Name, $"{Name}.csproj");
    }

    public static void Publish(BuildCommand command, string projectFile, PackageProject.PackagingOptions options, IList<string> arguments, string output)
    {
        string Root = command.GetProjectRootFolder();
        string Results = Path.Combine(Path.GetDirectoryName(output)!, "references.json");
        arguments.Add("-getItem:UnrealSharpModuleCandidate,GlueAssembly,GameGlueAssembly");
        arguments.Add($"-getResultOutputFile:{Results}");
        arguments.Add($"-p:UEProjectDir={Root}");
        var Target = new ManagedBuildTarget(options.TargetPlatform, options.TargetType, options.BuildConfiguration);
        var (Active, Inactive) = command.GetPluginSelection(Target);
        var Excluded = ProjectUtilities.GetProjects(Inactive, command.GetScriptDirectoryName());
        if (Excluded.Count != 0)
        {
            arguments.Add("-p:UEExcludedPluginProjects=" + string.Join("%3B", Excluded.Select(file => file.FullName)));
        }
        if (command.IsInstalledUnrealSharpBuild())
        {
            string GlueDirectory = PathUtilities.BuildOutputPath(Root);
            string Manifest = Path.Combine(GlueDirectory, AssemblyUtilities.MakeLoadOrderFileName(LoadOrderUtilities.GlueLoadOrderName));
            string Names = File.Exists(Manifest) ? string.Join("%3B", AssemblyUtilities.ReadLoadOrder(Manifest)) : "";
            arguments.Add($"-p:InstalledGlueAssemblies={Names}");
        }
        else
        {
            var Generated = ProjectUtilities.GetGlueProjectPaths(Active, Target.Type);
            CsProjectUtilities.UpdateUnrealSharpImports(command, Generated);
            arguments.Add("-p:UEGeneratedGlue=" + string.Join("%3B", Generated));
        }
        foreach (string Argument in options.UserParams)
        {
            arguments.Add(Argument);
        }
        BuildSolution.RunSingleBuild(projectFile, "publish", options.BuildConfiguration.GetDotNetBuildConfiguration(), arguments);

        using JsonDocument Graph = JsonDocument.Parse(File.ReadAllBytes(Results));
        JsonElement Items = Graph.RootElement.GetProperty("Items");
        IEnumerable<string> Paths(string item) => Items.GetProperty(item).EnumerateArray().Select(entry => entry.GetProperty("FullPath").GetString()!);
        StringComparer Comparer = OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
        var Glue = Paths("GlueAssembly").Union(Paths("GameGlueAssembly"), Comparer).ToList();
        var Modules = Paths("UnrealSharpModuleCandidate").Except(Glue, Comparer)
            .Select(AssemblyUtilities.ReadInfo).Where(info => info.IsModule).ToList();
        AssemblyUtilities.EmitLoadOrder(Glue, output, new LoadOrderOptions
        {
            Collectible = false, Priority = LoadOrderUtilities.GlueLoadOrderPriority
        }, LoadOrderUtilities.GlueLoadOrderName);
        AssemblyUtilities.EmitLoadOrder(Modules, output, new LoadOrderOptions
        {
            Collectible = false, Priority = LoadOrderUtilities.UserLoadOrderPriority
        }, LoadOrderUtilities.UserLoadOrderName);
    }
}
