using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using Microsoft.CodeAnalysis;
using Newtonsoft.Json;
using UnrealSharp.GlueGenerator.NativeTypes.Properties;

namespace UnrealSharp.GlueGenerator.NativeTypes;

[Flags]
public enum EFunctionFlags : ulong
{
    None = 0x00000000,
    Final = 0x00000001,
    RequiredAPI = 0x00000002,
    BlueprintAuthorityOnly = 0x00000004,
    BlueprintCosmetic = 0x00000008,
    Net = 0x00000040,
    NetReliable = 0x00000080,
    NetRequest = 0x00000100,
    Exec = 0x00000200,
    Native = 0x00000400,
    Event = 0x00000800,
    NetResponse = 0x00001000,
    Static = 0x00002000,
    NetMulticast = 0x00004000,
    MulticastDelegate = 0x00010000,
    Public = 0x00020000,
    Private = 0x00040000,
    Protected = 0x00080000,
    Delegate = 0x00100000,
    NetServer = 0x00200000,
    HasOutParms = 0x00400000,
    HasDefaults = 0x00800000,
    NetClient = 0x01000000,
    DLLImport = 0x02000000,
    BlueprintCallable = 0x04000000,
    BlueprintNativeEvent = 0x08000000,
    BlueprintPure = 0x10000000,
    EditorOnly = 0x20000000,
    Const = 0x40000000,
    NetValidate = 0x80000000,
};

[Inspector]
public abstract record UnrealFunctionBase : UnrealStruct
{
    public const string UFunctionAttributeName = "UFunctionAttribute";
    public const string UFunctionAttributeFullName = "UnrealSharp.Attributes." + UFunctionAttributeName;

    public const EFunctionFlags NetFunctionFlags =
        EFunctionFlags.NetServer | EFunctionFlags.NetClient | EFunctionFlags.NetMulticast;

    public UnrealProperty ReturnType;
    public EFunctionFlags FunctionFlags;

    protected bool IsNetworkFunction => (FunctionFlags & NetFunctionFlags) != EFunctionFlags.None;

    protected bool NeedsImplementationFunction =>
        IsNetworkFunction || FunctionFlags.HasFlag(EFunctionFlags.BlueprintNativeEvent);

    protected bool IsEvent => FunctionFlags.HasFlag(EFunctionFlags.Event);
    protected bool HasParamsOrReturnValue => HasParams || HasReturnValue;
    protected bool HasParams => Properties.Count > 0;
    protected bool HasReturnValue => ReturnType is not VoidProperty;

    protected bool NeedsNativeFunctionPtr =>
        HasParamsOrReturnValue || NeedsImplementationFunction || (Outer is UnrealInterface && !IsEvent);

    public string SizeVariableName => $"{FieldName.SourceName}_Size";
    public string FunctionNativePtr => $"{FieldName.SourceName}Ptr";

    public UnrealFunctionBase(IMethodSymbol typeSymbol, UnrealType outer) : this(typeSymbol, typeSymbol.ReturnType,
        typeSymbol.Parameters, outer!)
    {
        IMethodSymbol methodSymbol = typeSymbol;

        FunctionFlags |= methodSymbol.DeclaredAccessibility switch
        {
            Accessibility.Public => EFunctionFlags.Public,
            Accessibility.Private => EFunctionFlags.Private,
            Accessibility.Protected => EFunctionFlags.Protected,
            Accessibility.NotApplicable => EFunctionFlags.Private,
            _ => EFunctionFlags.Public
        };

        if (methodSymbol.IsStatic)
        {
            FunctionFlags |= EFunctionFlags.Static;
        }
    }

