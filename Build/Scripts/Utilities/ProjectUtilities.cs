using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Xml;
using AutomationTool;
using EpicGames.Core;
using UnrealBuildBase;
using UnrealBuildTool;

namespace UnrealSharp.Automation.Utilities;

public static class ProjectUtilities
{
    public static string GetProjectName(this BuildCommand buildCommand)
    {
        FileReference Project = buildCommand.GetUProjectFile();
        return Path.GetFileNameWithoutExtension(Project.FullName);
    }
    
    public static string GetScriptFolder(this BuildCommand buildCommand, string rootFolder)
    {
        return Path.Combine(rootFolder, buildCommand.GetScriptDirectoryName());
    }
    
    public static string GetProjectScriptFolder(this BuildCommand buildCommand)
    {
        string ProjectRoot = buildCommand.GetProjectRootFolder();
        return buildCommand.GetScriptFolder(ProjectRoot);
    }
    
    public static bool IsEditorOnlyProject(string csprojPath)
    {
        XmlDocument Doc = new XmlDocument();
        Doc.Load(csprojPath);

        foreach (XmlElement PropertyGroup in Doc.DocumentElement!.SelectNodes("PropertyGroup")!.OfType<XmlElement>())
        {
            XmlElement? Marker = PropertyGroup["IsEditorOnly"];
            if (Marker != null && string.Equals(Marker.InnerText.Trim(), "true", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }
        return false;
    }

    public static List<FileReference> GetUnrealProjectAndPluginFiles(this BuildCommand buildCommand)
    {
        return GetUnrealProjectAndPluginFiles(buildCommand, ManagedBuildTarget.FromCommand(buildCommand));
    }

    internal static List<FileReference> GetUnrealProjectAndPluginFiles(this BuildCommand buildCommand, ManagedBuildTarget target)
    {
        return buildCommand.GetPluginSelection(target).Active;
    }

    internal static (List<FileReference> Active, List<FileReference> Inactive) GetPluginSelection(this BuildCommand command, ManagedBuildTarget target)
    {
        FileReference Project = command.GetUProjectFile();
        ProjectDescriptor Descriptor = ProjectDescriptor.FromFile(Project);
        var Available = ReadAvailablePlugins(Project, Descriptor);
        var Enabled = GetEnabledPlugins(Available, Descriptor, target);
        var Active = new List<FileReference> { Project };
        var Inactive = new List<FileReference>();
        foreach (PluginInfo Plugin in Available.Values)
        {
            (Enabled.Contains(Plugin.Name) ? Active : Inactive).Add(Plugin.File);
        }
        return (Active, Inactive);
    }

    public static List<FileInfo> GetUnrealSharpProjectFiles(this BuildCommand buildCommand, string folder)
    {
        return GetUnrealSharpProjectFiles(buildCommand, folder, ManagedBuildTarget.FromCommand(buildCommand));
    }

    internal static List<FileInfo> GetUnrealSharpProjectFiles(this BuildCommand buildCommand, string folder, ManagedBuildTarget target)
    {
        List<FileReference> ProjectAndPluginFiles = GetUnrealProjectAndPluginFiles(buildCommand, target);
        return GetProjects(ProjectAndPluginFiles, folder);
    }

    internal static IEnumerable<FileReference> GetProjectAndAvailablePlugins(this BuildCommand command)
    {
        FileReference Project = command.GetUProjectFile();
        return ReadAvailablePlugins(Project, ProjectDescriptor.FromFile(Project)).Values.Select(plugin => plugin.File).Append(Project);
    }

    internal static List<FileInfo> GetProjects(IEnumerable<FileReference> descriptors, string folder)
    {
        List<FileInfo> UnrealSharpProjectFiles = new List<FileInfo>();
        
        foreach (FileReference ProjectFile in descriptors)
        {
            string ProjectScriptFolder = Path.Combine(ProjectFile.Directory.FullName, folder);

            if (!Directory.Exists(ProjectScriptFolder))
            {
                continue;
            }
            
            IEnumerable<FileInfo> ScriptFiles = GetManagedProjectsInDirectory(new DirectoryInfo(ProjectScriptFolder));
            UnrealSharpProjectFiles.AddRange(ScriptFiles);
        }
        
        return UnrealSharpProjectFiles;
    }
    
    internal static List<string> GetGlueProjectPaths(IEnumerable<FileReference> descriptors, TargetType target)
    {
        return descriptors.Select(file => PathUtilities.GetUhtGeneratedOutputPath(file.Directory.FullName, target))
            .Where(Directory.Exists)
            .SelectMany(path => Directory.EnumerateFiles(path, "*.csproj", SearchOption.AllDirectories))
            .Where(path => target == TargetType.Editor || !IsEditorOnlyProject(path))
            .ToList();
    }
    
    public static List<FileInfo> GetManagedProjectFiles(this BuildCommand buildCommand)
    {
        return GetUnrealSharpProjectFiles(buildCommand, buildCommand.GetScriptDirectoryName());
    }

    internal static List<FileInfo> GetManagedProjectFiles(this BuildCommand buildCommand, ManagedBuildTarget target)
    {
        return GetUnrealSharpProjectFiles(buildCommand, buildCommand.GetScriptDirectoryName(), target);
    }

    internal static IEnumerable<FileInfo> GetModuleProjects(this BuildCommand command, ManagedBuildTarget target)
    {
        string PackageProjectPath = PackageProjectUtilities.GetPath(command);
        return command.GetManagedProjectFiles(target)
            .Where(project => !project.FullName.Equals(PackageProjectPath, StringComparison.OrdinalIgnoreCase));
    }
    
    private static IEnumerable<FileInfo> GetManagedProjectsInDirectory(DirectoryInfo folder)
    {
        IEnumerable<FileInfo> CsprojFiles = folder.EnumerateFiles("*.csproj", SearchOption.AllDirectories);
        IEnumerable<FileInfo> FsprojFiles = folder.EnumerateFiles("*.fsproj", SearchOption.AllDirectories);
        return CsprojFiles.Concat(FsprojFiles);
    }
    
    public static FileReference GetUnrealSharpUPlugin(this BuildCommand command)
    {
        FileReference Project = command.GetUProjectFile();
        ProjectDescriptor Descriptor = ProjectDescriptor.FromFile(Project);
        Dictionary<string, PluginInfo> AvailablePlugins = ReadAvailablePlugins(Project, Descriptor);

        if (!AvailablePlugins.TryGetValue("UnrealSharp", out PluginInfo? UnrealSharpPlugin))
        {
            throw new Exception("Failed to find UnrealSharp.uplugin in the project plugins folder. Make sure UnrealSharp is properly installed and added to your project.");
        }
        
        return UnrealSharpPlugin.File;
    }

    public static FileReference GetUProjectFile(this BuildCommand command)
    {
        string ProjectPath = command.ParseRequiredStringParam("Project");
        
        if (!File.Exists(ProjectPath))
        {
            throw new FileNotFoundException($"UProject file not found at path: {ProjectPath}");
        }
        
        return new FileReference(ProjectPath);
    }
    
    public static bool ContainsUPluginOrUProjectFile(string folder)
    {
        if (!Directory.Exists(folder))
        {
            return false;
        }

        foreach (string FilePath in Directory.EnumerateFiles(folder, "*.*", SearchOption.TopDirectoryOnly))
        {
            string Extension = Path.GetExtension(FilePath);
            
            if (Extension.Equals(".uplugin", StringComparison.OrdinalIgnoreCase) || Extension.Equals(".uproject", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }
    private static HashSet<string> GetEnabledPlugins(Dictionary<string, PluginInfo> AvailablePlugins, ProjectDescriptor Descriptor, ManagedBuildTarget target)
    {
        HashSet<string> EnabledPlugins = new(StringComparer.OrdinalIgnoreCase);
        Queue<PluginInfo> PendingPlugins = new(AvailablePlugins.Values.Where(plugin =>
            Plugins.IsPluginEnabledForTarget(plugin, Descriptor, target.Platform, target.Configuration, target.Type)));

        while (PendingPlugins.TryDequeue(out PluginInfo? Plugin))
        {
            if (!EnabledPlugins.Add(Plugin.Name) || Plugin.Descriptor.Plugins == null)
            {
                continue;
            }

            foreach (PluginReferenceDescriptor Reference in Plugin.Descriptor.Plugins)
            {
                if (!IsDependencyEnabled(Reference, Descriptor, target))
                {
                    continue;
                }

                if (!AvailablePlugins.TryGetValue(Reference.Name, out PluginInfo? Dependency))
                {
                    if (!Reference.bOptional)
                    {
                        throw new AutomationException($"Required plugin '{Reference.Name}' referenced by '{Plugin.Name}' was not found.");
                    }
                    continue;
                }

                if (Dependency.Descriptor.SupportsTargetPlatform(target.Platform))
                {
                    PendingPlugins.Enqueue(Dependency);
                }
            }
        }

        return EnabledPlugins;
    }

    private static Dictionary<string, PluginInfo> ReadAvailablePlugins(FileReference project, ProjectDescriptor descriptor)
    {
        return Plugins.ToFilteredDictionary(
                Plugins.ReadAvailablePlugins(Unreal.EngineDirectory, project.Directory, descriptor.AdditionalPluginDirectories))
            .ToDictionary(pair => pair.Key, pair => pair.Value.ChoiceVersion!, StringComparer.OrdinalIgnoreCase);
    }

    private static bool IsDependencyEnabled(PluginReferenceDescriptor reference, ProjectDescriptor descriptor, ManagedBuildTarget target)
    {
        PluginReferenceDescriptor? ProjectReference = descriptor.Plugins?.FirstOrDefault(projectReference =>
            string.Equals(projectReference.Name, reference.Name, StringComparison.OrdinalIgnoreCase));
        return target.IsReferenceEnabled(reference)
            && (ProjectReference == null || target.IsReferenceEnabled(ProjectReference));
    }
}

internal sealed record ManagedBuildTarget(
    UnrealTargetPlatform Platform,
    TargetType Type,
    UnrealTargetConfiguration Configuration)
{
    public static ManagedBuildTarget FromCommand(BuildCommand command)
    {
        string Platform = command.ParseParamValue("TargetPlatform", BuildHostPlatform.Current.Platform.ToString());
        string Type = command.ParseParamValue("TargetType", command.ParseParamValue("UETargetType", "Editor"));
        string Configuration = command.ParseParamValue("TargetConfiguration", command.ParseParamValue("UEBuildConfig", "Development"));
        return new ManagedBuildTarget(UnrealTargetPlatform.Parse(Platform),
            Enum.Parse<TargetType>(Type, true), Enum.Parse<UnrealTargetConfiguration>(Configuration, true));
    }

    public bool IsReferenceEnabled(PluginReferenceDescriptor reference)
    {
        return reference.IsEnabledForPlatform(Platform)
            && reference.IsEnabledForTargetConfiguration(Configuration)
            && reference.IsEnabledForTarget(Type);
    }
}
