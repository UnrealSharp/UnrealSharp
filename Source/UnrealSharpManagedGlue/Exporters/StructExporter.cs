using EpicGames.UHT.Types;
using System.Collections.Generic;
using System.Text;
using UnrealSharpManagedGlue.Attributes;
using UnrealSharpManagedGlue.PropertyTranslators;
using UnrealSharpManagedGlue.SourceGeneration;
using UnrealSharpManagedGlue.Utilities;
using UnrealSharpManagedGlue.Tooltip;

namespace UnrealSharpManagedGlue.Exporters;

public static class StructExporter
{
    public static void ExportStruct(UhtScriptStruct structObj, bool isManualExport)
    {
        GeneratorStringBuilder stringBuilder = new();
        List<UhtProperty> exportedProperties = new();
        Dictionary<UhtProperty, GetterSetterPair> getSetBackedProperties = new();
        List<UhtStruct> inheritanceHierarchy = new();
        UhtStruct? currentStruct = structObj;
        
        while (currentStruct is not null)
        {
            inheritanceHierarchy.Add(currentStruct);
            currentStruct = currentStruct.SuperStruct;
        }

        inheritanceHierarchy.Reverse();
        foreach (UhtStruct inheritance in inheritanceHierarchy)
        {
            inheritance.GetExportedProperties(exportedProperties, getSetBackedProperties);
        }
        
        // Deduplicate the actual emitted member names. Parameter normalization
        // strips boolean prefixes without property collision resolution, so it
        // would incorrectly drop Foo beside bFoo even though GetPropertyName()
        // emits distinct members for them.
        List<string> propertyNames = new();
        for (int i = 0; i < exportedProperties.Count; i++)
        {
            UhtProperty property = exportedProperties[i];
            string scriptName = property.GetPropertyName();
            if (propertyNames.Contains(scriptName))
            {
                exportedProperties.RemoveAt(i);
                i--;
            }
            else
            {
                propertyNames.Add(scriptName);
            }
        }
        
        bool isReadOnly = structObj.HasMetadata("ReadOnly");
        bool useProperties = structObj.HasMetadata("UseProperties");
        bool isBlittable = structObj.IsStructBlittable();
        bool isCopyable = structObj.IsStructNativelyCopyable();
        bool isDestructible = structObj.IsStructNativelyDestructible();
        
        stringBuilder.StartGlueFile(structObj, isBlittable);
                
        stringBuilder.AppendTooltip(structObj);
        
        AttributeBuilder attributeBuilder = new AttributeBuilder(structObj);
        
        if (isBlittable || isManualExport)
        {
            attributeBuilder.AddIsBlittableAttribute();
            
            if (!structObj.HasAttribute("UserSpecifiedLayout"))
            {
                attributeBuilder.AddStructLayoutAttribute(System.Runtime.InteropServices.LayoutKind.Sequential);
            }
        }
        
        attributeBuilder.Finish();
        stringBuilder.AppendLine(attributeBuilder.ToString());

        string structName = structObj.GetStructName();
        List<string>? csInterfaces = null;

        if (isBlittable || !isManualExport) 
        { 
            csInterfaces = new List<string> { $"MarshalledStruct<{structName}>" };
            
            if (isDestructible) 
            {
                csInterfaces.Add("IDisposable");
            }
        }

        stringBuilder.DeclareType(structObj,  "record struct", structName, csInterfaces: csInterfaces, modifiers: isReadOnly ? " readonly" : null);
        stringBuilder.AppendNativeTypePtr(structObj);

        if (isCopyable)
        {
            stringBuilder.AppendLine(isDestructible ? "private NativeStructHandle? NativeHandle;" : "private byte[]? Allocation;");
        }
        
        // For manual exports we just want to generate attributes
        if (!isManualExport)
        {
            List<string> reservedNames = GetReservedNames(exportedProperties);

            ExportStructProperties(structObj, stringBuilder, exportedProperties, isBlittable, reservedNames, isReadOnly, useProperties);
        }

        if (!isManualExport && structObj.CanSupportConstructor(exportedProperties))
        {
            ExportConstructor(structObj, structName, stringBuilder, exportedProperties);
        }

        if (isBlittable)
        {
            StaticConstructorUtilities.ExportStaticConstructor(stringBuilder, structObj, 
                new List<UhtProperty>(), 
                new List<UhtFunction>(),
                new Dictionary<string, GetterSetterPair>(),
                new Dictionary<UhtProperty, GetterSetterPair>(),
                new List<UhtFunction>(), 
                true);
            
            stringBuilder.AppendLine();
            stringBuilder.AppendLine($"public static {structName} FromNative(IntPtr buffer) => BlittableMarshaller<{structName}>.FromNative(buffer, 0);");
            stringBuilder.AppendLine();
            stringBuilder.AppendLine($"public void ToNative(IntPtr buffer) => BlittableMarshaller<{structName}>.ToNative(buffer, 0, this);");
        }
        else if (!isManualExport)
        {
            stringBuilder.AppendLine();
            StaticConstructorUtilities.ExportStaticConstructor(stringBuilder, structObj, exportedProperties, 
                new List<UhtFunction>(), 
                new Dictionary<string, GetterSetterPair>(), 
                new Dictionary<UhtProperty, GetterSetterPair>(),
                new List<UhtFunction>());
            
            stringBuilder.AppendLine();
            ExportMirrorStructMarshalling(stringBuilder, structObj, exportedProperties);

            if (isDestructible) 
            {
                stringBuilder.AppendLine();
                stringBuilder.AppendLine("public void Dispose()");
                stringBuilder.OpenBrace();
                stringBuilder.AppendLine("NativeHandle?.Dispose();");
                stringBuilder.CloseBrace();
            }
        }
        
        if (structObj.CanSupportArithmetic(exportedProperties))
        {
            ExportStructArithmetic(structName, stringBuilder, exportedProperties);
        }

        stringBuilder.CloseBrace();

        if (!isBlittable && !isManualExport)
        {
            ExportStructMarshaller(stringBuilder, structObj);
        }
        
        stringBuilder.EndGlueFile(structName, marshalMethod: isBlittable || !isManualExport ? "ToNative" : null);
        FileExporter.SaveGlueToDisk(structObj, stringBuilder);
    }