    public UnrealFunctionBase(ISymbol typeSymbol, ITypeSymbol returnType,
        ImmutableArray<IParameterSymbol> parameterList, UnrealType outer) : base(typeSymbol, outer)
    {
        bool hasOutParams = false;
        if (returnType.Name == VoidProperty.VoidTypeName)
        {
            ReturnType = new VoidProperty(this);
        }
        else
        {
            ReturnType = PropertyFactory.CreateProperty(returnType, returnType, this);
            ReturnType.FieldName = FieldName.Member(SourceGenUtilities.ReturnValueName);
            ReturnType.MakeReturnParameter();

            hasOutParams = true;
        }

        if (parameterList.Length <= 0)
        {
            return;
        }

        List<UnrealProperty> parameters = new List<UnrealProperty>(parameterList.Length);

        for (int i = 0; i < parameterList.Length; i++)
        {
            IParameterSymbol parameterSymbol = parameterList[i];

            UnrealProperty property = PropertyFactory.CreateProperty(parameterSymbol.Type, parameterSymbol, this);
            property.ReferenceKind = parameterSymbol.RefKind;

            switch (parameterSymbol.RefKind)
            {
                case RefKind.Out:
                    property.MakeOutParameter();
                    hasOutParams = true;
                    break;
                case RefKind.Ref:
                    property.MakeRefParameter();
                    hasOutParams = true;
                    break;
                case RefKind.None:
                    property.MakeParameter();
                    break;
            }

            if (parameterSymbol.HasExplicitDefaultValue && parameterSymbol.ExplicitDefaultValue != null)
            {
                string defaultValue;
                if (parameterSymbol.Type.TypeKind == TypeKind.Enum)
                {
                    defaultValue = SourceGenUtilities.GetEnumNameFromValue(parameterSymbol.Type,
                        (byte)parameterSymbol.ExplicitDefaultValue);
                }
                else
                {
                    defaultValue = parameterSymbol.ExplicitDefaultValue.ToString();
                }

                AddMetaData($"CPP_Default_{parameterSymbol.Name}", defaultValue);
                FunctionFlags |= EFunctionFlags.HasDefaults;
            }

            parameters.Add(property);
        }

        if (hasOutParams)
        {
            FunctionFlags |= EFunctionFlags.HasOutParms;
        }

        Properties = new EquatableList<UnrealProperty>(parameters);
    }

    public UnrealFunctionBase(EFunctionFlags flags, string sourceName, string typeNameSpace,
        Accessibility accessibility, string assemblyName, UnrealType? outer = null)
        : base(sourceName, typeNameSpace, accessibility, assemblyName, outer)
    {
        FunctionFlags = flags;
        ReturnType = new VoidProperty(this);
    }

    [Inspect(UFunctionAttributeFullName, UFunctionAttributeName)]
    public static UnrealType UFunctionAttribute(UnrealType? outer, SyntaxNode? syntaxNode,
        GeneratorAttributeSyntaxContext ctx, ISymbol symbol, IReadOnlyList<AttributeData> attributes)
    {
        UnrealClassBase unrealClass = (UnrealClassBase)outer!;
        IMethodSymbol methodSymbol = (IMethodSymbol)symbol;

        UnrealFunctionBase unrealFunction;
        if (methodSymbol.IsAsync || (methodSymbol.PartialImplementationPart?.IsAsync ?? false))
        {
            UnrealAsyncFunction asyncFunction = new UnrealAsyncFunction(methodSymbol, outer!);
            unrealClass.AddAsyncFunction(asyncFunction);
            unrealFunction = asyncFunction;
        }
        else
        {
            unrealFunction = new UnrealFunction(methodSymbol, outer!);
            unrealClass.AddFunction(unrealFunction);
        }

        return unrealFunction;
    }

    [InspectArgument(["FunctionFlags", "flags"], UFunctionAttributeName)]
    public static void FlagsSpecifier(UnrealType topScope, TypedConstant constant)
    {
        UnrealFunctionBase unrealFunction = (UnrealFunctionBase)topScope;
        unrealFunction.FunctionFlags |= (EFunctionFlags)constant.Value!;

        if (unrealFunction.FunctionFlags.HasFlag(EFunctionFlags.BlueprintPure))
        {
            unrealFunction.FunctionFlags |= EFunctionFlags.BlueprintCallable;
        }

        if (unrealFunction.FunctionFlags.HasFlag(EFunctionFlags.BlueprintNativeEvent))
        {
            unrealFunction.FunctionFlags |= EFunctionFlags.Event;
        }

        if (unrealFunction.IsNetworkFunction)
        {
            unrealFunction.FunctionFlags |= EFunctionFlags.Net | EFunctionFlags.Event | EFunctionFlags.Final;
        }
    }

