#include "CSManagedCallStack.h"

#include "UObject/Class.h"
#include "UObject/NameTypes.h"

#if PLATFORM_WINDOWS
#include "Windows/AllowWindowsPlatformTypes.h"
#include <excpt.h>
#include "Windows/HideWindowsPlatformTypes.h"
#endif

namespace
{
constexpr int32 MaxShadowManagedDepth = 64;

struct FThreadShadowManagedStack
{
	FCSManagedCallEntry Entries[MaxShadowManagedDepth];
	int32 Depth = 0;
};

thread_local FThreadShadowManagedStack GThreadManagedStack;

void SanitizeSegment(TCHAR* Text)
{
	if (!Text)
	{
		return;
	}
	for (TCHAR* P = Text; *P != TCHAR('\0'); ++P)
	{
		if (*P == TEXT('|') || *P == TEXT('\r') || *P == TEXT('\n') || *P == TEXT('\t'))
		{
			*P = TEXT(' ');
		}
	}
}

bool TryFormatEntryRaw(const FCSManagedCallEntry& Entry, TCHAR* OutSymbol, int32 OutSymbolChars)
{
	if (!OutSymbol || OutSymbolChars <= 1)
	{
		return false;
	}
	OutSymbol[0] = TCHAR('\0');

	TCHAR ClassName[FName::StringBufferSize] = {};
	TCHAR FuncName[FName::StringBufferSize] = {};

	bool bHasClass = false;
	bool bHasFunc = false;

	if (Entry.OwnerClass)
	{
		const FName Name = Entry.OwnerClass->GetFName();
		if (!Name.IsNone())
		{
			Name.ToString(ClassName);
			SanitizeSegment(ClassName);
			bHasClass = ClassName[0] != TCHAR('\0');
		}
	}

	if (Entry.Function)
	{
		const FName Name = Entry.Function->GetFName();
		if (!Name.IsNone())
		{
			Name.ToString(FuncName);
			SanitizeSegment(FuncName);
			bHasFunc = FuncName[0] != TCHAR('\0');
		}
	}

	if (bHasClass && bHasFunc)
	{
		FCString::Snprintf(OutSymbol, OutSymbolChars, TEXT("%s::%s"), ClassName, FuncName);
		return true;
	}
	if (bHasFunc)
	{
		FCString::Strncpy(OutSymbol, FuncName, OutSymbolChars);
		return true;
	}
	if (bHasClass)
	{
		FCString::Strncpy(OutSymbol, ClassName, OutSymbolChars);
		return true;
	}
	if (Entry.FallbackLabel && Entry.FallbackLabel[0] != TCHAR('\0'))
	{
		FCString::Strncpy(OutSymbol, Entry.FallbackLabel, OutSymbolChars);
		SanitizeSegment(OutSymbol);
		return OutSymbol[0] != TCHAR('\0');
	}
	return false;
}

bool SafeFormatEntry(const FCSManagedCallEntry& Entry, TCHAR* OutSymbol, int32 OutSymbolChars)
{
#if PLATFORM_WINDOWS && !PLATFORM_SEH_EXCEPTIONS_DISABLED
	__try
	{
		return TryFormatEntryRaw(Entry, OutSymbol, OutSymbolChars);
	}
	__except (EXCEPTION_EXECUTE_HANDLER)
	{
		if (Entry.FallbackLabel && Entry.FallbackLabel[0] != TCHAR('\0'))
		{
			FCString::Strncpy(OutSymbol, Entry.FallbackLabel, OutSymbolChars);
			return true;
		}
		return false;
	}
#else
	return TryFormatEntryRaw(Entry, OutSymbol, OutSymbolChars);
#endif
}
}

void FCSManagedCallStack::Push(const UClass* OwnerClass, const UFunction* Function, const TCHAR* FallbackLabel)
{
	const int32 Index = GThreadManagedStack.Depth;
	if (Index >= 0 && Index < MaxShadowManagedDepth)
	{
		GThreadManagedStack.Entries[Index] = FCSManagedCallEntry{OwnerClass, Function, FallbackLabel};
	}
	++GThreadManagedStack.Depth;
}

void FCSManagedCallStack::Pop()
{
	if (GThreadManagedStack.Depth > 0)
	{
		--GThreadManagedStack.Depth;
	}
}

int32 FCSManagedCallStack::CopyCurrentThreadStack(TCHAR* OutBuffer, int32 BufferChars)
{
	if (!OutBuffer || BufferChars <= 1)
	{
		return 0;
	}
	OutBuffer[0] = TCHAR('\0');

	const int32 RawDepth = GThreadManagedStack.Depth;
	if (RawDepth <= 0)
	{
		return 0;
	}

	const int32 Count = RawDepth < MaxShadowManagedDepth ? RawDepth : MaxShadowManagedDepth;
	int32 Written = 0;

	for (int32 i = Count - 1; i >= 0; --i)
	{
		TCHAR Symbol[512] = {};
		if (!SafeFormatEntry(GThreadManagedStack.Entries[i], Symbol, UE_ARRAY_COUNT(Symbol)))
		{
			continue;
		}

		TCHAR Line[640] = {};
		const int32 LineLen = FCString::Snprintf(
			Line,
			UE_ARRAY_COUNT(Line),
			TEXT("shadow | UnrealSharp | %s | | 0\n"),
			Symbol);
		if (LineLen <= 0)
		{
			continue;
		}

		const int32 Remaining = BufferChars - 1 - Written;
		if (LineLen > Remaining)
		{
			break;
		}
		FMemory::Memcpy(OutBuffer + Written, Line, static_cast<SIZE_T>(LineLen) * sizeof(TCHAR));
		Written += LineLen;
	}

	OutBuffer[Written] = TCHAR('\0');
	return Written;
}

extern "C" DLLEXPORT int32 UnrealSharp_CopyCurrentThreadManagedCallStack(TCHAR* OutBuffer, int32 BufferChars)
{
	return FCSManagedCallStack::CopyCurrentThreadStack(OutBuffer, BufferChars);
}
