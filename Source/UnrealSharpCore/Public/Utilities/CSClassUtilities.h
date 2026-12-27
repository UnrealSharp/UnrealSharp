#pragma once

#include "Engine/Blueprint.h"
#include "UObject/Package.h"

#include "Engine/DeveloperSettings.h"
#include "Types/CSClass.h"
#include "Types/CSInterface.h"
#include "Types/CSSkeletonClass.h"

class UNREALSHARPCORE_API FCSClassUtilities
{
public:
	static bool IsManagedClass(const UClass* Class)
	{
#if WITH_EDITOR
		UClass* ClassObj = Class->GetClass();
		return ClassObj == UCSClass::StaticClass() || ClassObj == UCSSkeletonClass::StaticClass();
#else
		return Class->GetClass() == UCSClass::StaticClass();
#endif
	}

	static bool IsSkeletonType(const UClass* Class) { return Class->GetClass() == UCSSkeletonClass::StaticClass(); }
	static bool IsNativeClass(const UClass* Class){ return Class->GetClass() == UClass::StaticClass(); }

	static bool IsDeveloperSettingsClass(const UBlueprint* Blueprint, const UClass* NewClass)
	{
		return Blueprint->GeneratedClass == NewClass && NewClass->IsChildOf<UDeveloperSettings>();
	}
	
	static bool DeclaresConfigProperty(const UClass* Class)
	{
		bool bHasConfigProperty = false;
		for (TFieldIterator<FProperty> PropertyIt(Class); PropertyIt && IsManagedClass(PropertyIt->GetOwnerClass()); ++PropertyIt)
		{
			if (!PropertyIt->HasAnyPropertyFlags(CPF_Config))
			{
				continue;
			}

			bHasConfigProperty = true;
			break;
		}

		return bHasConfigProperty;
	}

	static UCSClass* GetFirstManagedClass(UClass* Class)
	{
		while (Class && !IsManagedClass(Class))
		{
			Class = Class->GetSuperClass();

			if (IsNativeClass(Class))
			{
				// We've already reached a native class, so we can stop searching.
				return nullptr;
			}
		}
	
		return (UCSClass*) Class;
	}
	
	static ICSManagedTypeInterface* GetManagedType(UClass* Class)
	{
		for (UClass* It = Class; It; It = It->GetSuperClass())
		{
			if (ICSManagedTypeInterface* Managed = Cast<ICSManagedTypeInterface>(It))
			{
				return Managed;
			}
			
			if (IsNativeClass(It))
			{
				return nullptr;
			}
		}
		
		return nullptr;
	}

	static const UClass* GetFirstNativeClass(const UClass* Class)
	{
		const UClass* CurrentClass = Class;
		
		while (!IsNativeClass(CurrentClass))
		{
			CurrentClass = CurrentClass->GetSuperClass();
		}
	
		return CurrentClass;
	}

	static UClass* GetFirstNonBlueprintClass(UClass* InClass)
	{
		return Cast<UClass>(GetFirstNonBlueprintField(InClass));
	}
	
	static UField* GetFirstNonBlueprintField(UField* InField)
	{
		UStruct* Struct = Cast<UStruct>(InField);
		
		if (!Struct)
		{
			if (IsBlueprintObject(InField))
			{
				return nullptr;
			}
			
			return InField;
		}
		
		UStruct* CurrentStruct = Struct;
		while (CurrentStruct)
		{
			if (!IsBlueprintObject(CurrentStruct))
			{
				break;
			}

			CurrentStruct = CurrentStruct->GetSuperStruct();
		}
		
		return CurrentStruct;
	}
	
	static bool IsBlueprintField(UPackage* FieldPackage)
	{
		return FieldPackage && !FieldPackage->HasAnyPackageFlags(PKG_CompiledIn);
	}
	
	static bool IsBlueprintObject(const UObject* Object)
	{
		return IsBlueprintField(Object->GetPackage());
	}

	static bool HasImplementedFunction(const UClass* Class, const FName& FunctionName)
	{
		UFunction* Function = Class->FindFunctionByName(FunctionName);
		return IsValid(Function) && Function->GetOuter()->IsA(UBlueprintGeneratedClass::StaticClass());
	}
};
