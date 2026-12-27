#include "Factories/CSFunctionFactory.h"
#include "Engine/BlueprintGeneratedClass.h"
#include "Runtime/Launch/Resources/Version.h"
#include "UnrealSharpCore.h"
#include "Compilers/CSManagedClassCompiler.h"
#include "Factories/CSPropertyFactory.h"
#include "Utilities/CSMetaDataUtils.h"
#include "Functions/CSFunction_Params.h"
#include "UnrealSharpUtils.h"
#include "UObject/UObjectHash.h"

FProperty* FCSFunctionFactory::CreateParameter(UFunction* Function, const FCSPropertyReflectionData& PropertyReflectionData)
{
	FProperty* NewParam = FCSPropertyFactory::CreateAndAssignProperty(Function, PropertyReflectionData);

	if (UBlueprintGeneratedClass* Class = Cast<UBlueprintGeneratedClass>(Function->GetOuter()))
	{
		FCSPropertyFactory::TryAddPropertyAsFieldNotify(PropertyReflectionData, Class);
	}

	return NewParam;
}

void FCSFunctionFactory::CreateParameters(UFunction* Function, const FCSFunctionReflectionData& PropertyReflectionData)
{
	if (const FCSPropertyReflectionData* ReturnValueReflectionData = PropertyReflectionData.TryGetReturnValue())
	{
		CreateParameter(Function, *ReturnValueReflectionData);
	}

	// Create the function's parameters and assign them.
	// AddCppProperty inserts at the beginning of the property list, so we need to add them backwards to ensure a matching function signature.
	for (int32 i = PropertyReflectionData.Properties.Num(); i-- > 0; )
	{
		CreateParameter(Function, PropertyReflectionData.Properties[i]);
	}
}

UCSFunctionBase* FCSFunctionFactory::CreateFunctionFromReflectionData(UClass* Outer, const FCSFunctionReflectionData& FunctionReflectionData)
{
	TRACE_CPUPROFILER_EVENT_SCOPE(FCSFunctionFactory::CreateFunctionFromReflectionData);
	
	UCSFunctionBase* NewFunction = CreateFunction_Internal(Outer, FunctionReflectionData.FieldName.GetEngineFName(), FunctionReflectionData);

	if (!NewFunction)
	{
		return nullptr;
	}

	CreateParameters(NewFunction, FunctionReflectionData);
	FinalizeFunctionSetup(Outer, NewFunction);
	return NewFunction;
}

UCSFunctionBase* FCSFunctionFactory::CreateOverriddenFunction(UClass* Outer, UFunction* ParentFunction)
{
	TRACE_CPUPROFILER_EVENT_SCOPE(FCSFunctionFactory::CreateOverriddenFunction);
	
	constexpr EFunctionFlags InheritFlags = FUNC_FuncInherit | FUNC_Public | FUNC_Protected | FUNC_Private | FUNC_BlueprintPure | FUNC_HasOutParms;
	const EFunctionFlags FunctionFlags = ParentFunction->FunctionFlags & InheritFlags;
	
	UCSFunctionBase* NewFunction = CreateFunction_Internal(Outer, ParentFunction->GetFName(), FCSFunctionReflectionData(), FunctionFlags, ParentFunction);
	
	TArray<FProperty*> FunctionProperties;
	for (TFieldIterator<FProperty> PropIt(ParentFunction); PropIt && PropIt->PropertyFlags & CPF_Parm; ++PropIt)
	{
#if ENGINE_MINOR_VERSION >= 8
		FProperty* ClonedParam = CastField<FProperty>(FField::Duplicate(*PropIt, NewFunction, PropIt->GetFName()));
#else
		FProperty* ClonedParam = CastField<FProperty>(FField::Duplicate(*PropIt, NewFunction, PropIt->GetFName(), RF_AllFlags, EInternalObjectFlags_AllFlags & ~(EInternalObjectFlags::Native)));
#endif
		
		ClonedParam->PropertyFlags |= CPF_BlueprintVisible | CPF_BlueprintReadOnly;
		ClonedParam->Next = nullptr;
		FunctionProperties.Add(ClonedParam);
	}

	// Create the function's parameters and assign them.
	// AddCppProperty inserts at the beginning of the property list, so we need to add them backwards to ensure a matching function signature.
	for (int32 i = FunctionProperties.Num(); i-- > 0;)
	{
		NewFunction->AddCppProperty(FunctionProperties[i]);
	}

#if WITH_EDITOR

#if UE_VERSION_BEFORE(5, 6)
	UMetaData::CopyMetadata(ParentFunction, NewFunction);
#else
	FMetaData::CopyMetadata(ParentFunction, NewFunction);
#endif

	// Override the Blueprint function. But don't let Blueprint display this overridden function.
	NewFunction->SetMetaData("BlueprintInternalUseOnly", TEXT("true"));
#endif
	
	FinalizeFunctionSetup(Outer, NewFunction);
	return NewFunction;
}

