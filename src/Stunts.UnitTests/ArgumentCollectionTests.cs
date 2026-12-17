using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Xunit;

namespace Stunts.UnitTests
{
    public class ArgumentCollectionTests
    {
        static readonly MethodInfo valueTypeMethod = typeof(ArgumentCollectionTests).GetMethod(nameof(DoValueType), BindingFlags.Static | BindingFlags.Public)!;
        static readonly MethodInfo nullableValueTypeMethod = typeof(ArgumentCollectionTests).GetMethod(nameof(DoNullableValueType), BindingFlags.Static | BindingFlags.Public)!;
        static readonly MethodInfo referenceTypeMethod = typeof(ArgumentCollectionTests).GetMethod(nameof(DoReferenceType), BindingFlags.Static | BindingFlags.Public)!;
        static readonly MethodInfo multipleArgsMethod = typeof(ArgumentCollectionTests).GetMethod(nameof(DoMultiple), BindingFlags.Static | BindingFlags.Public)!;

        [Fact]
        public void ThrowsIfMismatchValuesLength()
            => Assert.Throws<TargetParameterCountException>(() => ArgumentCollection.Create(valueTypeMethod.GetParameters(), 5, "Foo"));

        [Fact]
        public void ThrowsIfNameNotFound()
            => Assert.Throws<KeyNotFoundException>(() => ArgumentCollection.Create(valueTypeMethod.GetParameters(), 5)["foo"]);

        [Fact]
        public void ThrowsIfIndexNotFound()
            => Assert.Throws<ArgumentOutOfRangeException>(() => ArgumentCollection.Create(valueTypeMethod.GetParameters(), 5)[42]);

        [Fact]
        public void ThrowsIfGetValueNameNotFound()
            => Assert.Throws<KeyNotFoundException>(() => ArgumentCollection.Create(valueTypeMethod.GetParameters(), 5).GetValue("foo"));

        [Fact]
        public void ThrowsIfGetValueIndexNotFound()
            => Assert.Throws<ArgumentOutOfRangeException>(() => ArgumentCollection.Create(valueTypeMethod.GetParameters(), 5).GetValue(42));

        [Fact]
        public void ThrowsIfSetValueNameNotFound()
            => Assert.Throws<KeyNotFoundException>(() => ArgumentCollection.Create(valueTypeMethod.GetParameters(), 5).SetValue("foo", 42));

        [Fact]
        public void ThrowsIfSetValueIndexNotFound()
            => Assert.Throws<ArgumentOutOfRangeException>(() => ArgumentCollection.Create(valueTypeMethod.GetParameters(), 5).SetValue(42, 42));

        [Fact]
        public void TypedSetRejectsUnknownName()
        {
            var arguments = ArgumentCollection.Create(valueTypeMethod.GetParameters(), 5);

            Assert.Throws<KeyNotFoundException>(() => arguments.Set("foo", 10));
            Assert.Equal(valueTypeMethod.GetParameters().Length, arguments.Count);
            Assert.Single(arguments);
            Assert.False(arguments.Contains("foo"));
        }

        [Fact]
        public void AccessValueByIndex()
        {
            var arguments = ArgumentCollection.Create(valueTypeMethod.GetParameters(), 5);

            Assert.Equal(5, arguments.GetValue(0));
        }

        [Fact]
        public void AccessValueByName()
        {
            var arguments = ArgumentCollection.Create(valueTypeMethod.GetParameters(), 5);

            Assert.Equal(5, arguments.GetValue("value"));

            arguments.SetValue("value", 10);

            Assert.Equal(10, arguments.Get<int>("value"));
        }

        [Fact]
        public void Count()
#pragma warning disable xUnit2013 // Do not use equality check to check for collection size.
            => Assert.Equal(1, ArgumentCollection.Create(valueTypeMethod.GetParameters(), 5).Count);
#pragma warning restore xUnit2013 // Do not use equality check to check for collection size.

        [Fact]
        public void GetTyped()
        {
            Assert.Equal(5, ArgumentCollection.Create(valueTypeMethod.GetParameters(), 5).Get<int>(0));
            Assert.Equal(5, ArgumentCollection.Create(valueTypeMethod.GetParameters(), 5).Get<int>("value"));

            // If nullable annotations are ignored and we request a nullable int, it should still work.
#nullable disable
            Assert.Equal((int?)null, ArgumentCollection.Create(nullableValueTypeMethod.GetParameters(), default(int?)).Get<int?>(0));
            Assert.Equal((int?)null, ArgumentCollection.Create(nullableValueTypeMethod.GetParameters(), default(int?)).Get<int?>("value"));
#nullable restore

            Assert.Equal("foo", ArgumentCollection.Create(referenceTypeMethod.GetParameters(), "foo").Get<string>(0));
            Assert.Equal("foo", ArgumentCollection.Create(referenceTypeMethod.GetParameters(), "foo").Get<string>("value"));
        }

