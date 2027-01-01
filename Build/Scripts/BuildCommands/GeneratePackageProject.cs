using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security;
using System.Xml.Linq;
using AutomationTool;
using UnrealSharp.Automation.Utilities;

namespace UnrealSharp.Automation.BuildCommands;

[Help("Creates the UnrealSharp package project.")]
public class GeneratePackageProject : BuildCommand
{
    private const string TargetsFilename = "UnrealSharp.Package.targets";

    public override void ExecuteBuild()
    {
        Create(this);
        CommandUtilities.RunCommand(nameof(GenerateUserSolution), this);
    }

    private static void Create(BuildCommand command)
    {
        string FilePath = PackageProjectUtilities.GetPath(command);
        if (File.Exists(FilePath))
        {
            return;
        }

        string DirectoryPath = Path.GetDirectoryName(FilePath)!;
        string Targets = Path.Combine(command.GetUnrealSharpRootFolder(), TargetsFilename);
        var Projects = ProjectUtilities.GetProjects(command.GetProjectAndAvailablePlugins(), command.GetScriptDirectoryName());
        var References = new XElement("ItemGroup", Projects.OrderBy(file => file.FullName, StringComparer.Ordinal)
            .Select(file => CreateReference(DirectoryPath, file.FullName, ProjectUtilities.IsEditorOnlyProject(file.FullName))));

        TemplateUtilities.WriteTemplateToFile(command, "Package", Path.GetFileNameWithoutExtension(FilePath), "csproj",
            DirectoryPath, new Dictionary<string, string>
            {
                ["DOTNET_VERSION"] = DotNetUtilities.Version,
                ["PROJECT_REFERENCES"] = References.ToString().Replace("\n", "\n  "),
                ["PACKAGE_TARGETS"] = SecurityElement.Escape(CsProjectUtilities.GetRelativePath(DirectoryPath, Targets))
            });
        LoggerUtilities.LogUnrealSharpInfo($"Created package project '{FilePath}'.");
    }

    internal static void AddProject(BuildCommand command, string projectPath, bool editorOnly)
    {
        string PackageFile = PackageProjectUtilities.GetPath(command);
        if (!File.Exists(PackageFile))
        {
            Create(command);
            return;
        }

        string DirectoryPath = Path.GetDirectoryName(PackageFile)!;
        XDocument Document = XDocument.Load(PackageFile, LoadOptions.PreserveWhitespace);
        XElement? Import = Document.Root!.Elements("Import").FirstOrDefault(element =>
            ((string?)element.Attribute("Project"))?.EndsWith(TargetsFilename, StringComparison.OrdinalIgnoreCase) == true);
        if (Import == null)
        {
            return;
        }

        XElement Reference = CreateReference(DirectoryPath, projectPath, editorOnly);
        string Include = ((string)Reference.Attribute("Include")!).Replace('\\', '/');
        if (Document.Descendants("ProjectReference").Any(element =>
                string.Equals(((string?)element.Attribute("Include"))?.Replace('\\', '/'), Include, StringComparison.OrdinalIgnoreCase)))
        {
            return;
        }

        Import.AddBeforeSelf(new XElement("ItemGroup", "\n    ", Reference, "\n  "), "\n  ");
        Document.Save(PackageFile, SaveOptions.DisableFormatting);
    }

    private static XElement CreateReference(string directory, string projectPath, bool editorOnly)
    {
        var Reference = new XElement("ProjectReference", new XAttribute("Include", CsProjectUtilities.GetRelativePath(directory, projectPath)));
        if (editorOnly)
        {
            Reference.SetAttributeValue("Condition", "'$(UETargetType)' == 'Editor'");
        }
        return Reference;
    }
}
