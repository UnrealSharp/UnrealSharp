// Fill out your copyright notice in the Description page of Project Settings.


#include "DefaultGenerators/CSTraceTypeQueryGlueGenerator.h"

#include "UnrealSharpRuntimeGlue.h"
#include "Utilities/CSEditorUtilities.h"

#if WITH_DEV_AUTOMATION_TESTS
#include "Misc/AutomationTest.h"
#endif

namespace
{
// Preserve existing valid names, but never emit duplicate/empty C# identifiers.
// The numeric enum value remains the engine query index, not the name suffix.
FString MakeUniqueChannelIdentifier(const FString& OriginalName, int32 QueryIndex, TSet<FString>& UsedNames)
{
	FString BaseName = FCSEditorUtilities::ReplaceSpecialCharacters(OriginalName);
	bool bHasLetterOrDigit = false;
	for (TCHAR Character : BaseName)
	{
		bHasLetterOrDigit |= (Character >= TEXT('a') && Character <= TEXT('z'))
			|| (Character >= TEXT('A') && Character <= TEXT('Z'))
			|| (Character >= TEXT('0') && Character <= TEXT('9'));
	}
	if (!bHasLetterOrDigit)
	{
		BaseName = FString::Printf(TEXT("Channel_%d"), QueryIndex);
	}
	else if (FChar::IsDigit(BaseName[0]))
	{
		BaseName = TEXT("_") + BaseName;
	}

	FString Identifier = BaseName;
	int32 CollisionIndex = 0;
	while (UsedNames.Contains(Identifier))
	{
		Identifier = CollisionIndex == 0
			? FString::Printf(TEXT("%s_%d"), *BaseName, QueryIndex)
			: FString::Printf(TEXT("%s_%d_%d"), *BaseName, QueryIndex, CollisionIndex);
		++CollisionIndex;
	}
	UsedNames.Add(Identifier);
	return Identifier;
}
}

#if WITH_DEV_AUTOMATION_TESTS
IMPLEMENT_SIMPLE_AUTOMATION_TEST(FCSCollisionChannelIdentifierTest,
	"UnrealSharp.RuntimeGlue.CollisionChannelIdentifiers",
	EAutomationTestFlags::EditorContext | EAutomationTestFlags::EngineFilter)

bool FCSCollisionChannelIdentifierTest::RunTest(const FString& Parameters)
{
	TSet<FString> UsedNames = {TEXT("Visibility"), TEXT("Camera"), TEXT("ETraceChannel"), TEXT("value__")};
	TestEqual(TEXT("Preserve an existing ASCII name"), MakeUniqueChannelIdentifier(TEXT("Interaction"), 2, UsedNames), FString(TEXT("Interaction")));
	TestEqual(TEXT("First Chinese name"), MakeUniqueChannelIdentifier(TEXT("交互检测"), 2, UsedNames), FString(TEXT("Channel_2")));
	TestEqual(TEXT("Second Chinese name must not collide"), MakeUniqueChannelIdentifier(TEXT("蹲伏检测"), 3, UsedNames), FString(TEXT("Channel_3")));
	TestEqual(TEXT("Leading digit"), MakeUniqueChannelIdentifier(TEXT("9mm"), 4, UsedNames), FString(TEXT("_9mm")));
	TestEqual(TEXT("Empty metadata fallback"), MakeUniqueChannelIdentifier(TEXT(""), 5, UsedNames), FString(TEXT("Channel_5")));
	TestEqual(TEXT("Reserved keyword is escaped at emission"), MakeUniqueChannelIdentifier(TEXT("class"), 6, UsedNames), FString(TEXT("class")));
	TestEqual(TEXT("Do not collide with builtins"), MakeUniqueChannelIdentifier(TEXT("Visibility"), 7, UsedNames), FString(TEXT("Visibility_7")));
	UsedNames.Add(TEXT("Channel_3_8"));
	TestEqual(TEXT("Suffix collision"), MakeUniqueChannelIdentifier(TEXT("Channel_3"), 8, UsedNames), FString(TEXT("Channel_3_8_1")));
	TestEqual(TEXT("Special character collision A"), MakeUniqueChannelIdentifier(TEXT("A-B"), 9, UsedNames), FString(TEXT("A_B")));
	TestEqual(TEXT("Special character collision B"), MakeUniqueChannelIdentifier(TEXT("A B"), 10, UsedNames), FString(TEXT("A_B_10")));
	return true;
}
#endif

void UCSTraceTypeQueryGlueGenerator::Initialize()
{
	UCollisionProfile* CollisionProfile = UCollisionProfile::Get();
	CollisionProfile->LoadProfileConfig(true);

	CollisionProfile->OnLoadProfileConfig.AddUObject(this, &ThisClass::OnCollisionProfileChanged);

	ProcessCollisionProfile();
}

void UCSTraceTypeQueryGlueGenerator::OnCollisionProfileChanged(UCollisionProfile* CollisionProfile)
{
	GEditor->GetTimerManager()->SetTimerForNextTick(FTimerDelegate::CreateUObject(this, &ThisClass::ProcessCollisionProfile));
}

