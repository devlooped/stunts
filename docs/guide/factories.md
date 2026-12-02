---
title: Custom factories
---

# Custom factories

The source generator finds the stunts your code needs by looking at calls to methods marked
`[StuntGenerator]`: their generic type arguments are the stunt's base type and interfaces. The
`Stunt` class is just such a set of methods, compiled into your project:

```csharp
[StuntGenerator]
public static T Of<T>(params object?[] constructorArgs) => Create<T>(constructorArgs);

[StuntGenerator]
public static T Of<T, T1>(params object?[] constructorArgs) => Create<T>(constructorArgs, typeof(T1));
```

Your own API works the same way.

## Your own factory

Mark a factory that ends up creating stunts with `[StuntGenerator]`, and the generator writes the
stunts its callers ask for:

```csharp
public static class Stub
{
    [StuntGenerator]
    public static T Of<T>() => Stunt.For<T>()
        .AddBehavior(new RecordingBehavior())
        .AddBehavior(new DefaultEqualityBehavior())
        .AddBehavior(new DefaultValueBehavior())
        .ToObject();
}

ICalculator calc = Stub.Of<ICalculator>();
```

The attribute is needed for compile-time stunts only: with run-time proxies any factory works.

## Generic wrappers

A generic method that builds stunt types from its own type parameters is a *wrapper*, and must be
marked too (`ST016`, with a code fix that adds the attribute):

```csharp
[StuntGenerator]
static IDictionary<string, T> Create<T>() => Stunt.Of<IDictionary<string, T>>();

IDictionary<string, int> dictionary = Create<int>();
```

The generator follows wrappers, up to 8 levels and across referenced assemblies, and generates the
closed stunt each call site needs, here `IDictionary<string, int>`. Every generated stunt is a closed
type, so only the combinations your code uses are generated.

A wrapper:

- can't use the type parameters of its containing type (`ST017`): make them type parameters of the method;
- can't be virtual, abstract, an override or an interface member (`ST018`), since its callers couldn't know which implementation runs;
- can't recurse with different type arguments (`ST019`).

Local functions can be wrappers.

## Stunts only known at run time

A stunt type no call site reveals, such as one built from a run-time `Type`, is registered with an
assembly attribute anywhere in the project:

```csharp
[assembly: Stunt<IDictionary<string, DateTime>, IDisposable>]
```

Asking for a stunt that was not generated throws a `NotSupportedException` whose message has the
exact attribute to add.
