#include "HotReload/CSHotReloadUtilities.h"

#include "BlueprintActionDatabase.h"
#include "CSManager.h"
#include "CSUnrealSharpEditorSettings.h"
#include "IDirectoryWatcher.h"
#include "IPlacementModeModule.h"
#include "Engine/InheritableComponentHandler.h"
#include "Engine/SCS_Node.h"
#include "Engine/SimpleConstructionScript.h"
#include "Kismet2/KismetEditorUtilities.h"
#include "Kismet2/StructureEditorUtils.h"
#include "Misc/Paths.h"
#include "Types/CSScriptStruct.h"
#include "Utilities/CSAssemblyUtilities.h"
#include "Utilities/CSClassUtilities.h"

bool FCSHotReloadUtilities::HasFileBeenDirtied(const TArray<FCSChangedFile>& DirtiedFiles, const FString& FilePath, FFileChangeData::EFileChangeAction Action)
{
	bool bFound = false;
	for (const FCSChangedFile& DirtiedFile : DirtiedFiles)
	{
		if (DirtiedFile.FilePath != FilePath || DirtiedFile.ChangeData.Action != Action)
		{
			continue;
		}
		
		bFound = true;
		break;
	}
	
	return bFound;
}

void FCSHotReloadUtilities::CollectDirtiedFiles(const TArray<FFileChangeData>& ChangedFiles, TArray<FCSChangedFile>& OutDirtied)
{
	TRACE_CPUPROFILER_EVENT_SCOPE(FCSHotReloadUtilities::CollectDirtiedFiles)
	
	for (const FFileChangeData& Change : ChangedFiles)
	{
		FString NormalizedPath = Change.Filename;
		FPaths::NormalizeFilename(NormalizedPath);
		
		if (HasFileBeenDirtied(OutDirtied, NormalizedPath, Change.Action))
		{
			continue;
		}
		
		FCSChangedFile ChangedFile = FCSChangedFile(NormalizedPath, Change);
		OutDirtied.Add(ChangedFile);
	}
	
	return OutDirtied.Sort([](const FCSChangedFile& A, const FCSChangedFile& B)
	{
		return A.ChangeData.Action == FFileChangeData::FCA_Removed && B.ChangeData.Action != FFileChangeData::FCA_Removed;
	});
}

bool FCSHotReloadUtilities::ApplyDirtiedFiles(const FString& ProjectName, const TArray<FCSChangedFile>& DirtyFiles, FString& OutException)
{
	TRACE_CPUPROFILER_EVENT_SCOPE(FCSHotReloadUtilities::ApplyDirtiedFiles)
	
	FUnrealSharpEditorModule& EditorModule = FUnrealSharpEditorModule::Get();
	const FCSManagedEditorCallbacks& Callbacks = EditorModule.GetManagedEditorCallbacks();
	
	for (const FCSChangedFile& DirtyFile : DirtyFiles)
	{
		if (DirtyFile.ChangeData.Action == FFileChangeData::FCA_Removed)
		{
			Callbacks.RemoveSourceFile(*ProjectName, *DirtyFile.FilePath);
		}
		else
		{
			Callbacks.RecompileChangedFile(*ProjectName, *DirtyFile.FilePath, &OutException);
			
			if (!OutException.IsEmpty())
			{
				return false;
			}
		}
	}
	
	return true;
}

bool FCSHotReloadUtilities::RecompileDirtyProjects(const TArray<UCSManagedAssembly*>& Assemblies, bool bAllowFullReload, bool& bOutPatchedInPlace, FString& OutExceptionMessage)
{
	TRACE_CPUPROFILER_EVENT_SCOPE(FCSHotReloadUtilities::RecompileDirtyProjects)
	
	FUnrealSharpEditorModule& UnrealSharpEditorModule = FUnrealSharpEditorModule::Get();
	
	TArray<FString> AssemblyNames;
	AssemblyNames.Reserve(Assemblies.Num());
	
	for (UCSManagedAssembly* Assembly : Assemblies)
	{
		if (!IsValid(Assembly))
		{
			continue;
		}
		
		AssemblyNames.Add(Assembly->GetName());
	}
	
	const FCSManagedEditorCallbacks& Callbacks = UnrealSharpEditorModule.GetManagedEditorCallbacks();
	return Callbacks.RecompileDirtyProjects(&OutExceptionMessage, &AssemblyNames, bAllowFullReload, &bOutPatchedInPlace);
}

