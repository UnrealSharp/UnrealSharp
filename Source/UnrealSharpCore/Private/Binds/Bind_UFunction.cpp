#include "CSBindsRegistry.h"
#include "Utilities/CSClassUtilities.h"

DECLARE_UNREALSHARP_BINDER(Bind_UFunction)
{
	uint16 GetNativeFunctionParamsSize(const UFunction* NativeFunction)
	{
		check(NativeFunction);
		return NativeFunction->ParmsSize;
	}

	UFunction* CreateNativeFunctionCustomStructSpecialization(UFunction* NativeFunction,
		FProperty** CustomStructParams, UScriptStruct** CustomStructs)
	{
		UClass* Outer = NativeFunction->GetOuterUClass();
		UFunction* Specialization = NewObject<UFunction>(Outer, UFunction::StaticClass());
		Specialization->AddToRoot();
		Specialization->FunctionFlags = NativeFunction->FunctionFlags;
		Specialization->SetSuperStruct(NativeFunction);
		Specialization->SetNativeFunc(NativeFunction->GetNativeFunc());

		TArray<FProperty*> FunctionProperties;
		for (TFieldIterator<FProperty> PropIt(NativeFunction); PropIt && PropIt->PropertyFlags & CPF_Parm; ++PropIt)
		{
			FProperty* Property = *PropIt;
			FProperty* OutProperty;
			if(Property == *CustomStructParams)
			{
#if ENGINE_MINOR_VERSION >= 8
				FStructProperty* CustomStructParam = new FStructProperty(Specialization, Property->GetFName());
#else
				FStructProperty* CustomStructParam = new FStructProperty(Specialization, Property->GetFName(), Property->GetFlags());
#endif
				UScriptStruct* Struct = *CustomStructs++;
				CustomStructParam->Struct = Struct;
				// Placeholder int flags describe int lifetime, not the concrete struct.
				// StaticLink derives computed flags from the replacement struct.
				EPropertyFlags Flags = (Property->GetPropertyFlags() & ~CPF_ComputedFlags) | CPF_BlueprintVisible | CPF_BlueprintReadOnly;
				if (const auto CppStructOps = Struct->GetCppStructOps())
				{
					const auto Capabilities = CppStructOps->GetCapabilities();
					if(Capabilities.HasZeroConstructor)
					{
						Flags |= CPF_ZeroConstructor;
					}
					else
					{
						Flags &= ~(CPF_ZeroConstructor);
					}
					if(Capabilities.IsPlainOldData)
					{
						Flags |= CPF_IsPlainOldData;
					}
					else
					{
						Flags &= ~(CPF_IsPlainOldData);
					}
					if(!Capabilities.HasDestructor)
					{
						Flags |= CPF_NoDestructor;
					}
					else
					{
						Flags &= ~(CPF_NoDestructor);
					}
					if(Capabilities.HasGetTypeHash)
					{
						Flags |= CPF_HasGetValueTypeHash;
					}
					else
					{
						Flags &= ~(CPF_HasGetValueTypeHash);
					}
				}
				else
				{
					Flags &= ~(CPF_ZeroConstructor | CPF_IsPlainOldData | CPF_NoDestructor | CPF_HasGetValueTypeHash);
				}
				CustomStructParam->PropertyFlags = Flags;
				OutProperty = CastField<FProperty>(CustomStructParam);
				CustomStructParams++;
			}
			else
			{
#if ENGINE_MINOR_VERSION >= 8
				OutProperty = CastField<FProperty>(FField::Duplicate(Property, Specialization, Property->GetFName()));
#else
				OutProperty = CastField<FProperty>(FField::Duplicate(Property, Specialization, Property->GetFName(), RF_AllFlags, EInternalObjectFlags_AllFlags & ~EInternalObjectFlags::Native));
#endif
				
				OutProperty->PropertyFlags |= CPF_BlueprintVisible | CPF_BlueprintReadOnly;
				OutProperty->Next = nullptr;
			}
			Specialization->Script.Add(OutProperty->PropertyFlags & CPF_OutParm ? EX_LocalOutVariable : EX_LocalVariable);
			Specialization->Script.Append((uint8*)&OutProperty, sizeof(FProperty*));
			FunctionProperties.Add(OutProperty);
		}

		for(int32 i = FunctionProperties.Num(); i-- > 0;)
		{
			Specialization->AddCppProperty(FunctionProperties[i]);
		}

		Specialization->Next = Outer->Children;
		Outer->Children = Specialization;

		Specialization->StaticLink(true);

		return Specialization;
	}

	void InitializeFunctionParams(UFunction* NativeFunction, void* Params)
	{
		check(NativeFunction && Params);
		//make sure we only initialize the actual function parameters.
		//if the function is a BP prototype calls to any Nodes are also contained as parameters.
		//if this check is not done we would initialize past our Params memory and cause a memory corruption
		//the assumption is that our parameters are always at front.
		uint8 ParamsLeft = NativeFunction->NumParms;
		for (TFieldIterator<FProperty> PropIt(NativeFunction); PropIt && ParamsLeft; ++PropIt, --ParamsLeft)
		{
			PropIt->InitializeValue_InContainer(Params);
		}
	}

	void DestroyFunctionParams(UFunction* NativeFunction, void* Params)
	{
		check(NativeFunction && Params);
		// Match InitializeFunctionParams: Blueprint-local properties can follow the
		// parameters and must never be accessed through a ParmsSize allocation.
		uint8 ParamsLeft = NativeFunction->NumParms;
		for (TFieldIterator<FProperty> PropIt(NativeFunction); PropIt && ParamsLeft; ++PropIt, --ParamsLeft)
		{
			PropIt->DestroyValue_InContainer(Params);
		}
	}
	
	BIND_UNREALSHARP_FUNCTION(GetNativeFunctionParamsSize)
	BIND_UNREALSHARP_FUNCTION(CreateNativeFunctionCustomStructSpecialization)
	BIND_UNREALSHARP_FUNCTION(InitializeFunctionParams)
	BIND_UNREALSHARP_FUNCTION(DestroyFunctionParams)
}

