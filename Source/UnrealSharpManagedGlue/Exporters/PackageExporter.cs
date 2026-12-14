using System;
using System.Collections.Generic;
using System.IO;
using EpicGames.Core;
using EpicGames.UHT.Types;
using UnrealSharpManagedGlue.Model;
using UnrealSharpManagedGlue.PropertyTranslators;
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
            Action<UhtType> processAction = hasChanged ? ExportType : FileExporter.AddUnchangedType;

            processAction(child);

            foreach (UhtType type in child.Children)
            {
                processAction(type);
            }
            
        }
        
        PackageHeadersTracker.RecordPackageHeadersWriteTime(packageName, processedHeaders);
    }

    private static void ExportType(UhtType type)
    {
        SpecialStructInfo specialStructs = PropertyTranslatorManager.SpecialTypeInfo.Structs;

        if (type.CanSkipType() || specialStructs.SkippedTypes.Contains(type.SourceName))
        {
            return;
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
                return;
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

        if (exportAction != null)
        {
            TaskManager.StartTask(_ =>
            {
                using NameCollisionScope names = new();
                exportAction();
            });
        }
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
