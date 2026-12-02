; Shipped analyzer releases
; https://github.com/dotnet/roslyn-analyzers/blob/main/src/Microsoft.CodeAnalysis.Analyzers/ReleaseTrackingAnalyzers.Help.md

## Release 1.0.0

### New Rules

Rule ID | Category | Severity | Notes
--------|----------|----------|-------
ST001 | Build | Error | Base type must be first
ST002 | Build | Error | Multiple base types specified
ST003 | Build | Error | Invalid sealed base type
ST004 | Build | Error | Invalid enum base type
ST006 | Build | Error | Invalid base type
ST007 | Build | Error | Invalid generator attribute
ST008 | Build | Error | Containing type is not partial
ST009 | Build | Error | Ref structs and pointers require compile-time stunts
ST010 | Build | Error | Delegate type combined with other types
ST012 | Build | Error | Interface member is inaccessible
ST013 | Build | Error | Unsupported CLR signature
ST015 | Build | Warning | Stunt member requires dynamic code
ST016 | Build | Error | Generic stunt wrapper must be a generator method
ST017 | Build | Error | Stunt types cannot use type parameters of a containing type
ST018 | Build | Error | Generic stunt wrapper cannot be virtual
ST019 | Build | Error | Generic stunt wrapper cannot be closed
ST020 | Build | Error | Compile-time stunts require C# 9 or later
ST021 | Build | Error | Stunts cannot be nested in generic types
ST022 | Build | Error | Syntax-only processor reads untracked inputs
ST023 | Build | Error | Ref structs require .NET 9 and C# 13
ST025 | Build | Error | Interface has static abstract members
ST026 | Build | Error | File-local type cannot be proxied
ST027 | Build | Error | Stunt generation failed