void UCSTraceTypeQueryGlueGenerator::ProcessCollisionProfile()
{
	UCollisionProfile* CollisionProfile = UCollisionProfile::Get();

	FCSScriptBuilder ScriptBuilder(FCSScriptBuilder::IndentType::Tabs);
	ScriptBuilder.AppendLine();
	ScriptBuilder.AppendLine(TEXT("using UnrealSharp.Engine;"));
	ScriptBuilder.AppendLine(TEXT("using UnrealSharp.Core;"));
	ScriptBuilder.AppendLine();
	
	ScriptBuilder.AppendLine(TEXT("public enum ETraceChannel"));
	ScriptBuilder.OpenBrace();

	// Hardcoded values for Visibility and Camera. See CollisionProfile.cpp:356
	{
		ScriptBuilder.AppendLine(TEXT("Visibility = 0,"));
		ScriptBuilder.AppendLine(TEXT("Camera = 1,"));
	}

	UEnum* TraceTypeQueryEnum = StaticEnum<ETraceTypeQuery>();
	constexpr int32 NumChannels = TraceTypeQuery_MAX;
	constexpr int32 StartIndex = 2;
	TSet<FString> UsedTraceNames = {TEXT("Visibility"), TEXT("Camera"), TEXT("ETraceChannel"), TEXT("value__")};

	for (int i = StartIndex; i < NumChannels; i++)
	{
		if (TraceTypeQueryEnum->HasMetaData(TEXT("Hidden"), i) || i == NumChannels - 1)
		{
			continue;
		}

		FString ChannelName = TraceTypeQueryEnum->GetMetaData(TEXT("ScriptName"), i);
		ChannelName.RemoveFromStart(TEXT("ECC_"));

		ChannelName = MakeUniqueChannelIdentifier(ChannelName, i, UsedTraceNames);
		// Verbatim identifiers also support C# keywords without changing the name.
		ScriptBuilder.AppendLine(FString::Printf(TEXT("@%s = %d,"), *ChannelName, i));
	}

	ScriptBuilder.CloseBrace();

	UEnum* ObjectTypeEnum = StaticEnum<EObjectTypeQuery>();

	ScriptBuilder.AppendLine();
	ScriptBuilder.AppendLine(TEXT("public enum EObjectChannel"));
	ScriptBuilder.OpenBrace();
	TSet<FString> UsedObjectNames = {TEXT("EObjectChannel"), TEXT("value__")};

	for (int32 i = 0; i < ObjectTypeQuery_MAX; i++)
	{
		FString ObjectTypeName = ObjectTypeEnum->GetMetaData(TEXT("ScriptName"), i);

		if (ObjectTypeName.IsEmpty())
		{
			continue;
		}
		
		ObjectTypeName.RemoveFromStart(TEXT("ECC_"));
		ObjectTypeName = MakeUniqueChannelIdentifier(ObjectTypeName, i, UsedObjectNames);
		ScriptBuilder.AppendLine(FString::Printf(TEXT("@%s = %d,"), *ObjectTypeName, i));
	}

	ScriptBuilder.CloseBrace();
	ScriptBuilder.AppendLine();
	
	ScriptBuilder.AppendLine(TEXT("public static class CollisionProfiles"));
	ScriptBuilder.OpenBrace();

	for (int i = 0; i < CollisionProfile->GetNumOfProfiles(); ++i)
	{
		const FCollisionResponseTemplate* Template = CollisionProfile->GetProfileByIndex(i);
		FString ProfileName = Template->Name.ToString();
		FString Code = FString::Printf(TEXT("public static readonly FName %s = new(\"%s\");"), *ProfileName, *ProfileName);
		ScriptBuilder.AppendLine(Code);
	}
	
	ScriptBuilder.CloseBrace();
	
	ScriptBuilder.AppendLine();
	
	ScriptBuilder.AppendLine(TEXT("public static class QueryChannelConverter"));
	ScriptBuilder.OpenBrace();
	
	ScriptBuilder.AppendLine(TEXT("public static ETraceTypeQuery ToTraceQuery(this ETraceChannel traceChannel) => (ETraceTypeQuery)traceChannel;"));
	ScriptBuilder.AppendLine(TEXT("public static ETraceChannel ToTraceChannel(this ETraceTypeQuery traceTypeQuery) => (ETraceChannel)traceTypeQuery;"));
	
	ScriptBuilder.AppendLine(TEXT("public static EObjectTypeQuery ToObjectQuery(this EObjectChannel objectChannel) => (EObjectTypeQuery)objectChannel;"));
	ScriptBuilder.AppendLine(TEXT("public static EObjectChannel ToObjectChannel(this EObjectTypeQuery objectTypeQuery) => (EObjectChannel)objectTypeQuery;"));
	
	ScriptBuilder.CloseBrace();

	SaveRuntimeGlue(ScriptBuilder, TEXT("TraceChannel"));
}