    [InspectArgument("CallInEditor", UFunctionAttributeName)]
    public static void CallInEditorSpecifier(UnrealType topScope, TypedConstant constant)
    {
        UnrealFunctionBase unrealFunction = (UnrealFunctionBase)topScope;
        bool value = (bool)constant.Value!;
        unrealFunction.AddMetaData("CallInEditor", value ? "true" : "false");
    }

    [InspectArgument("Category", UFunctionAttributeName)]
    public static void CategorySpecifier(UnrealType topScope, TypedConstant constant)
    {
        UnrealFunctionBase unrealFunction = (UnrealFunctionBase)topScope;
        unrealFunction.AddMetaData("Category", (string)constant.Value!);
    }

    public override void ExportBackingVariables(GeneratorStringBuilder builder)
    {
        if (NeedsNativeFunctionPtr && !FunctionFlags.HasFlag(EFunctionFlags.Delegate))
        {
            builder.AppendNewBackingField($"static IntPtr {FunctionNativePtr};");
        }

        if (HasParamsOrReturnValue)
        {
            builder.AppendNewBackingField($"static int {SizeVariableName};");
        }

        if (HasReturnValue)
        {
            ReturnType.ExportBackingVariables(builder);
        }

        base.ExportBackingVariables(builder);
    }

    public override void ExportBackingVariablesToStaticConstructor(GeneratorStringBuilder builder, string nativeType)
    {
        if (NeedsNativeFunctionPtr && !FunctionFlags.HasFlag(EFunctionFlags.Delegate))
        {
            builder.AppendLine(
                $"{FunctionNativePtr} = CallGetNativeFunctionFromClassAndName({nativeType}, \"{FieldName.SourceName}\");");
        }

        if (HasParamsOrReturnValue)
        {
            builder.AppendLine($"{SizeVariableName} = CallGetNativeFunctionParamsSize({FunctionNativePtr});");
        }

        if (HasReturnValue)
        {
            ReturnType.ExportBackingVariablesToStaticConstructor(builder, FunctionNativePtr);
        }

        base.ExportBackingVariablesToStaticConstructor(builder, FunctionNativePtr);
    }

    public void ExportInvokeMethod(GeneratorStringBuilder builder)
    {
        string invoker = $"Invoke_{FieldName.SourceName}";
        builder.ReflectedMethods.Add(invoker);
        builder.AppendEditorBrowsableAttribute();
        builder.AppendLine($"void {invoker}(IntPtr buffer, IntPtr returnBuffer)");

        if (!HasParamsOrReturnValue)
        {
            builder.Append(" => " + (NeedsImplementationFunction
                ? $"{FieldName.SourceName}_Implementation();"
                : $"{FieldName.SourceName}();"));
            return;
        }

        builder.OpenBrace();

        foreach (UnrealProperty parameter in Properties)
        {
            if (parameter.ReferenceKind == RefKind.Out)
            {
                builder.AppendLine($"{parameter.ManagedTypeWithNullability} {parameter.FieldName.SourceName};");
                continue;
            }
            parameter.ExportFromNative(builder, SourceGenUtilities.Buffer,
                $"{parameter.ManagedTypeWithNullability} {parameter.FieldName.SourceName} = ");
        }

        ExportInvokeMethodCallSignature(builder);

        if (HasReturnValue)
        {
            ReturnType.ExportToNative(builder, "returnBuffer", "returnValue");
        }

        foreach (UnrealProperty parameter in Properties.Where(p => p.PropertyFlags.HasFlag(EPropertyFlags.OutParm)))
        {
            parameter.ExportToNative(builder, SourceGenUtilities.Buffer, parameter.FieldName.SourceName);
        }

        builder.CloseBrace();
    }