void FCSHotReloadUtilities::RebuildDependentBlueprints(const TSet<FCSObjectID>& RebuiltTypes)
{
	TRACE_CPUPROFILER_EVENT_SCOPE(FCSHotReloadUtilities::RebuildDependentBlueprints);

	if (RebuiltTypes.IsEmpty())
	{
		return;
	}
	
	for (TObjectIterator<UBlueprint> BlueprintIt; BlueprintIt; ++BlueprintIt)
	{
		UBlueprint* Blueprint = *BlueprintIt;
		UClass* GeneratedClass = Blueprint->GeneratedClass;
		
		if (!IsValid(GeneratedClass) || FCSClassUtilities::IsManagedClass(GeneratedClass))
		{
			continue;
		}
		
		TArray<UEdGraph*> Graphs;
		Blueprint->GetAllGraphs(Graphs);
		
		bool bNeedsRecompile = false;
		for (const UEdGraph* Graph : Graphs)
		{
			for (const TObjectPtr<UEdGraphNode>& Node : Graph->Nodes)
			{
				if (!IsNodeAffectedByReload(Node, RebuiltTypes))
				{
					continue;
				}

				Node->ReconstructNode();
				bNeedsRecompile = true;
			}
		}

		if (!bNeedsRecompile)
		{
			for (const FBPVariableDescription& VarDesc : Blueprint->NewVariables)
			{
				if (!IsPinAffectedByReload(VarDesc.VarType, RebuiltTypes))
				{
					continue;
				}
				
				bNeedsRecompile = true;
				break;
			}
		}

		if (!bNeedsRecompile)
		{
			UClass* ParentClass = Blueprint->ParentClass;
			while (IsValid(ParentClass))
			{
				if (UCSManager::Get().IsManagedType(ParentClass))
				{
					FCSObjectID ObjectID = ParentClass->GetUniqueID();
					if (RebuiltTypes.ContainsByHash(ObjectID.Get(), ObjectID))
					{
						bNeedsRecompile = true;
						break;
					}
				}

				ParentClass = ParentClass->GetSuperClass();
			}
		}
		
		if (!bNeedsRecompile && GeneratedClass->IsChildOf(AActor::StaticClass()))
		{
			bNeedsRecompile = HasDefaultComponentsBeenAffected(Blueprint, RebuiltTypes);
		}
		
		if (!bNeedsRecompile)
		{
			continue;
		}

		constexpr EBlueprintCompileOptions CompileOptions = EBlueprintCompileOptions::SkipGarbageCollection | EBlueprintCompileOptions::SkipSave;
		FKismetEditorUtilities::CompileBlueprint(Blueprint, CompileOptions);
	}
}

void FCSHotReloadUtilities::RefreshPlacementMode()
{
	IPlacementModeModule::Get().OnAllPlaceableAssetsChanged().Broadcast();
	IPlacementModeModule::Get().OnPlaceableItemFilteringChanged().Broadcast();
}

void FCSHotReloadUtilities::RefreshBlueprintActionDatabase(const TSet<FCSObjectID>& RebuiltTypes)
{
	FBlueprintActionDatabase& ActionDatabase = FBlueprintActionDatabase::Get();
	
	for (const FCSObjectID& ObjectID : RebuiltTypes)
	{
		ActionDatabase.RefreshAssetActions(ObjectID.GetUObject());
	}
}