    public static void ExportConstructor(UhtStruct structObj, string structName, GeneratorStringBuilder stringBuilder, List<UhtProperty> exportedProperties)
    {
        stringBuilder.AppendLine();
        stringBuilder.Append($"public {structName}(");
        for (int i = 0; i < exportedProperties.Count; i++)
        {
            UhtProperty property = exportedProperties[i];
            string scriptName = property.GetPropertyName();
            PropertyTranslator translator = property.GetTranslator()!;

            translator.ExportConstructorParameter(stringBuilder, property, scriptName);
            if (i < exportedProperties.Count - 1)
            {
                stringBuilder.Append(", ");
            }
        }
        stringBuilder.Append(")");
        stringBuilder.OpenBrace();
        for (int i = 0; i < exportedProperties.Count; i++)
        {
            UhtProperty property = exportedProperties[i];
            string scriptName = property.GetPropertyName();
            stringBuilder.AppendLine($"this.{scriptName} = {scriptName};");
        }
        stringBuilder.CloseBrace();
    }

    public static void ExportStructArithmetic(string structName, GeneratorStringBuilder stringBuilder, List<UhtProperty> exportedProperties)
    {
        // Addition operator
        stringBuilder.AppendLine();
        stringBuilder.AppendLine($"public static {structName} operator +({structName} lhs, {structName} rhs)");
        stringBuilder.OpenBrace();
        stringBuilder.AppendLine($"return new {structName}");
        stringBuilder.OpenBrace();
        stringBuilder.AppendLine();
        for (int i = 0; i < exportedProperties.Count; i++)
        {
            UhtProperty property = exportedProperties[i];
            PropertyTranslator translator = property.GetTranslator()!;

            translator.ExportPropertyArithmetic(stringBuilder, property, ArithmeticKind.Add);

            if (i < exportedProperties.Count - 1)
            {
                stringBuilder.Append(", ");
                stringBuilder.AppendLine();
            }
        }
        stringBuilder.UnIndent();
        stringBuilder.AppendLine("};");
        stringBuilder.CloseBrace();

        // Subtraction operator
        stringBuilder.AppendLine();
        stringBuilder.AppendLine($"public static {structName} operator -({structName} lhs, {structName} rhs)");
        stringBuilder.OpenBrace();
        stringBuilder.AppendLine($"return new {structName}");
        stringBuilder.OpenBrace();
        stringBuilder.AppendLine();
        for (int i = 0; i < exportedProperties.Count; i++)
        {
            UhtProperty property = exportedProperties[i];
            PropertyTranslator translator = property.GetTranslator()!;

            translator.ExportPropertyArithmetic(stringBuilder, property, ArithmeticKind.Subtract);

            if (i < exportedProperties.Count - 1)
            {
                stringBuilder.Append(", ");
                stringBuilder.AppendLine();
            }
        }
        stringBuilder.UnIndent();
        stringBuilder.AppendLine("};");
        stringBuilder.CloseBrace();

        // Multiplication operator
        stringBuilder.AppendLine();
        stringBuilder.AppendLine($"public static {structName} operator *({structName} lhs, {structName} rhs)");
        stringBuilder.OpenBrace();
        stringBuilder.AppendLine($"return new {structName}");
        stringBuilder.OpenBrace();
        stringBuilder.AppendLine();
        for (int i = 0; i < exportedProperties.Count; i++)
        {
            UhtProperty property = exportedProperties[i];
            PropertyTranslator translator = property.GetTranslator()!;

            translator.ExportPropertyArithmetic(stringBuilder, property, ArithmeticKind.Multiply);

            if (i < exportedProperties.Count - 1)
            {
                stringBuilder.Append(", ");
                stringBuilder.AppendLine();
            }
        }
        stringBuilder.UnIndent();
        stringBuilder.AppendLine("};");
        stringBuilder.CloseBrace();

        // Division operator
        stringBuilder.AppendLine();
        stringBuilder.AppendLine($"public static {structName} operator /({structName} lhs, {structName} rhs)");
        stringBuilder.OpenBrace();
        stringBuilder.AppendLine($"return new {structName}");
        stringBuilder.OpenBrace();
        stringBuilder.AppendLine();
        
        for (int i = 0; i < exportedProperties.Count; i++)
        {
            UhtProperty property = exportedProperties[i];
            PropertyTranslator translator = property.GetTranslator()!;

            translator.ExportPropertyArithmetic(stringBuilder, property, ArithmeticKind.Divide);

            if (i >= exportedProperties.Count - 1)
            {
                continue;
            }
            
            stringBuilder.Append(", ");
            stringBuilder.AppendLine();
        }
        
        stringBuilder.UnIndent();
        stringBuilder.AppendLine("};");
        stringBuilder.CloseBrace();

        // Modulo operator
        stringBuilder.AppendLine();
        stringBuilder.AppendLine($"public static {structName} operator %({structName} lhs, {structName} rhs)");
        stringBuilder.OpenBrace();
        stringBuilder.AppendLine($"return new {structName}");
        stringBuilder.OpenBrace();
        stringBuilder.AppendLine();
        for (int i = 0; i < exportedProperties.Count; i++)
        {
            UhtProperty property = exportedProperties[i];
            PropertyTranslator translator = property.GetTranslator()!;

            translator.ExportPropertyArithmetic(stringBuilder, property, ArithmeticKind.Modulo);

            if (i < exportedProperties.Count - 1)
            {
                stringBuilder.Append(", ");
                stringBuilder.AppendLine();
            }
        }
        stringBuilder.UnIndent();
        stringBuilder.AppendLine("};");
        stringBuilder.CloseBrace();
    }
	
