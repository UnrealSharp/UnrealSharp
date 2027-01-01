using System;
using System.Collections.Generic;
using System.IO;
using EpicGames.Core;
using EpicGames.UHT.Types;
using UnrealSharpManagedGlue.Model;
using UnrealSharpManagedGlue.PropertyTranslators;
using UnrealSharpManagedGlue.SourceGeneration;
using UnrealSharpManagedGlue.Utilities;

namespace UnrealSharpManagedGlue.Exporters;

public static class PackageExporter
{
    public static void ExportPackages()
    {
        foreach (ModuleInfo moduleInfo in ModuleUtilities.PackageToModuleInfo.Values)
        {
            ExportPackage(moduleInfo.Module);
        }
        
        TaskManager.WaitForTasks();
        if (GeneratorStatics.Factory.Session.HasErrors)
        {
            throw new InvalidOperationException("UnrealSharp export tasks failed.");
        }
    }
    
    private static void ExportPackage(UhtPackage package)
    {
        string packageName = package.GetModuleShortName();
        string generatedPath = package.GetPackageOutputDirectory();
        bool generatedGlueFolderExists = Directory.Exists(generatedPath);
        var registrations = new SortedSet<string>(StringComparer.Ordinal);

        int childrenCount = package.Children.Count;
        UhtHeaderFile[] processedHeaders = new UhtHeaderFile[childrenCount];
        
        for (int i = 0; i < childrenCount; i++)
        {
            UhtType child = package.Children[i];
            processedHeaders[i] = child.HeaderFile;
            // Apply exclusions before both export and unchanged-file bookkeeping so
            // cached fixture bindings are removed without hiding reusable test APIs.
            if (UnrealSharpSettingsUtilities.IsHeaderExcluded(child.HeaderFile.FilePath))
            {
                continue;
            }
            bool hasChanged = !generatedGlueFolderExists || PackageHeadersTracker.HasHeaderFileChanged(packageName, child.HeaderFile);
            ProcessType(child);

            foreach (UhtType type in child.Children)
            {
                ProcessType(type);
            }

            void ProcessType(UhtType type)
            {
                Action? export = GetExporter(type);
                if (export == null)
                {
                    return;
                }
                registrations.Add(type is UhtFunction function
                    ? DelegateBasePropertyTranslator.GetDelegateName(function) : type.GetStructName());
                if (hasChanged)
                {
                    TaskManager.StartTask(_ => export());
                }
                else
                {
                    FileExporter.AddUnchangedType(type);
                }
            }
        }

        if (registrations.Count > 0)
        {
            using GeneratorStringBuilder builder = new();
            builder.BeginNamespace(package);
            builder.AppendLine("internal static partial class NativeBindingRegistration");
            builder.OpenBrace();
            builder.AppendLine("#pragma warning disable CA2255");
            builder.AppendLine("[global::System.Runtime.CompilerServices.ModuleInitializer]");
            builder.AppendLine("#pragma warning restore CA2255");
            builder.AppendLine("internal static void Initialize() => global::UnrealSharp.Core.NativeTypeRegistry.RegisterBindings(Register);");
            builder.AppendLine("private static void Register()");
            builder.OpenBrace();
            foreach (string name in registrations)
            {
                builder.AppendLine($"Register_{name}();");
            }
            builder.CloseBrace();
            builder.CloseBrace();
            builder.EndNamespace();
            FileExporter.SaveGlueToDisk(package, generatedPath, "NativeBindingRegistration", builder.ToString());
        }

        PackageHeadersTracker.RecordPackageHeadersWriteTime(packageName, processedHeaders);
    }

    private static Action? GetExporter(UhtType type)
    {
        SpecialStructInfo specialStructs = PropertyTranslatorManager.SpecialTypeInfo.Structs;

        if (type.CanSkipType() || specialStructs.SkippedTypes.Contains(type.SourceName))
        {
            return null;
        }

        bool isManualExport = specialStructs.BlittableTypes.ContainsKey(type.SourceName);
        Action? exportAction = null;

        if (type is UhtClass classObj)
        {
            if (classObj.HasAllFlags(EClassFlags.Interface))
            {
                // Prefer the reflected root, keeping the native root as a fallback for
                // older UHT versions and configurations that exclude the reflected root.
                if (classObj.ClassType is UhtClassType.Interface ||
                    (type == GeneratorStatics.Factory.Session.IInterface && !CanExportReflectedRootInterface(specialStructs)))
                {
                    exportAction = () => InterfaceExporter.ExportInterface(classObj);
                }
            }
            else
            {
                exportAction = () => ClassExporter.ExportClass(classObj, isManualExport);
            }
        }
        else if (type is UhtEnum enumObj)
        {
            if (isManualExport)
            {
                return null;
            }
            
            exportAction = () => EnumExporter.ExportEnum(enumObj);
        }
        else if (type is UhtScriptStruct structObj)
        {
            bool isBlittable = specialStructs.BlittableTypes.TryGetValue(structObj.SourceName, out BlittableStructInfo info) && info.ManagedType is not null;
            exportAction = () => StructExporter.ExportStruct(structObj, isBlittable);
        }
        else if (IsDelegateType(type))
        {
            UhtFunction delegateFunction = (UhtFunction)type;
            bool hasSupportedReturnValue = delegateFunction.ReturnProperty == null || !delegateFunction.HasAllFlags(EFunctionFlags.MulticastDelegate);
            if (!isManualExport && hasSupportedReturnValue && delegateFunction.CanExportParameters())
            {
                exportAction = () => DelegateExporter.ExportDelegate(delegateFunction);
            }
        }

        return exportAction;
    }

    private static bool CanExportReflectedRootInterface(SpecialStructInfo specialStructs)
    {
        UhtClass rootInterface = GeneratorStatics.Factory.Session.UInterface;
        return rootInterface.ClassType is UhtClassType.Interface &&
               !rootInterface.CanSkipType() &&
               !specialStructs.SkippedTypes.Contains(rootInterface.SourceName);
    }

    private static bool IsDelegateType(UhtType type)
    {
        return type.EngineType == UhtEngineType.Delegate 
#if UE_5_7_OR_LATER
               || type.EngineType == UhtEngineType.SparseDelegate
#endif
               ;
    }
}
