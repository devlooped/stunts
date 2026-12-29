# Stunts Diagnostics (`ST001`–`ST028`)

| Id | Severity | Meaning & Resolution |
| --- | --- | --- |
| `ST001` | Error | Base type must be first. Put the class first in `T, T1..T8`, followed by interfaces. |
| `ST002` | Error | Multiple base types specified. Pass at most one class; remaining type arguments must be interfaces. |
| `ST003` | Error | Invalid sealed base type. Proxy an interface the sealed class implements instead. |
| `ST004` | Error | Invalid enum base type. Enums cannot be proxied. |
| `ST005` | Reserved | Not reported (legacy pointer diagnostic; pointers are supported under `AllowUnsafeBlocks`). |
| `ST006` | Error | Invalid base type. The generated subclass needs an accessible constructor. For internal constructors, check `StuntsProjectInternals` and `StuntsAccessInternals`. |
| `ST007` | Error | Invalid generator attribute. Configured custom generator attribute is missing from the compilation. |
| `ST008` | Error | Containing type is not `partial`. Make enclosing type `partial` when proxying a private/protected nested type from within it (code fix available). |
| `ST009` | Error | Ref structs and pointers require compile-time stunts and `AllowUnsafeBlocks=true`. |
| `ST010` | Error | Delegate type combined with other types. Pass the delegate as the sole type argument. |
| `ST011` | Warning | Compile-time stunts are disabled or unsupported (e.g., VB). Install `Stunts.DynamicProxy`. |
| `ST012` | Error | For an inaccessible internal interface member, check `StuntsProjectInternals`, `StuntsAccessInternals` or `InternalsVisibleTo`. |
| `ST013` | Error | Unsupported CLR signature (`TypedReference`, `ArgIterator`, `RuntimeArgumentHandle`, or `ref` return of ref struct/pointer). Return ref structs by value. |
| `ST014` | Warning | Native AOT requires compile-time stunts (`EnableCompileTimeStunts=true`; remove `Stunts.DynamicProxy`). |
| `ST015` | Warning | Generated dispatch still calls `MakeGenericMethod` (use by-value or non-generic members) or an `IQueryable` default requires dynamic code (register a typed `DefaultValueProvider` factory). |
| `ST016` | Error | Generic stunt wrapper must be marked `[StuntGenerator]` (code fix available). |
| `ST017` | Error | Generic stunt types cannot use type parameters of a containing type; hoist to method type parameters. |
| `ST018` | Error | Generic stunt wrapper cannot be `virtual`, `abstract`, `override`, or an interface member. |
| `ST019` | Error | Generic stunt wrapper cannot be closed (recursive with differing type args or wrapper chain depth > 8). |
| `ST020` | Error | Compile-time stunts require C# 9+ (`ModuleInitializer` support); set `LangVersion` >= 9 or install `Stunts.DynamicProxy`. |
| `ST021` | Error | Stunts cannot be nested inside generic types; make the nested type `internal` or `public` or move out of the generic container. |
| `ST022` | Error | `[SyntaxOnlyProcessor]` reads semantic inputs (`Compilation`, `SemanticModel`, `ISymbol`, `IOperation`); remove semantic access or drop the attribute. |
| `ST023` | Error | Ref structs in stunt signatures require `.NET 9+` and `C# 13+`. |
| `ST024` | Error | `tools/5.0/Stunts.CompiledProxy.dll` missing; restore packages or install `Stunts.DynamicProxy`. |
| `ST025` | Error | Interface has `static abstract` members, which cannot be proxied through an instance pipeline. |
| `ST026` | Error | `file`-local types cannot be proxied from generated files; make the type `internal` or `public`. |
| `ST027` | Error | Unexpected generation failure for a single stunt (other stunts continue generating). |
| `ST028` | Error | `Stunt.cs` requires `C# 8+`. Set `LangVersion` >= 8 (`9+` for compile-time stunts). |
