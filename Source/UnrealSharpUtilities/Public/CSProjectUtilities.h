#pragma once

struct FCSLoadOrderManifest
{
	FString Name;
	int32 Priority = 0;
	bool bCollectible = true;
	TArray<FString> AssemblyNames;
	
	bool ContainsAssembly(const FString& AssemblyName) const
	{
		return AssemblyNames.Contains(AssemblyName) || (AssemblyName.EndsWith(TEXT(".dll")) && AssemblyNames.Contains(FPaths::GetBaseFilename(AssemblyName)));
	}
};

namespace UnrealSharp::Project
{
	UNREALSHARPUTILITIES_API void DiscoverLoadOrderManifests(TArray<FCSLoadOrderManifest>& OutManifests);
	UNREALSHARPUTILITIES_API bool IsAssemblyInAnyManifest(const FString& AssemblyName);
	UNREALSHARPUTILITIES_API void GetAllProjectPaths(TArray<FString>& ProjectPaths);
	UNREALSHARPUTILITIES_API FString GetUserManagedProjectName();
}