        [Fact]
        public void GetOptionalTyped()
        {
            Assert.Equal(5, ArgumentCollection.Create(valueTypeMethod.GetParameters(), 5).GetNullable<int>(0));
            Assert.Equal(5, ArgumentCollection.Create(valueTypeMethod.GetParameters(), 5).GetNullable<int>("value"));

            Assert.Equal((int?)null, ArgumentCollection.Create<int?>(nullableValueTypeMethod.GetParameters(), null).GetNullable<int?>(0));
            Assert.Equal((int?)null, ArgumentCollection.Create<int?>(nullableValueTypeMethod.GetParameters(), null).GetNullable<int?>("value"));

            Assert.Equal("foo", ArgumentCollection.Create(referenceTypeMethod.GetParameters(), "foo").GetNullable<string>(0));
            Assert.Equal("foo", ArgumentCollection.Create(referenceTypeMethod.GetParameters(), "foo").GetNullable<string>("value"));

            Assert.Null(ArgumentCollection.Create<string>(referenceTypeMethod.GetParameters(), null).GetNullable<string>(0));
            Assert.Null(ArgumentCollection.Create<string>(referenceTypeMethod.GetParameters(), null).GetNullable<string>("value"));
        }

        [Fact]
        public void GetTypedThrowsIfNull()
        {
            Assert.Throws<ArgumentNullException>(() => new ArgumentCollection(new NullArgument(valueTypeMethod.GetParameters()[0])).Get<int>(0));
            Assert.Throws<ArgumentNullException>(() => new ArgumentCollection(new NullArgument(valueTypeMethod.GetParameters()[0])).Get<int>("value"));

            Assert.Throws<ArgumentNullException>(() => new ArgumentCollection(new ObjectArgument(referenceTypeMethod.GetParameters()[0], null)).Get<string>(0));
            Assert.Throws<ArgumentNullException>(() => new ArgumentCollection(new ObjectArgument(referenceTypeMethod.GetParameters()[0], null)).Get<string>("value"));
        }

        [Fact]
        public void GetTypedThrowsIfIncompatible()
        {
            Assert.Throws<ArgumentException>(() => ArgumentCollection.Create(referenceTypeMethod.GetParameters(), "foo").Get<int>(0));
            Assert.Throws<ArgumentException>(() => ArgumentCollection.Create(referenceTypeMethod.GetParameters(), "foo").Get<int>("value"));
        }

        [Fact]
        public void AddGetTyped()
        {
            var args = new ArgumentCollection(multipleArgsMethod.GetParameters())
            {
                { "message", "hello" },
                { "count", 25 },
                { "enabled", true },
            };

            Assert.Equal("hello", args.Get<string>("message"));
            Assert.Equal(25, args.Get<int>("count"));
            Assert.True(args.Get<bool>("enabled"));
        }

        [Fact]
        public void ArgumentHierarchyIsClosedToExternalAssemblies()
        {
            var ctors = typeof(Argument).GetConstructors(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
            var paramCtor = Assert.Single(ctors, c => c.GetParameters() is [var p] && p.ParameterType == typeof(ParameterInfo));
            Assert.True(paramCtor.IsFamilyAndAssembly);

            foreach (var ctor in ctors)
            {
                Assert.False(ctor.IsPublic);
                Assert.False(ctor.IsFamilyOrAssembly);
                if (ctor.IsFamily)
                {
                    var copyParam = Assert.Single(ctor.GetParameters());
                    Assert.Equal(typeof(Argument), copyParam.ParameterType);
                }
            }

            var checkValue = typeof(Argument).GetMethod("CheckValue", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
            Assert.NotNull(checkValue);
            Assert.True(checkValue.IsFamilyAndAssembly);

            var acceptsSignatureRef = typeof(Argument).GetMethod("AcceptsSignatureRef", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic);
            Assert.NotNull(acceptsSignatureRef);
            Assert.True(acceptsSignatureRef.IsFamilyAndAssembly);

            var framework = Path.GetDirectoryName(typeof(object).Assembly.Location)!;
            var references = new[]
            {
                typeof(object).Assembly.Location,
                Path.Combine(framework, "System.Runtime.dll"),
                typeof(Argument).Assembly.Location,
            }.Select(path => MetadataReference.CreateFromFile(path));

            const string source = """
                using System.Reflection;
                using Stunts;

                public sealed record CustomArgument : Argument
                {
                    public CustomArgument(ParameterInfo parameter) : base(parameter) { }

                    public override object? RawValue => null;

                    public override Argument WithRawValue(object? rawValue) => this;
                }

                public sealed record CopyCustomArgument : Argument
                {
                    public CopyCustomArgument(Argument original) : base(original) { }

                    public override object? RawValue => null;

                    public override Argument WithRawValue(object? rawValue) => this;
                }
                """;

            var compilation = CSharpCompilation.Create(
                "ExternalArgumentConsumer",
                new[] { CSharpSyntaxTree.ParseText(source, new CSharpParseOptions(LanguageVersion.Latest)) },
                references,
                new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));

            var errors = compilation.GetDiagnostics()
                .Where(d => d.Severity == DiagnosticSeverity.Error)
                .Select(d => d.Id)
                .ToHashSet();

            Assert.Contains("CS0122", errors);
            Assert.Contains("CS0534", errors);
        }

        public static void DoValueType(int value) { }
        public static void DoNullableValueType(int? value) { }
        public static void DoReferenceType(string value) { }
        public static void DoMultiple(string message, int count, bool enabled) { }

        sealed record NullArgument(ParameterInfo Parameter) : Argument(Parameter)
        {
            public override object? RawValue => null;

            public override Argument WithRawValue(object? rawValue) => this;

            private protected override void Closed() { }
        }
    }

    public class CustomType
    {
        public CustomType(int value) => Value = value;

        public int Value { get; }
    }
}