    public static void ExportStructProperties(UhtStruct structObj, GeneratorStringBuilder stringBuilder, List<UhtProperty> exportedProperties, bool suppressOffsets, List<string> reservedNames, bool isReadOnly, bool useProperties)
    {
        foreach (UhtProperty property in exportedProperties)
        {
            PropertyTranslator translator = property.GetTranslator()!;
            translator.ExportMirrorProperty(structObj, stringBuilder, property, suppressOffsets, reservedNames, isReadOnly, useProperties);
        }
    }
    
    public static List<string> GetReservedNames(List<UhtProperty> properties)
    {
        List<string> reservedNames = new();
        foreach (UhtProperty property in properties)
        {
            if (reservedNames.Contains(property.SourceName))
            {
                continue;
            }
            reservedNames.Add(property.SourceName);
        }
        return reservedNames;
    }

    public static void ExportStructMarshaller(GeneratorStringBuilder builder, UhtScriptStruct structObj)
    {
        string structName = structObj.GetStructName();
        
        builder.AppendLine();
        builder.AppendLine($"public static class {structName}Marshaller");
        builder.OpenBrace();
        
        builder.AppendLine($"public static {structName} FromNative(IntPtr nativeBuffer, int arrayIndex)");
        builder.OpenBrace();
        builder.AppendLine($"return new {structName}(nativeBuffer + (arrayIndex * GetNativeDataSize()));");
        builder.CloseBrace();
        
        builder.AppendLine();
        builder.AppendLine($"public static void ToNative(IntPtr nativeBuffer, int arrayIndex, {structName} obj)");
        builder.OpenBrace();
        builder.AppendLine($"obj.ToNative(nativeBuffer + (arrayIndex * GetNativeDataSize()));");
        builder.CloseBrace();

        builder.AppendLine();
        builder.AppendLine($"public static int GetNativeDataSize()");
        builder.OpenBrace();
        builder.AppendLine($"return {structName}.NativeDataSize;");
        builder.CloseBrace();
        builder.CloseBrace();
    }

