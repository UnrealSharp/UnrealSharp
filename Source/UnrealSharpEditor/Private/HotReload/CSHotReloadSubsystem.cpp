#include "HotReload/CSHotReloadSubsystem.h"

#include "CSDialogUtilities.h"
#include "CSInstallationUtilities.h"
#include "CSManager.h"
#include "CSStyle.h"
#include "CSUnrealSharpEditorSettings.h"
#include "DirectoryWatcherModule.h"
#include "IDirectoryWatcher.h"
#include "Kismet2/DebuggerCommands.h"
#include "Types/CSEnum.h"
#include "Types/CSScriptStruct.h"
#include "CSPathsUtilities.h"
#include "CSProjectUtilities.h"
#include "HotReload/CSHotReloadUtilities.h"
#include "Kismet2/StructureEditorUtils.h"
#include "Utilities/CSAssemblyUtilities.h"
#include "Utilities/CSEditorUtilities.h"
#include "Widgets/Notifications/SNotificationList.h"

#define LOCTEXT_NAMESPACE "UCSHotReloadSubsystem"

namespace UCSHotReloadSubsystem_Private
{
	constexpr double FileChangeSettleSeconds = 0.1;
}

void UCSHotReloadSubsystem::Initialize(FSubsystemCollectionBase& Collection)
{
	Super::Initialize(Collection);
	UCSManager& Manager = UCSManager::Get();
	Manager.OnNewStructEvent().AddUObject(this, &UCSHotReloadSubsystem::OnStructRebuilt);
	Manager.OnNewClassEvent().AddUObject(this, &UCSHotReloadSubsystem::OnClassRebuilt);
	Manager.OnNewEnumEvent().AddUObject(this, &UCSHotReloadSubsystem::OnEnumRebuilt);
	Manager.OnNewInterfaceEvent().AddUObject(this, &UCSHotReloadSubsystem::OnInterfaceRebuilt);
	
	HotReloadTickHandle = FTickerDelegate::CreateUObject(this, &UCSHotReloadSubsystem::Tick);
	HotReloadTickDelegate = FTSTicker::GetCoreTicker().AddTicker(HotReloadTickHandle);

	FEditorDelegates::ShutdownPIE.AddUObject(this, &UCSHotReloadSubsystem::OnStopPlayingPIE);

	UnrealSharpEditorModule = &FUnrealSharpEditorModule::Get();
	
	FString PathToManagedSolution = UnrealSharp::Paths::GetPathToManagedSolution();
	UnrealSharpEditorModule->GetManagedEditorCallbacks().LoadSolutionAsync(*PathToManagedSolution, (void*)&OnHotReloadReady_Callback);
	
	RefreshDirectoryWatchers();
	
	PauseHotReload(TEXT("Waiting for initial C# load..."));
}

bool UCSHotReloadSubsystem::ShouldCreateSubsystem(UObject* Outer) const
{
	return !IsRunningCommandlet() && UnrealSharp::InstallationUtilities::IsDotNetSdkInstalled();
}

void UCSHotReloadSubsystem::Deinitialize()
{
	Super::Deinitialize();
	FTSTicker::GetCoreTicker().RemoveTicker(HotReloadTickDelegate);
}

void UCSHotReloadSubsystem::OnHotReloadReady_Callback()
{
	AsyncTask(ENamedThreads::GameThread, []()
	{
		Get()->OnHotReloadReady();
	});
}

void UCSHotReloadSubsystem::OnHotReloadReady()
{
	ResumeHotReload();
	UE_LOGFMT(LogUnrealSharpEditor, Display, "C# Hot Reload is ready.");
}

bool UCSHotReloadSubsystem::HasPendingHotReloadChanges() const
{
	bool bHasPendingChanges = false;
	for (const UCSManagedAssembly* Assembly : PendingModifiedAssemblies)
	{
		if (FCSAssemblyUtilities::IsRuntimeGlueAssembly(Assembly))
		{
			continue;
		}
		
		bHasPendingChanges = true;
		break;
	}
	
	return bHasPendingChanges;
}

