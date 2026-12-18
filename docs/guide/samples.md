---
title: Samples
---

# Samples

The [samples](https://github.com/devlooped/stunts/tree/main/samples/Samples) folder of the repository
shows a few interesting uses of Stunts, each as a set of tests:

{.table}
| Sample | What it shows |
| --- | --- |
| [Interface static adapter](https://github.com/devlooped/stunts/tree/main/samples/Samples/InterfaceStaticAdapter) | Forwarding calls to the matching members of a static class: an `IConsole` interface over `System.Console`. |
| [Dynamic target](https://github.com/devlooped/stunts/tree/main/samples/Samples/TargetInvocation) | Forwarding calls to a target object through the DLR (what backs C#'s `dynamic`), for fast late binding. |
| [Stubs](https://github.com/devlooped/stunts/blob/main/samples/Samples/Stubs.cs) | A `Stub.Of<T>` factory whose stunts have common behaviors already configured. |
| [Custom generator](https://github.com/devlooped/stunts/blob/main/samples/Samples/CustomGenerator.cs) | A custom stunt factory that adds a random return value for `int` members. |
| [Lorem ipsum defaults](https://github.com/devlooped/stunts/blob/main/samples/Samples/LoremIpsumDefaultValues.cs) | Configuring `DefaultValueBehavior` so every `string` property returns random lorem ipsum. |
| [Output helper logging](https://github.com/devlooped/stunts/blob/main/samples/Samples/OutputHelperLoggingBehavior.cs) | Logging every call of a stunt to the xUnit output. |
| [Memoization](https://github.com/devlooped/stunts/tree/main/samples/Samples/Memoization) | Caching results per stunt and per arguments. |
| [Resilience](https://github.com/devlooped/stunts/tree/main/samples/Samples/Resilience) | Retries, per-attempt timeouts and cancellation with a Polly `ResiliencePipeline` on `ProceedAround`. |
| [Debugging](https://github.com/devlooped/stunts/blob/main/samples/Samples/Debugging.cs) | The debugger displays of [Debugging](debugging.md). |