    public static void ExportMirrorStructMarshalling(GeneratorStringBuilder builder, UhtScriptStruct structObj, List<UhtProperty> properties)
    {
        string structName = structObj.GetStructName();
        bool isCopyable = structObj.IsStructNativelyCopyable();
        bool isDestructible = structObj.IsStructNativelyDestructible();
        
        if (isCopyable)
        {
            builder.AppendLine();
            builder.AppendLine($"public {structName}()");
            builder.OpenBrace();
            builder.AppendLine(isDestructible
                ? "NativeHandle = new NativeStructHandle(NativeClassPtr);"
                : "Allocation = new byte[NativeDataSize];");
            builder.CloseBrace();
        }

        builder.AppendLine();
        builder.AppendLine("[System.Diagnostics.CodeAnalysis.SetsRequiredMembers]");
        builder.AppendLine($"public {structName}(IntPtr InNativeStruct)");
        builder.OpenBrace();
        builder.BeginUnsafeBlock();

        if (isCopyable)
        {
            if (isDestructible)
            {
                builder.AppendLine("NativeHandle = new NativeStructHandle(NativeClassPtr);");
                builder.AppendLine("fixed (NativeStructHandleData* StructDataPointer = &NativeHandle.Data)");
                builder.OpenBrace();
                builder.AppendLine($"IntPtr AllocationPointer = {ExporterCallbacks.Bind_UScriptStruct}.CallGetStructLocation(StructDataPointer, NativeClassPtr);");
            }
            else
            {
                builder.AppendLine("Allocation = new byte[NativeDataSize];");
                builder.AppendLine("fixed (byte* AllocationPointer = Allocation)");
                builder.OpenBrace();
            }
            
            builder.AppendLine($"{ExporterCallbacks.Bind_UScriptStruct}.CallNativeCopy(NativeClassPtr, InNativeStruct, (nint) AllocationPointer);");
            builder.CloseBrace();
        }
        else
        {
            foreach (UhtProperty property in properties)
            {
                PropertyTranslator translator = property.GetTranslator()!;
                string scriptName = property.GetPropertyName();
                string assignmentOrReturn = $"{scriptName} =";
                string offsetName = $"{property.SourceName}_Offset";
                builder.TryAddWithEditor(property);
                translator.ExportFromNative(builder, property, property.SourceName, assignmentOrReturn, "InNativeStruct", offsetName, false, false);
                builder.TryEndWithEditor(property);
            }
        }

        builder.EndUnsafeBlock();
        builder.CloseBrace();
        
        builder.AppendLine();
        builder.AppendLine($"public static {structName} FromNative(IntPtr buffer) => new {structName}(buffer);");
        
        builder.AppendLine();
        builder.AppendLine("public void ToNative(IntPtr buffer)");
        builder.OpenBrace();
        builder.BeginUnsafeBlock();
        
        if (structObj.IsStructNativelyCopyable())
        {
            if (structObj.IsStructNativelyDestructible())
            {
                builder.AppendLine("if (NativeHandle is null)");
                builder.OpenBrace();
                builder.AppendLine("NativeHandle = new NativeStructHandle(NativeClassPtr);");
                builder.CloseBrace();
                builder.AppendLine();
                builder.AppendLine("fixed (NativeStructHandleData* StructDataPointer = &NativeHandle.Data)");
                builder.OpenBrace();
                builder.AppendLine($"IntPtr AllocationPointer = {ExporterCallbacks.Bind_UScriptStruct}.CallGetStructLocation(StructDataPointer, NativeClassPtr);");
            }
            else
            {
                builder.AppendLine("if (Allocation is null)");
                builder.OpenBrace();
                builder.AppendLine("Allocation = new byte[NativeDataSize];");
                builder.AppendLine();
                builder.CloseBrace();
                builder.AppendLine("fixed (byte* AllocationPointer = Allocation)");
                builder.OpenBrace();
            }
            
            builder.AppendLine($"{ExporterCallbacks.Bind_UScriptStruct}.CallNativeCopy(NativeClassPtr, (nint) AllocationPointer, buffer);");
            builder.CloseBrace();
        }
        else
        {
            foreach (UhtProperty property in properties)
            {
                PropertyTranslator translator = property.GetTranslator()!;
                string scriptName = property.GetPropertyName();
                string offsetName = $"{property.SourceName}_Offset";
                builder.TryAddWithEditor(property);
                translator.ExportToNative(builder, property, property.SourceName, "buffer", offsetName, scriptName, false);
                builder.TryEndWithEditor(property);
            }
        }

        builder.EndUnsafeBlock();
        builder.CloseBrace();
    }
}
