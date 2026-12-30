using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.ExceptionServices;
using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Xunit;

namespace Stunts.UnitTests
{
    /// <summary>
    /// <c>next(call)</c> never throws: what a behavior or the member throws comes back as the
    /// exception of the return, on compiled and dynamic stunts alike. Direct calls of the member
    /// (<c>CreateInvokeReturn()</c>, <c>Invoke(target)</c>) still throw what the member throws.
    /// </summary>
    public class NextNeverThrowsTests
    {
        // The compiled stunts come from the real generator. The same runner creates dynamic stunts
        // when it is told to, with a DynamicStuntFactory as the ambient stunt factory.
        const string Source =
            """
            using System;
            using Stunts;
            using Xunit;

            public static class Origin
            {
                public static T Throw<T>(Exception error) => throw error;
            }

            public interface IMissing
            {
                int Add(int x, int y);
            }

            public class Calc
            {
                public Exception Error = new InvalidOperationException("member");

                public virtual int Add(int x, int y) => Origin.Throw<int>(Error);

                public virtual int Assign(int x, ref int y, out int z)
                {
                    y = x + 1;
                    z = x + 2;
                    return Origin.Throw<int>(Error);
                }
            }

            public static class Runner
            {
                static IDisposable Use(bool dynamic) => dynamic ? StuntFactory.UseAmbient(new DynamicStuntFactory()) : null;

                public static void NextReturnsTheFailure(bool dynamic, string kind, bool passThrough, bool replace)
                {
                    using var factory = Use(dynamic);
                    var error = new InvalidOperationException(kind);
                    IStunt stunt;
                    Func<int> call;
                    if (kind == "Missing")
                    {
                        var reference = Stunt.For<IMissing>();
                        IMissing missing = reference.ToObject();
                        stunt = reference;
                        call = () => missing.Add(1, 2);
                    }
                    else
                    {
                        var reference = Stunt.For<Calc>();
                        Calc calc = reference.ToObject();
                        calc.Error = error;
                        stunt = reference;
                        call = () => calc.Add(1, 2);
                    }

                    IMethodReturn observed = null;
                    stunt.AddBehavior((c, n) =>
                    {
                        observed = n(c);
                        return replace ? c.CreateValueReturn(42) : observed;
                    });
                    if (passThrough)
                        stunt.AddBehavior((c, n) => n(c));
                    if (kind == "AppliesTo")
                        stunt.AddBehavior((c, n) => n(c), c => Origin.Throw<bool>(error));
                    if (kind == "Execute")
                        stunt.AddBehavior((c, n) => Origin.Throw<IMethodReturn>(error));

                    if (replace)
                    {
                        Assert.Equal(42, call());
                    }
                    else
                    {
                        var thrown = Assert.ThrowsAny<Exception>(() => call());
                        Assert.Same(observed.Exception, thrown);
                        // The caller sees the stack trace of the original throw.
                        if (kind != "Missing")
                            Assert.Contains("Origin.Throw", thrown.StackTrace);
                    }

                    Assert.NotNull(observed);
                    if (kind == "Missing")
                        Assert.IsType<NotImplementedException>(observed.Exception);
                    else
                        Assert.Same(error, observed.Exception);
                }

                public static void DirectCallsThrow(bool dynamic)
                {
                    using var factory = Use(dynamic);
                    var error = new InvalidOperationException("member");
                    var other = new InvalidOperationException("target");
                    var target = new Calc { Error = other };
                    var stunt = Stunt.For<Calc>();
                    Calc calc = stunt.ToObject();
                    calc.Error = error;
                    IMethodReturn forwarded = null;
                    var ran = false;
                    stunt.AddBehavior((c, n) =>
                    {
                        Assert.Same(error, Assert.Throws<InvalidOperationException>(() => c.CreateInvokeReturn()));
                        Assert.Same(other, Assert.Throws<InvalidOperationException>(() => c.Invoke(target)));
                        Assert.Same(other, Assert.Throws<InvalidOperationException>(() => new TargetBehavior(target).Execute(c, n)));
                        forwarded = n(c);
                        ran = true;
                        return c.CreateValueReturn(7);
                    });
                    // Through the pipeline, the target's exception is the exception of the return.
                    stunt.AddBehavior(new TargetBehavior(target));

                    Assert.Equal(7, calc.Add(1, 2));
                    Assert.True(ran);
                    Assert.Same(other, forwarded.Exception);
                }

                public static string RefOutAfterThrow(bool dynamic, bool withBehavior)
                {
                    using var factory = Use(dynamic);
                    var stunt = Stunt.For<Calc>();
                    Calc calc = stunt.ToObject();
                    if (withBehavior)
                        stunt.AddBehavior((c, n) => n(c));

                    var y = 1;
                    var z = 2;
                    Assert.Throws<InvalidOperationException>(() => calc.Assign(5, ref y, out z));
                    return $"y={y},z={z}";
                }
            }
            """;

        static readonly Lazy<Assembly> Compiled = new(Compile);

        public static IEnumerable<object[]> Failures()
        {
            foreach (var dynamic in new[] { false, true })
                foreach (var kind in new[] { "Member", "AppliesTo", "Execute", "Missing" })
                    foreach (var passThrough in new[] { false, true })
                        foreach (var replace in new[] { false, true })
                            yield return new object[] { dynamic, kind, passThrough, replace };
        }