void UCSHotReloadSubsystem::PerformHotReload(const FCSHotReloadOptions& Options)
{
	TRACE_CPUPROFILER_EVENT_SCOPE(UCSHotReloadSubsystem::PerformHotReload)

	const bool bIsInPlaySession = FPlayWorldCommandCallbacks::IsInPIE() || FPlayWorldCommandCallbacks::IsInSIE();

	if (!HasPendingHotReloadChanges())
	{
		UE_LOGFMT(LogUnrealSharpEditor, Verbose, "No pending C# changes to hot reload.");
		return;
	}
	
	if (IsHotReloading())
	{
		UE_LOGFMT(LogUnrealSharpEditor, Warning, "A hot reload is already in progress. Skipping hot reload request.");
		return;
	}
	
	if (bIsHotReloadPaused)
	{
		UE_LOGFMT(LogUnrealSharpEditor, Verbose, "Hot reload is currently paused. Skipping hot reload.");
		return;
	}
	
	UE_LOGFMT(LogUnrealSharpEditor, Display, "Starting C# Hot Reload...");
	
	CurrentHotReloadStatus = EHotReloadStatus::Active;
	bHasUntriedChanges = false;
	double StartTime = FPlatformTime::Seconds();

	FScopedSlowTask Progress(5, LOCTEXT("HotReload", "Reloading C#..."));
	if (!UnrealSharp::Dialogs::IsHeadless() && !bIsInPlaySession)
	{
		Progress.MakeDialog(false, true);
	}

	TArray<UCSManagedAssembly*> AssembliesSortedByDependencies;
	FCSAssemblyUtilities::SortAssembliesByDependencyOrder(PendingModifiedAssemblies, AssembliesSortedByDependencies);

	FString ExceptionMessage;
	bool bPatchedInPlace = false;
	const bool bAllowFullReload = !bIsInPlaySession;
	if (!FCSHotReloadUtilities::RecompileDirtyProjects(AssembliesSortedByDependencies, bAllowFullReload, bPatchedInPlace, ExceptionMessage))
	{
		CurrentHotReloadStatus = EHotReloadStatus::FailedToCompile;
		if (Options.OutError)
		{
			*Options.OutError = ExceptionMessage;
		}

		if (Options.bShowErrorDialog)
		{
			UnrealSharp::Dialogs::ShowError(FText::FromString(ExceptionMessage), LOCTEXT("CompilationFailedTitle", "C# Compilation Failed"));
		}

		return;
	}

	if (bIsInPlaySession && !bPatchedInPlace)
	{
		CurrentHotReloadStatus = EHotReloadStatus::Inactive;
		UE_LOGFMT(LogUnrealSharpEditor, Display, "These C# changes can't be patched while playing, they need a full reload once PIE stops.");
		return;
	}

	PendingModifiedAssemblies.Reset();

	if (bPatchedInPlace)
	{
		CurrentHotReloadStatus = EHotReloadStatus::Inactive;
		UE_LOG(LogUnrealSharpEditor, Display, TEXT("C# hot patch done in %.2f seconds."), FPlatformTime::Seconds() - StartTime);
		return;
	}

	Progress.EnterProgressFrame(1, LOCTEXT("HotReload_Reloading", "Unloading Assemblies..."));
	
	for (UCSManagedAssembly* Assembly : AssembliesSortedByDependencies)
	{
		Assembly->UnloadAssembly();
	}
	
	Progress.EnterProgressFrame(1, LOCTEXT("HotReload_Reloading", "Loading Assemblies..."));
	
	for (int32 i = AssembliesSortedByDependencies.Num() - 1; i >= 0; --i)
	{
		AssembliesSortedByDependencies[i]->LoadAssembly();
	}

	Progress.EnterProgressFrame(1, LOCTEXT("HotReload_Refreshing", "Refreshing Affected Blueprints..."));
	
	FCSHotReloadUtilities::RebuildDependentBlueprints(ReloadedTypes);
	
	if (bDetectedNewManagedType)
	{
		FCSHotReloadUtilities::RefreshPlacementMode();
	}
	
	if (ReloadedTypes.Num() > 0)
	{
		FCSHotReloadUtilities::RefreshBlueprintActionDatabase(ReloadedTypes);
		FCSHotReloadUtilities::RefreshStructs(ReloadedTypes);
		
		Progress.EnterProgressFrame(1, LOCTEXT("HotReload_GC", "Performing Garbage Collection..."));
		CollectGarbage(GARBAGE_COLLECTION_KEEPFLAGS);
	}
	
	CurrentHotReloadStatus = EHotReloadStatus::Inactive;
	bDetectedNewManagedType = false;
	ReloadedTypes.Reset();

	UE_LOG(LogUnrealSharpEditor, Display, TEXT("C# Hot Reload completed in %.2f seconds."), FPlatformTime::Seconds() - StartTime);
}