void FCSFunctionFactory::GetOverriddenFunctions(const UClass* Outer, const TSharedPtr<const FCSClassReflectionData>& ClassReflectionData, TArray<UFunction*>& VirtualFunctions)
{
	TRACE_CPUPROFILER_EVENT_SCOPE(FCSFunctionFactory::GetOverriddenFunctions);
	
	TMap<FName, UFunction*> NameToFunctionMap;
	TMap<FName, UFunction*> InterfaceFunctionMap;
	
	for (TFieldIterator<UFunction> It(Outer, EFieldIteratorFlags::IncludeSuper); It; ++It)
	{
		UFunction* Function = *It;
		if (Function->HasAnyFunctionFlags(FUNC_BlueprintEvent))
		{
			NameToFunctionMap.Add(Function->GetFName(), Function);
		}
	}

	auto IterateInterfaceFunctions = [&](const UClass* Interface)
	{
		for (TFieldIterator<UFunction> It(Interface); It; ++It)
		{
			UFunction* InterfaceFunction = *It;
			InterfaceFunctionMap.Add(InterfaceFunction->GetFName(), InterfaceFunction);
		}
	};

#if WITH_EDITOR
	// The BP compiler purges the interfaces from the UClass pre-compilation, so we need to get them from the metadata instead.
	for (const FCSFieldName& InterfaceInfo : ClassReflectionData->Interfaces)
	{
		if (UClass* Interface = InterfaceInfo.ResolveField<UClass>())
		{
			IterateInterfaceFunctions(Interface);
		}
		else
		{
			UE_LOG(LogUnrealSharp, Error, TEXT("Can't find interface: %s"), *InterfaceInfo.GetSourceName());
		}
	}
#else
	for (const FImplementedInterface& Interface : Outer->Interfaces)
	{
		IterateInterfaceFunctions(Interface.Class);
	}
#endif
	
	for (FName VirtualFunction : ClassReflectionData->Overrides)
	{
		if (UFunction* Function = NameToFunctionMap.FindRef(VirtualFunction))
		{
			VirtualFunctions.Add(Function);
		}
		else if (UFunction* InterfaceFunction = InterfaceFunctionMap.FindRef(VirtualFunction))
		{
			VirtualFunctions.Add(InterfaceFunction);
		}
	}
}

void FCSFunctionFactory::GenerateVirtualFunctions(UClass* Outer, const TSharedPtr<const FCSClassReflectionData>& ClassReflectionData)
{
	if (ClassReflectionData->Overrides.Num())
	{
		TArray<UFunction*> VirtualFunctions;
		GetOverriddenFunctions(Outer, ClassReflectionData, VirtualFunctions);

		for (UFunction* VirtualFunction : VirtualFunctions)
		{
			CreateOverriddenFunction(Outer, VirtualFunction);
		}
	}

	Outer->ClearFunctionMapsCaches();
}

void FCSFunctionFactory::GenerateFunctions(UClass* Outer, const TArray<FCSFunctionReflectionData>& FunctionsReflectionData)
{
	for (const FCSFunctionReflectionData& FunctionMetaData : FunctionsReflectionData)
	{
		CreateFunctionFromReflectionData(Outer, FunctionMetaData);
	}
}

void FCSFunctionFactory::AddFunctionToOuter(UClass* Outer, UCSFunctionBase* Function)
{
	Function->Next = Outer->Children;
	Outer->Children = Function;
	Outer->AddFunctionToFunctionMap(Function, Function->GetFName());
}

void FCSFunctionFactory::FinalizeFunctionSetup(UClass* Outer, UCSFunctionBase* Function)
{
	Function->Next = Outer->Children;
	Outer->Children = Function;
	
	// Mark the function as Native so we can override with InvokeManagedMethod/InvokeManagedMethod_Params and call into C#
	Function->FunctionFlags |= FUNC_Native;
	
	Function->StaticLink(true);
	
	if (Function->NumParms == 0)
	{
		Outer->AddNativeFunction(*Function->GetName(), &UCSFunctionBase::InvokeManagedMethod);
	}
	else
	{
		Outer->AddNativeFunction(*Function->GetName(), &UCSFunction_Params::InvokeManagedMethod_Params);
	}
	
	Function->Bind();
	Outer->AddFunctionToFunctionMap(Function, Function->GetFName());

	if (!Function->UpdateMethodHandle())
	{
		UE_LOGFMT(LogUnrealSharp, Fatal, "Failed to update method handle for function {0} in class {1}.", *Function->GetName(), *Outer->GetName());
	}
}

UCSFunctionBase* FCSFunctionFactory::CreateFunction_Internal(UClass* Outer, const FName& Name, const FCSFunctionReflectionData& FunctionReflectionData, EFunctionFlags FunctionFlags, UStruct* ParentFunction)
{
	UCSFunctionBase* NewFunction = NewObject<UCSFunctionBase>(Outer, UCSFunctionBase::StaticClass(), Name, RF_Public);
	
	NewFunction->FunctionFlags = FunctionReflectionData.FunctionFlags | FunctionFlags;
	NewFunction->SetSuperStruct(ParentFunction);
	
	FCSMetaDataUtils::ApplyMetaData(FunctionReflectionData.MetaData, NewFunction);
	
	return NewFunction;
}