        [Theory]
        [MemberData(nameof(Failures))]
        public void NextReturnsTheFailure(bool dynamic, string kind, bool passThrough, bool replace)
            => Run(nameof(NextReturnsTheFailure), dynamic, kind, passThrough, replace);

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void DirectCallsThrowWhatTheMemberThrows(bool dynamic)
            => Run("DirectCallsThrow", dynamic);

        // Pins the 1.0 behavior: what the caller sees in ref and out arguments when the member
        // assigns them (y = 6, z = 7) and then throws. A 1.x change to it must be a deliberate one.
        // - A compiled stunt without behaviors calls the member directly with the caller's storage.
        // - A compiled stunt with behaviors leaves the ref argument as it was and the out argument
        //   with the default it initialized before running the pipeline.
        // - A dynamic stunt gets the values the member assigned to Castle's invocation, which
        //   copies its by-ref arguments back even when the call throws.
        [Theory]
        [InlineData(false, false, "y=6,z=7")]
        [InlineData(false, true, "y=1,z=0")]
        [InlineData(true, false, "y=6,z=7")]
        [InlineData(true, true, "y=6,z=7")]
        public void RefAndOutArgumentsAfterTheMemberThrows(bool dynamic, bool withBehavior, string expected)
            => Assert.Equal(expected, Run("RefOutAfterThrow", dynamic, withBehavior));

        [Fact]
        public void NullInvocationThrowsBeforeThePipelineRuns()
        {
            var method = typeof(object).GetMethod(nameof(ToString))!;
            ArgumentNullException? fromNext = null;
            var pipeline = new BehaviorPipeline((call, next) =>
            {
                fromNext = Assert.Throws<ArgumentNullException>(() => next(null!));
                return call.CreateValueReturn("");
            });

            Assert.Throws<ArgumentNullException>(() => pipeline.Invoke(null!));
            pipeline.Invoke(MethodInvocation.Create(new object(), method));

            Assert.NotNull(fromNext);
        }

        [Fact]
        public void ThrowOnExceptionRethrowsTheSameException()
        {
            var method = typeof(object).GetMethod(nameof(ToString))!;
            var error = new InvalidOperationException();
            var pipeline = new BehaviorPipeline((call, next) => throw error);
            var invocation = MethodInvocation.Create(new object(), method);

            Assert.Same(error, pipeline.Invoke(invocation).Exception);
            Assert.Same(error, Assert.Throws<InvalidOperationException>(() => pipeline.Invoke(invocation, throwOnException: true)));
        }

        static object? Run(string method, params object[] args)
        {
            try
            {
                return Compiled.Value.GetType("Runner")!.GetMethod(method)!.Invoke(null, args);
            }
            catch (TargetInvocationException ex) when (ex.InnerException != null)
            {
                ExceptionDispatchInfo.Capture(ex.InnerException).Throw();
                throw;
            }
        }

        static Assembly Compile()
        {
            var args = CSharpCommandLineParser.Default.Parse(
                File.ReadAllLines("csc.txt"), ThisAssembly.Project.MSBuildProjectDirectory, sdkDirectory: null);
            var parseOptions = ((CSharpParseOptions)args.ParseOptions)
                .WithLanguageVersion(LanguageVersion.Latest)
                .WithFeatures(Enumerable.Empty<KeyValuePair<string, string>>());
            var libs = new HashSet<string>(File.ReadAllLines("lib.txt"), StringComparer.OrdinalIgnoreCase)
                .Distinct(FileNameEqualityComparer.Default)
                .ToDictionary(x => Path.GetFileName(x));
            var metadata = args.MetadataReferences
                .Select(x => libs.TryGetValue(Path.GetFileName(x.Reference), out var lib)
                    ? MetadataReference.CreateFromFile(lib)
                    : MetadataReference.CreateFromFile(x.Reference));

            var compilation = CSharpCompilation.Create(
                nameof(NextNeverThrowsTests),
                new[]
                {
                    CSharpSyntaxTree.ParseText(File.ReadAllText("Stunt/Stunt.cs"), parseOptions, path: "Stunt.cs", encoding: Encoding.UTF8),
                    CSharpSyntaxTree.ParseText(File.ReadAllText("Stunt/Stunt.CompiledFactory.cs"), parseOptions, path: "Stunt.CompiledFactory.cs", encoding: Encoding.UTF8),
                    CSharpSyntaxTree.ParseText(Source, parseOptions, path: "NextNeverThrows.cs", encoding: Encoding.UTF8),
                },
                metadata,
                args.CompilationOptions.WithCryptoKeyFile(null).WithOutputKind(OutputKind.DynamicallyLinkedLibrary));

            GeneratorDriver driver = CSharpGeneratorDriver.Create(
                generators: new[] { new StuntGenerator().AsSourceGenerator() },
                parseOptions: parseOptions,
                optionsProvider: EditorConfigOptionsProvider.Create(Directory.EnumerateFiles(
                    Path.Combine(ThisAssembly.Project.MSBuildProjectDirectory, ThisAssembly.Project.IntermediateOutputPath),
                    "*.editorconfig", SearchOption.TopDirectoryOnly)));
            driver.RunGeneratorsAndUpdateCompilation(compilation, out var updated, out var diagnostics);

            Assert.Empty(diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error));
            var errors = updated.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error).ToArray();
            Assert.True(errors.Length == 0, string.Join(Environment.NewLine, errors.Select(e => e.ToString())));

            return updated.Emit();
        }
    }
}