    protected virtual void ExportInvokeMethodCallSignature(GeneratorStringBuilder builder)
    {
        string returnAssignment = HasReturnValue ? $"{ReturnType.ManagedTypeWithNullability} returnValue = " : string.Empty;
        string functionToCall = NeedsImplementationFunction
            ? $"{FieldName.SourceName}_Implementation"
            : FieldName.SourceName;
        builder.AppendLine($"{returnAssignment}{functionToCall}({GetParameterSignature()});");
    }

    protected string GetParameterSignature()
    {
        return string.Join(", ", Properties.Select(p => p.ReferenceKind.RefKindToString() + p.FieldName.SourceName));
    }

    public void ExportCallToNative(GeneratorStringBuilder builder, Action<string, string> nativeCall)
    {
        if (!HasParamsOrReturnValue)
        {
            nativeCall(SourceGenUtilities.IntPtrZero, SourceGenUtilities.IntPtrZero);
            return;
        }

        builder.BeginUnsafeBlock();

        builder.AllocateParameterBuffer(SizeVariableName);
        builder.AppendLine($"Bind_UFunction.CallInitializeFunctionParams({FunctionNativePtr}, {SourceGenUtilities.ParamsBuffer});");
        builder.AppendLine("try");
        builder.OpenBrace();

        foreach (UnrealProperty parameter in Properties)
        {
            if (parameter.ReferenceKind == RefKind.Out)
            {
                continue;
            }
            builder.AppendLine();
            parameter.ExportToNative(builder, SourceGenUtilities.ParamsBuffer, parameter.FieldName.SourceName);
        }

        string returnBuffer = HasReturnValue
            ? $"{SourceGenUtilities.ParamsBuffer} + " + ReturnType.OffsetVariable
            : SourceGenUtilities.IntPtrZero;

        nativeCall(SourceGenUtilities.ParamsBuffer, returnBuffer);

        foreach (UnrealProperty parameter in Properties.Where(p => p.ReferenceKind is RefKind.Out or RefKind.Ref))
        {
            builder.AppendLine();
            parameter.ExportFromNative(builder, SourceGenUtilities.ParamsBuffer, $"{parameter.FieldName.SourceName} = ");
        }

        if (HasReturnValue)
        {
            string assignment = $"{ReturnType.ManagedTypeWithNullability} returnValue = ";
            ReturnType.ExportFromNative(builder, SourceGenUtilities.ParamsBuffer, assignment);
            builder.AppendLine("return returnValue;");
        }

        builder.CloseBrace();
        builder.AppendLine("finally");
        builder.OpenBrace();
        builder.AppendLine($"Bind_UFunction.CallDestroyFunctionParams({FunctionNativePtr}, {SourceGenUtilities.ParamsBuffer});");
        builder.CloseBrace();

        builder.EndUnsafeBlock();
    }

    protected void AppendCallInvokeNativeFunction(GeneratorStringBuilder builder, string instanceFunction,
        string paramsBuffer, string returnBuffer)
    {
        builder.AppendLine("Bind_UObject.");

        if (IsNetworkFunction)
        {
            builder.Append("CallInvokeNativeNetFunction");
        }
        else if (HasParamsOrReturnValue)
        {
            builder.Append("CallInvokeNativeFunctionOutParms");
        }
        else
        {
            builder.Append("CallInvokeNativeFunction");
        }

        builder.Append($"(NativeObject, {instanceFunction}, {paramsBuffer}, {returnBuffer});");
    }

    public override void PopulateJsonObject(JsonWriter jsonWriter)
    {
        base.PopulateJsonObject(jsonWriter);
        jsonWriter.TrySetJsonEnum("FunctionFlags", FunctionFlags);

        if (HasReturnValue)
        {
            ReturnType.PopulateJsonWithUnrealType(jsonWriter, "ReturnValue");
        }
    }
}
