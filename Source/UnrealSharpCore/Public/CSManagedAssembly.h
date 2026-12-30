#pragma once

#include "CSFieldName.h"
#include "CSManagedGCHandle.h"
#include "Logging/StructuredLog.h"
#include "CSFieldType.h"
#include "Misc/Paths.h"
#include "Utilities/CSClassUtilities.h"
#include "Utilities/CSUtilities.h"
#include "CSManagedAssembly.generated.h"

#if !defined(_WIN32)
#define __stdcall
#endif

struct FCSManagedMethod;
class UCSClass;

struct FCSAssemblyEvents
{
	DECLARE_MULTICAST_DELEGATE_OneParam(FCSAssemblyEvent, UCSManagedAssembly*);
	UNREALSHARPCORE_API static FCSAssemblyEvent OnAssemblyLoaded;
	UNREALSHARPCORE_API static FCSAssemblyEvent OnAssemblyUnloaded;
};

UCLASS(Transient)
class UCSManagedAssembly : public UObject
{
	GENERATED_BODY()
public:
	void Initialize(FStringView InAssemblyPath, bool bIsCollectible = false);

	UNREALSHARPCORE_API bool LoadAssembly();
	UNREALSHARPCORE_API void UnloadAssembly();

	UNREALSHARPCORE_API bool IsAssemblyLoading() const { return bIsLoading; }
	UNREALSHARPCORE_API bool IsAssemblyLoaded() const { return AssemblyHandle.IsValid() && !AssemblyHandle->IsNull(); }
	
	UNREALSHARPCORE_API const FString& GetAssemblyFilePath() const { return AssemblyFilePath; }
	UNREALSHARPCORE_API FString GetAssemblyFileName() const { return FPaths::GetCleanFilename(AssemblyFilePath); }
	
	UNREALSHARPCORE_API const TMap<FCSFieldName, TSharedPtr<FCSManagedTypeDefinition>>& GetDefinedManagedTypes() const { return ManagedTypeRegistry; }
	UNREALSHARPCORE_API bool IsCollectible() const { return bIsCollectible; }

#if WITH_EDITOR
	UNREALSHARPCORE_API void AddDependentAssembly(UCSManagedAssembly* DependencyAssembly) { DependentAssemblies.Add(DependencyAssembly); }
	UNREALSHARPCORE_API const TArray<UCSManagedAssembly*>& GetDependentAssemblies() const { return DependentAssemblies; }
#endif

	TSharedPtr<FGCHandle> FindTypeHandle(const FCSFieldName& FieldName);
	TSharedPtr<FGCHandle> AddTypeHandle(const FCSFieldName& FieldName, uint8* TypeHandle);
	TSharedPtr<FGCHandle> GetManagedMethod(const TSharedPtr<FGCHandle>& TypeHandle, const FString& MethodName);

	TSharedPtr<FCSManagedTypeDefinition> FindOrAddManagedTypeDefinition(UClass* Field);
	TSharedPtr<FCSManagedTypeDefinition> FindOrAddManagedTypeDefinition(const FCSFieldName& FieldName);
	UNREALSHARPCORE_API TSharedPtr<FCSManagedTypeDefinition> FindManagedTypeDefinition(const FCSFieldName& FieldName) const { return ManagedTypeRegistry.FindRef(FieldName); }

	template<typename T = UField>
	T* ResolveUField(const FCSFieldName& FieldName) const
	{
		TRACE_CPUPROFILER_EVENT_SCOPE(UCSAssembly::ResolveUField);

		if (TSharedPtr<FCSManagedTypeDefinition> ManagedTypeDefinition = FindManagedTypeDefinition(FieldName))
		{
			return Cast<T>(ManagedTypeDefinition->GetDefinition());
		}
		
		return FCSUtilities::FindField<T>(FieldName);
	}

	void RegisterManagedType(TCHAR* InFieldName, const TCHAR* InNamespace, ECSFieldType FieldType, uint8* TypeGCHandle, TCHAR* ReflectionJsonString);

	TSharedPtr<FGCHandle> CreateManagedObjectFromNative(const UObject* Object);
	TSharedPtr<FGCHandle> CreateManagedObjectFromNative(const UObject* Object, const TSharedPtr<FGCHandle>& TypeGCHandle, UObject* ConstructionTarget = nullptr);
	TSharedPtr<FGCHandle> GetOrCreateManagedInterface(UObject* Object, UClass* InterfaceClass);

	TSharedPtr<const FGCHandle> GetAssemblyHandle() const { return AssemblyHandle; }

private:
	void OnTypeReflectionDataChanged(TSharedPtr<FCSManagedTypeDefinition> ManagedTypeDefinition);

	TMap<FCSFieldName, TSharedPtr<FCSManagedTypeDefinition>> ManagedTypeRegistry;
	TArray<TSharedPtr<FCSManagedTypeDefinition>> PendingCompilationTypes;

#if WITH_EDITOR
	// Types that the latest load of this assembly no longer defines, e.g. deleted or renamed C# types.
	TMap<FCSFieldName, TSharedPtr<FCSManagedTypeDefinition>> RemovedManagedTypes;
	TSet<FCSFieldName> TypesPendingRemoval;
#endif
	
	TMap<FCSFieldName, TSharedPtr<FGCHandle>> ManagedTypeHandles;
	TArray<TSharedPtr<FGCHandle>> ManagedHandles;
	
	TSharedPtr<FGCHandle> AssemblyHandle;

	FString AssemblyFilePath;
	
	bool bIsLoading = false;
	bool bIsCollectible = false;
	
#if WITH_EDITORONLY_DATA
	UPROPERTY(Transient)
	TArray<TObjectPtr<UCSManagedAssembly>> DependentAssemblies;
#endif
};