void UCSHotReloadSubsystem::K2_PerformHotReload(bool bShowErrorDialog, FString& OutError)
{
	OutError.Reset();

	FCSHotReloadOptions Options;
	Options.bShowErrorDialog = bShowErrorDialog;
	Options.OutError = &OutError;
	PerformHotReload(Options);
}

void UCSHotReloadSubsystem::OnStructRebuilt(UCSScriptStruct* NewStruct)
{
	AddReloadedType(NewStruct);
}

void UCSHotReloadSubsystem::OnClassRebuilt(UCSClass* NewClass)
{
	AddReloadedType(NewClass);
}

void UCSHotReloadSubsystem::OnEnumRebuilt(UCSEnum* NewEnum)
{
	AddReloadedType(NewEnum);
}

void UCSHotReloadSubsystem::OnInterfaceRebuilt(UCSInterface* NewInterface)
{
	AddReloadedType(NewInterface);
}

void UCSHotReloadSubsystem::AppendPendingFileChange(const TArray<FFileChangeData>& ChangedFiles, FName ProjectName)
{
	TRACE_CPUPROFILER_EVENT_SCOPE(UCSHotReloadSubsystem::AppendPendingFileChange)
	
	LastFileChangeTime = FPlatformTime::Seconds();
	TArray<FFileChangeData>& PendingChangesForProject = PendingFileChanges.FindOrAdd(ProjectName);
	
	for (const FFileChangeData& ChangeData : ChangedFiles)
	{
		bool bAlreadyPending = PendingChangesForProject.ContainsByPredicate([&ChangeData](const FFileChangeData& PendingChange)
		{
			if (PendingChange.Filename == ChangeData.Filename && PendingChange.Action == ChangeData.Action)
			{
				return true;
			}
			
			return false;
		});
		
		if (!bAlreadyPending)
		{
			PendingChangesForProject.Add(ChangeData);
		}
	}
}

void UCSHotReloadSubsystem::RefreshDirectoryWatchers()
{
	TArray<FString> ProjectPaths;
	UnrealSharp::Project::GetAllProjectPaths(ProjectPaths);

	for (const FString& ProjectPath : ProjectPaths)
	{
		FString Path = FPaths::GetPath(ProjectPath);
		FName ProjectName = *FPaths::GetBaseFilename(ProjectPath);
		AddDirectoryToWatch(Path, ProjectName);
	}
}

void UCSHotReloadSubsystem::OnStopPlayingPIE(bool IsSimulating)
{
	// Replicate UE behavior, which forces a garbage collection when exiting PIE.
	UnrealSharpEditorModule->GetManagedEditorCallbacks().ForceManagedGC();
	
	if (GetDefault<UCSUnrealSharpEditorSettings>()->AutomaticHotReloading != Off)
	{
		bHasUntriedChanges = true;
		PerformHotReload();
	}
}

bool UCSHotReloadSubsystem::Tick(float DeltaTime)
{
	const double SecondsSinceLastChange = FPlatformTime::Seconds() - LastFileChangeTime;
	if (SecondsSinceLastChange >= UCSHotReloadSubsystem_Private::FileChangeSettleSeconds)
	{
		ProcessPendingFileChanges();
	}
	
	if (bHasUntriedChanges && FCSHotReloadUtilities::ShouldHotReloadOnEditorFocus(this))
	{
		PerformHotReload();
	}
	
	return true;
}

