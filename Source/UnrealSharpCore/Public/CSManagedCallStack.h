#pragma once

#include "CoreMinimal.h"

class UClass;
class UFunction;

struct FCSManagedCallEntry
{
	const UClass* OwnerClass = nullptr;
	const UFunction* Function = nullptr;
	const TCHAR* FallbackLabel = nullptr;
};

class UNREALSHARPCORE_API FCSManagedCallStack
{
public:
	static void Push(const UClass* OwnerClass, const UFunction* Function, const TCHAR* FallbackLabel = nullptr);
	static void Pop();

	// Writes the current thread's shadow managed entry stack from top to bottom
	// into OutBuffer in CrashReportKit's pipe-delimited format:
	//   shadow | UnrealSharp | <Class>::<Function> | | 0\n
	// Safe to invoke from crash handlers (no heap allocations, SEH-protected reads on Windows).
	static int32 CopyCurrentThreadStack(TCHAR* OutBuffer, int32 BufferChars);
};

struct FCSManagedCallStackScope
{
	FCSManagedCallStackScope(const UClass* OwnerClass, const UFunction* Function, const TCHAR* FallbackLabel = nullptr)
	{
		FCSManagedCallStack::Push(OwnerClass, Function, FallbackLabel);
	}

	~FCSManagedCallStackScope()
	{
		FCSManagedCallStack::Pop();
	}

	FCSManagedCallStackScope(const FCSManagedCallStackScope&) = delete;
	FCSManagedCallStackScope& operator=(const FCSManagedCallStackScope&) = delete;
};

extern "C" DLLEXPORT int32 UnrealSharp_CopyCurrentThreadManagedCallStack(TCHAR* OutBuffer, int32 BufferChars);
