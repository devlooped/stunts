---
title: Diagnostics
---

# Diagnostics

The analyzers and build targets of the `Stunts` package report problems at the call that asks for
the stunt, at build time.

{.table}
| Id | Severity | Title | What to do |
| --- | --- | --- | --- |
| <a id="st001"></a>`ST001` | Error | Base type must be first | Put the class first in the type arguments, as in a C# type declaration. |
| <a id="st002"></a>`ST002` | Error | Multiple base types specified | Pass at most one class; the other type arguments are interfaces. |
| <a id="st003"></a>`ST003` | Error | Invalid sealed base type | A sealed class can't be derived from. Use an interface it implements. |
| <a id="st004"></a>`ST004` | Error | Invalid enum base type | Enums can't be proxied. |
| <a id="st005"></a>`ST005` | | Reserved | Not reported. It was the error for pointer signatures, which are supported now (see `ST009`), and the id is not reused. |
| <a id="st006"></a>`ST006` | Error | Invalid base type | The generated subclass needs an accessible constructor. For an internal constructor, check [project internals](generation.md#internal-types-and-members). |
| <a id="st007"></a>`ST007` | Error | Invalid generator attribute | The configured generator attribute isn't in the compilation. |
| <a id="st008"></a>`ST008` | Error | Containing type is not partial | A private or protected nested type is proxied from inside its containing type: make that type `partial`. |
| <a id="st009"></a>`ST009` | Error | Ref structs and pointers require compile-time stunts | Enable compile-time stunts. The `Stunts` package sets `AllowUnsafeBlocks` to `true`: a project that sets it to `false` gets this error too. |
| <a id="st010"></a>`ST010` | Error | Delegate type combined with other types | A delegate stunt has the delegate as its only type argument. |
| <a id="st011"></a>`ST011` | Warning | Compile-time stunts are disabled or not supported | Install Stunts.DynamicProxy for run-time stunts. Always the case for Visual Basic. Only reported to projects that reference Stunts or Stunts.DynamicProxy themselves. |
| <a id="st012"></a>`ST012` | Error | Interface member is inaccessible | The stunt cannot implement an abstract interface member. For an internal setter, check [project internals](generation.md#internal-types-and-members). |
| <a id="st013"></a>`ST013` | Error | Unsupported CLR signature | `TypedReference`, `ArgIterator` and `RuntimeArgumentHandle` can't go through the pipeline, and neither can a ref struct or pointer returned by reference (`ref Span<int>`): return it by value. |
| <a id="st014"></a>`ST014` | Warning | Native AOT requires compile-time stunts | Set `EnableCompileTimeStunts` to `true`. See [Native AOT](aot.md). |
| <a id="st015"></a>`ST015` | Warning | Stunt member requires dynamic code | See the alternatives in [Native AOT](aot.md#warnings). |
| <a id="st016"></a>`ST016` | Error | Generic stunt wrapper must be a generator method | Mark the wrapper `[StuntGenerator]` (code fix available). See [Custom factories](factories.md#generic-wrappers). |
| <a id="st017"></a>`ST017` | Error | Stunt types cannot use type parameters of a containing type | Make them type parameters of a `[StuntGenerator]` method. |
| <a id="st018"></a>`ST018` | Error | Generic stunt wrapper cannot be virtual | Make the wrapper non-virtual, and not an interface member. |
| <a id="st019"></a>`ST019` | Error | Generic stunt wrapper cannot be closed | Remove recursion with different type arguments, or chains deeper than 8 wrappers. |
| <a id="st020"></a>`ST020` | Error | Compile-time stunts require C# 9 or later | Set `LangVersion` to 9 or later, or use Stunts.DynamicProxy, which needs C# 8 or later. |
| <a id="st021"></a>`ST021` | Error | Stunts cannot be nested in generic types | Make the nested type internal or public. |
| <a id="st022"></a>`ST022` | Error | Syntax-only processor reads untracked inputs | For custom generator processors marked `[SyntaxOnlyProcessor]`: stop reading semantic inputs, or remove the attribute. |
| <a id="st023"></a>`ST023` | Error | Ref structs require .NET 9 and C# 13 | Target .NET 9 or later, set `LangVersion` to 13 or later, or both: the message says which. Non-abstract virtual ref-struct members on base classes are skipped automatically instead of reporting `ST023`. |
| <a id="st024"></a>`ST024` | Error | Stunts.CompiledProxy generator not found | The `Stunts` package's `tools/5.0/Stunts.CompiledProxy.dll` is missing. Restore packages, or install `Stunts.DynamicProxy` for run-time stunts. |
| <a id="st025"></a>`ST025` | Error | Interface has static abstract members | `static abstract` interface members cannot be implemented through an instance behavior pipeline. Proxy a non-static-abstract interface, or a derived interface or class that provides an unambiguous implementation. |
| <a id="st026"></a>`ST026` | Error | File-local type cannot be proxied | Types declared with the `file` modifier are inaccessible from generated source files. Make the type `internal` or `public`. |
| <a id="st027"></a>`ST027` | Error | Stunt generation failed | Generating a single stunt threw an unexpected error while other stunts continued generating. Inspect the message and report a bug with the target type declaration. |
| <a id="st028"></a>`ST028` | Error | Stunt.cs requires C# 8 or later | Set `LangVersion` to 8 or later (9 or later for compile-time stunts), or `IncludeStuntApi` to `false` if the project creates no stunts. .NET Framework and `netstandard2.0` projects default to C# 7.3. Only reported to projects that reference Stunts or Stunts.DynamicProxy themselves. |

An invalid stunt doesn't stop the others from being generated: fix the reported calls, and the rest
of the project already has its stunts.