void UCSHotReloadSubsystem::AddDirectoryToWatch(const FString& Directory, FName ProjectName)
{
	if (WatchingDirectories.Contains(Directory))
	{
		return;
	}
	
	if (!FPaths::DirectoryExists(Directory))
	{
		FPlatformFileManager::Get().GetPlatformFile().CreateDirectory(*Directory);
	}

	FDirectoryWatcherModule& DirectoryWatcherModule = FModuleManager::LoadModuleChecked<FDirectoryWatcherModule>("DirectoryWatcher");
	
	FDelegateHandle Handle;
	DirectoryWatcherModule.Get()->RegisterDirectoryChangedCallback_Handle(
		Directory,
		IDirectoryWatcher::FDirectoryChanged::CreateUObject(this, &UCSHotReloadSubsystem::AppendPendingFileChange, ProjectName),
		Handle);

	WatchingDirectories.Add(Directory);
}

void UCSHotReloadSubsystem::PauseHotReload(const FString& Reason)
{
	if (bIsHotReloadPaused)
	{
		return;
	}
	
	bIsHotReloadPaused = true;
	if (!UnrealSharp::Dialogs::IsHeadless())
	{
		FString NotificationFormat = FString::Printf(TEXT("C# Reload Paused: %s"), *Reason);
		PauseNotification = FCSEditorUtilities::MakeNotification(UnrealSharp::Icons::GetUnrealSharpIcon(), NotificationFormat);
	}
}

void UCSHotReloadSubsystem::ResumeHotReload()
{
	if (!bIsHotReloadPaused)
	{
		return;
	}

	bIsHotReloadPaused = false;
	
	if (PauseNotification.IsValid())
	{
		PauseNotification->SetText(LOCTEXT("HotReloadResumed", "C# Reload Resumed"));
		PauseNotification->SetCompletionState(SNotificationItem::CS_Success);
		PauseNotification->ExpireAndFadeout();
		PauseNotification.Reset();
	}
}

void UCSHotReloadSubsystem::ProcessPendingFileChanges()
{
	TMap<FName, TArray<FFileChangeData>> FileChanges = MoveTemp(PendingFileChanges);

	for (const TPair<FName, TArray<FFileChangeData>>& Pair : FileChanges)
	{
		HandleScriptFileChanges(Pair.Value, Pair.Key);
	}
}

void UCSHotReloadSubsystem::HandleScriptFileChanges(const TArray<FFileChangeData>& ChangedFiles, FName ProjectName)
{
	TRACE_CPUPROFILER_EVENT_SCOPE(UCSHotReloadSubsystem::HandleScriptFileChanges)

	TArray<FFileChangeData> CSharpFiles;
	FCSHotReloadUtilities::GetChangedCSharpFiles(ChangedFiles, CSharpFiles);

	if (CSharpFiles.IsEmpty())
	{
		return;
	}

	if (bIsHotReloadPaused || IsHotReloading())
	{
		AppendPendingFileChange(CSharpFiles, ProjectName);
		return;
	}
	
	TArray<FCSHotReloadUtilities::FCSChangedFile> DirtiedFiles;
	FCSHotReloadUtilities::CollectDirtiedFiles(CSharpFiles, DirtiedFiles);
	
	if (DirtiedFiles.IsEmpty())
	{
		return;
	}
	
	FString ExceptionMessage;
	if (!FCSHotReloadUtilities::ApplyDirtiedFiles(ProjectName.ToString(), DirtiedFiles, ExceptionMessage))
	{
		UnrealSharp::Dialogs::ShowError(FText::FromString(ExceptionMessage), LOCTEXT("HotReloadErrorTitle", "C# Hot Reload Error"));
		return;
	}
	
	UCSManagedAssembly* ModifiedAssembly = UCSManager::Get().FindAssembly(ProjectName);
	if (!PendingModifiedAssemblies.Contains(ModifiedAssembly))
	{
		PendingModifiedAssemblies.Add(ModifiedAssembly);
	}

	bHasUntriedChanges = true;
	
	if (FCSHotReloadUtilities::ShouldDeferHotReloadRequest(ModifiedAssembly))
	{
		UE_LOGFMT(LogUnrealSharpEditor, Verbose, "Deferring hot reload request for assembly {0}.", *ModifiedAssembly->GetName());
		return;
	}
	
	PerformHotReload();
}

#undef LOCTEXT_NAMESPACE