void FCSHotReloadUtilities::RefreshStructs(const TSet<FCSObjectID>& RebuiltTypes)
{
	TSet<const UScriptStruct*> RebuiltStructs;
	for (const FCSObjectID& ObjectID : RebuiltTypes)
	{
		UCSScriptStruct* RebuiltStruct = ObjectID.GetUObject<UCSScriptStruct>();

		if (!IsValid(RebuiltStruct))
		{
			continue;
		}

		RebuiltStruct->OnChanged();
		RebuiltStructs.Add(RebuiltStruct);
	}

	RecompileUserStructsUsingRebuiltStructs(RebuiltStructs);
}

void FCSHotReloadUtilities::RecompileUserStructsUsingRebuiltStructs(const TSet<const UScriptStruct*>& RebuiltStructs)
{
	if (RebuiltStructs.IsEmpty())
	{
		return;
	}

	// Rebuilding a struct points members of other structs at a snapshot of its previous layout. Managed structs are
	// recompiled with it; user defined structs are recompiled by the editor, as it does for their own member structs.
	auto ReferencesPreviousLayout = [&RebuiltStructs](const FProperty* Property, auto& Self) -> bool
	{
		if (const FStructProperty* StructProperty = CastField<FStructProperty>(Property))
		{
			const UUserDefinedStruct* Snapshot = Cast<UUserDefinedStruct>(StructProperty->Struct);
			if (Snapshot && Snapshot->Status == UDSS_Duplicate && RebuiltStructs.Contains(Snapshot->PrimaryStruct.Get()))
			{
				return true;
			}
		}

		TArray<FField*> InnerFields;
		const_cast<FProperty*>(Property)->GetInnerFields(InnerFields);
		for (const FField* InnerField : InnerFields)
		{
			const FProperty* InnerProperty = CastField<FProperty>(InnerField);
			if (InnerProperty && Self(InnerProperty, Self))
			{
				return true;
			}
		}
		return false;
	};

	TArray<UUserDefinedStruct*> UserStructsToRecompile;
	for (TObjectIterator<UUserDefinedStruct> It; It; ++It)
	{
		UUserDefinedStruct* UserStruct = *It;
		if (!IsValid(UserStruct) || UserStruct->IsA<UCSScriptStruct>() || UserStruct->Status == UDSS_Duplicate)
		{
			continue;
		}

		for (TFieldIterator<FProperty> PropertyIt(UserStruct, EFieldIteratorFlags::ExcludeSuper); PropertyIt; ++PropertyIt)
		{
			if (ReferencesPreviousLayout(*PropertyIt, ReferencesPreviousLayout))
			{
				UserStructsToRecompile.Add(UserStruct);
				break;
			}
		}
	}

	for (UUserDefinedStruct* UserStruct : UserStructsToRecompile)
	{
		FStructureEditorUtils::OnStructureChanged(UserStruct, FStructureEditorUtils::Unknown);
	}
}

bool FCSHotReloadUtilities::IsPinAffectedByReload(const FEdGraphPinType& PinType, const TSet<FCSObjectID>& RebuiltTypes)
{
	UObject* PinSubCategoryObject = PinType.PinSubCategoryObject.Get();
	if (!IsValid(PinSubCategoryObject))
	{
		return false;
	}

	FCSObjectID ObjectID = PinSubCategoryObject->GetUniqueID();
	if (RebuiltTypes.ContainsByHash(ObjectID.Get(), ObjectID))
	{
		return true;
	}

	UObject* TerminalSubCategoryObject = PinType.PinValueType.TerminalSubCategoryObject.Get();
	if (!IsValid(TerminalSubCategoryObject))
	{
		return false;
	}

	FCSObjectID TerminalObjectID = TerminalSubCategoryObject->GetUniqueID();
	return RebuiltTypes.ContainsByHash(TerminalObjectID.Get(), TerminalObjectID);
}

bool FCSHotReloadUtilities::IsNodeAffectedByReload(const UEdGraphNode* Node, const TSet<FCSObjectID>& RebuiltTypes)
{
	if (const UK2Node_EditablePinBase* EditableNode = Cast<UK2Node_EditablePinBase>(Node))
	{
		for (const TSharedPtr<FUserPinInfo>& Pin : EditableNode->UserDefinedPins)
		{
			if (!IsPinAffectedByReload(Pin->PinType, RebuiltTypes))
			{
				continue;
			}
			
			return true;
		}
	}

	for (UEdGraphPin* Pin : Node->Pins)
	{
		if (!IsPinAffectedByReload(Pin->PinType, RebuiltTypes))
		{
			continue;
		}
		
		return true;
	}

	return false;
}

bool FCSHotReloadUtilities::HasDefaultComponentsBeenAffected(const UBlueprint* Blueprint, const TSet<FCSObjectID>& RebuiltTypes)
{
	auto IsTemplateAffectedByHotReload = [&](const UClass* TemplateClass) -> bool
	{
		if (!IsValid(TemplateClass))
		{
			return false;
		}

		FCSObjectID ObjectID = TemplateClass->GetUniqueID();
		return RebuiltTypes.ContainsByHash(ObjectID.Get(), ObjectID);
	};

	USimpleConstructionScript* SCS = Blueprint->SimpleConstructionScript;
	if (IsValid(SCS))
	{
		for (const USCS_Node* Node : SCS->GetAllNodes())
		{
			if (!IsTemplateAffectedByHotReload(Node->ComponentClass))
			{
				continue;
			}

			return true;
		}
	}

	UInheritableComponentHandler* ComponentHandler = Blueprint->InheritableComponentHandler;
	if (IsValid(ComponentHandler))
	{
		TArray<UActorComponent*> OutArray;
		ComponentHandler->GetAllTemplates(OutArray);

		for (UActorComponent* ComponentTemplate : OutArray)
		{
			if (!IsTemplateAffectedByHotReload(ComponentTemplate->GetClass()))
			{
				continue;
			}

			return true;
		}
	}

	return false;
}

void FCSHotReloadUtilities::GetChangedCSharpFiles(const TArray<FFileChangeData>& ChangedFiles, TArray<FFileChangeData>& OutFilteredFiles)
{
	TRACE_CPUPROFILER_EVENT_SCOPE(FCSHotReloadUtilities::GetChangedCSharpFiles)
	
	OutFilteredFiles.Empty(ChangedFiles.Num());
	
	for (const FFileChangeData& ChangedFile : ChangedFiles)
	{
		if (IsSkippablePath(ChangedFile.Filename))
		{
			continue;
		}
		
		OutFilteredFiles.Add(ChangedFile);
	}
}

bool FCSHotReloadUtilities::ShouldDeferHotReloadRequest(const UCSManagedAssembly* ModifiedAssembly)
{
	if (FCSAssemblyUtilities::IsRuntimeGlueAssembly(ModifiedAssembly))
	{
		return true;
	}
	
	const UCSUnrealSharpEditorSettings* Settings = GetDefault<UCSUnrealSharpEditorSettings>();
	return Settings->AutomaticHotReloading == OnEditorFocus || Settings->AutomaticHotReloading == Off;
}

bool FCSHotReloadUtilities::ShouldHotReloadOnEditorFocus(const UCSHotReloadSubsystem* HotReloadSubsystem)
{
	const UCSUnrealSharpEditorSettings* Settings = GetDefault<UCSUnrealSharpEditorSettings>();
	if (Settings->AutomaticHotReloading != OnEditorFocus)
	{
		return false;
	}
	
	if (!HotReloadSubsystem->HasPendingHotReloadChanges())
	{
		return false;
	}
	
	if (!FApp::HasFocus())
	{
		return false;
	}
	
	return true;
}
