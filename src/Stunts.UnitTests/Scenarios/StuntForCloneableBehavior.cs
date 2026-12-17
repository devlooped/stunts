#pragma warning disable IDE0079
#pragma warning disable CS0436
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.ExceptionServices;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.VisualBasic;
using Xunit;

namespace Stunts.Scenarios.StuntForCloneable
{
    public interface IService
    {
        string Get() => "ok";
    }

    public class ServiceBase
    {
        public ServiceBase() => Seen = Get();

        public string Seen { get; }

        public virtual string Get() => "base";
    }

    public interface IWork
    {
        int Compute(int value);
    }

    public interface IPerson
    {
        string Name { get; set; }
    }

    public sealed class CounterBehavior : IStuntBehavior, ICloneable
    {
        public int Calls { get; private set; }

        public int Clones { get; private set; }

        public bool AppliesTo(IMethodInvocation invocation) => !invocation.MethodBase.IsConstructor;

        public IMethodReturn Execute(IMethodInvocation invocation, NextHandler next)
        {
            Calls++;
            return next(invocation);
        }

        public object Clone()
        {
            Clones++;
            return new CounterBehavior();
        }
    }

    public sealed class InvalidCloneBehavior : IStuntBehavior, ICloneable
    {
        public bool AppliesTo(IMethodInvocation invocation) => true;

        public IMethodReturn Execute(IMethodInvocation invocation, NextHandler next)
            => next(invocation);

        public object Clone() => new object();
    }

    /// <summary>
    /// Stunt.For&lt;T&gt;() runs the exact behavior instances added by the caller without cloning
    /// ICloneable behaviors, while Stunt.Builder() continues cloning ICloneable behaviors per built stunt.
    /// </summary>
    public class Test : IRunnable
    {
        public void Run()
        {
            StuntFor_RunsTheExactCloneableInstanceAdded();
            StuntFor_RunsExactCloneableInstanceDuringBaseConstructorVirtualCall();
            StuntFor_PreservesBuiltInCloneableBehaviors();
            StuntFor_FactoryRunsOnceOnToObjectWithoutCloningCreatedBehavior();
            StuntFor_GenericAddBehaviorRunsOnToObject();
            StuntBuilder_ClonesCloneableBehaviorsAcrossBuiltStunts();
        }

        public void StuntFor_RunsTheExactCloneableInstanceAdded()
        {
            var counter = new CounterBehavior();
            var stunt = Stunt.For<IService>().AddBehavior(counter);
            stunt.ToObject().Get();

            Assert.Equal(1, counter.Calls);
            Assert.Equal(0, counter.Clones);
            Assert.Contains(counter, stunt.Behaviors);
            Assert.Same(counter, Assert.Single(stunt.Behaviors));
        }

        public void StuntFor_RunsExactCloneableInstanceDuringBaseConstructorVirtualCall()
        {
            var counter = new CounterBehavior();
            var stunt = Stunt.For<ServiceBase>().AddBehavior(counter);

            ServiceBase service = stunt.ToObject();

            Assert.Equal("base", service.Seen);
            Assert.Equal(1, counter.Calls);
            Assert.Equal(0, counter.Clones);
            Assert.Contains(counter, stunt.Behaviors);

            Assert.Equal("base", service.Get());
            Assert.Equal(2, counter.Calls);
            Assert.Equal(0, counter.Clones);
        }

        public void StuntFor_PreservesBuiltInCloneableBehaviors()
        {
            var synchronized = new SynchronizedBehavior();
            var syncStunt = Stunt.For<IWork>()
                .AddBehavior(synchronized)
                .AddBehavior(new DefaultValueBehavior());
            IWork syncWork = syncStunt.ToObject();

            Assert.Equal(0, syncWork.Compute(1));
            Assert.Contains(synchronized, syncStunt.Behaviors);
            Assert.Same(synchronized, syncStunt.Behaviors[0]);

            var cacheCalls = 0;
            var cache = new CacheBehavior();
            var cacheStunt = Stunt.For<IWork>()
                .AddBehavior(cache)
                .AddBehavior(
                    (invocation, next) => invocation.CreateValueReturn(++cacheCalls),
                    invocation => !invocation.MethodBase.IsConstructor);
            IWork cacheWork = cacheStunt.ToObject();

            Assert.Equal(1, cacheWork.Compute(5));
            Assert.Equal(1, cacheWork.Compute(5));
            Assert.Equal(1, cacheCalls);
            Assert.Contains(cache, cacheStunt.Behaviors);
            Assert.Same(cache, cacheStunt.Behaviors[0]);

            var notify = new NotifyPropertyChangeBehavior();
            var notifyStunt = Stunt.For<IPerson, INotifyPropertyChanged, INotifyPropertyChanging>()
                .AddBehavior(notify)
                .AddBehavior(new DefaultValueBehavior());
            IPerson person = notifyStunt.ToObject();

            var raised = new List<string>();
            ((INotifyPropertyChanged)person).PropertyChanged += (_, e) => raised.Add(e.PropertyName!);
            person.Name = "Ada";

            Assert.Equal(new[] { "Name" }, raised);
            Assert.Contains(notify, notifyStunt.Behaviors);
            Assert.Same(notify, notifyStunt.Behaviors[0]);
        }

        public void StuntFor_FactoryRunsOnceOnToObjectWithoutCloningCreatedBehavior()
        {
            var factoryCalls = 0;
            CounterBehavior? created = null;
            var stunt = Stunt.For<IService>().AddBehavior(() =>
            {
                factoryCalls++;
                created = new CounterBehavior();
                return created;
            });

            // Deferred until construction.
            Assert.Equal(0, factoryCalls);
            Assert.Null(created);

            IService service = stunt.ToObject();

            Assert.Equal(1, factoryCalls);
            Assert.NotNull(created);
            Assert.Equal(0, created!.Clones);
            Assert.Same(created, Assert.Single(stunt.Behaviors));

            service.Get();

            Assert.Equal(1, created.Calls);
            Assert.Equal(0, created.Clones);
        }

        public void StuntFor_GenericAddBehaviorRunsOnToObject()
        {
            var stunt = Stunt.For<IService>().AddBehavior<CounterBehavior>();

            IService service = stunt.ToObject();
            var counter = Assert.IsType<CounterBehavior>(Assert.Single(stunt.Behaviors));

            service.Get();

            Assert.Equal(1, counter.Calls);
            Assert.Equal(0, counter.Clones);
        }

        public void StuntBuilder_ClonesCloneableBehaviorsAcrossBuiltStunts()
        {
            var counter = new CounterBehavior();
            var synchronized = new SynchronizedBehavior();
            var cache = new CacheBehavior();
            var notify = new NotifyPropertyChangeBehavior();

            var builder = Stunt.Builder()
                .AddBehavior(counter)
                .AddBehavior(synchronized)
                .AddBehavior(cache)
                .AddBehavior(notify);

            IService first = builder.Build<IService>();
            IService second = builder.Build<IService>();

            var firstBehaviors = Stunt.Get(first).Behaviors;
            var secondBehaviors = Stunt.Get(second).Behaviors;

            var firstCounter = Assert.IsType<CounterBehavior>(firstBehaviors[0]);
            var secondCounter = Assert.IsType<CounterBehavior>(secondBehaviors[0]);

            Assert.Equal(2, counter.Clones);
            Assert.NotSame(counter, firstCounter);
            Assert.NotSame(counter, secondCounter);
            Assert.NotSame(firstCounter, secondCounter);

            first.Get();

            Assert.Equal(0, counter.Calls);
            Assert.Equal(1, firstCounter.Calls);
            Assert.Equal(0, secondCounter.Calls);

            Assert.NotSame(synchronized, firstBehaviors[1]);
            Assert.NotSame(synchronized, secondBehaviors[1]);
            Assert.NotSame(firstBehaviors[1], secondBehaviors[1]);

            Assert.NotSame(cache, firstBehaviors[2]);
            Assert.NotSame(cache, secondBehaviors[2]);
            Assert.NotSame(firstBehaviors[2], secondBehaviors[2]);

            Assert.NotSame(notify, firstBehaviors[3]);
            Assert.NotSame(notify, secondBehaviors[3]);
            Assert.NotSame(firstBehaviors[3], secondBehaviors[3]);
        }
    }

    public class StuntForCloneableBehaviorTests
    {
        [Fact]
        public void Materialize_WithCloneFalse_UnwrapsFactoriesAndPreservesCloneableInstances()
        {
            var pending = BehaviorPipeline.CreatePending();
            var fake = new PendingStunt(pending);
            var counter = new CounterBehavior();
            var invalidClone = new InvalidCloneBehavior();
            var plain = new DefaultValueBehavior();
            var factoryCalls = 0;
            CounterBehavior? fromFactory = null;

            fake.AddBehavior(counter)
                .AddBehavior(() =>
                {
                    factoryCalls++;
                    fromFactory = new CounterBehavior();
                    return fromFactory;
                })
                .AddBehavior(invalidClone)
                .AddBehavior(plain);

            var materialized = BehaviorPipeline.Materialize(pending, clone: false);

            Assert.Equal(1, factoryCalls);
            Assert.Equal(0, counter.Clones);
            Assert.NotNull(fromFactory);
            Assert.Equal(0, fromFactory!.Clones);
            Assert.Equal(4, materialized.Count);
            Assert.Same(counter, materialized[0]);
            Assert.Same(fromFactory, materialized[1]);
            Assert.Same(invalidClone, materialized[2]);
            Assert.Same(plain, materialized[3]);
        }

        [Fact]
        public void Materialize_DefaultAndCloneTrue_CloneCloneableInstancesAndUnwrapFactories()
        {
            var pending = BehaviorPipeline.CreatePending();
            var fake = new PendingStunt(pending);
            var counter = new CounterBehavior();
            var plain = new DefaultValueBehavior();
            var factoryCalls = 0;

            fake.AddBehavior(counter)
                .AddBehavior(() =>
                {
                    factoryCalls++;
                    return new CounterBehavior();
                })
                .AddBehavior(plain);

            var first = BehaviorPipeline.Materialize(pending);
            var second = BehaviorPipeline.Materialize(pending, clone: true);

            Assert.Equal(2, factoryCalls);
            Assert.Equal(2, counter.Clones);
            Assert.NotSame(counter, first[0]);
            Assert.NotSame(counter, second[0]);
            Assert.NotSame(first[0], second[0]);
            Assert.NotSame(first[1], second[1]);
            Assert.Same(plain, first[2]);
            Assert.Same(plain, second[2]);
        }

        [Fact]
        public void Materialize_NullBehaviors_ThrowsArgumentNullException()
        {
            Assert.Throws<ArgumentNullException>(() => BehaviorPipeline.Materialize(null!));
            Assert.Throws<ArgumentNullException>(() => BehaviorPipeline.Materialize(null!, clone: false));
            Assert.Throws<ArgumentNullException>(() => BehaviorPipeline.Materialize(null!, clone: true));
        }

        [Fact]
        public void VisualBasic_StuntFor_PreservesCloneableInstance_WhileBuilderClones()
        {
            var srcDir = FindSourceDirectory();
            var stuntVbPath = Path.Combine(srcDir, "Stunts.Package", "Stunt.vb");
            var dynamicFactoryVbPath = Path.Combine(srcDir, "Stunts.DynamicProxy", "Stunt.DynamicFactory.vb");

            Assert.True(File.Exists(stuntVbPath), $"Expected Stunt.vb at {stuntVbPath}");
            Assert.True(File.Exists(dynamicFactoryVbPath), $"Expected Stunt.DynamicFactory.vb at {dynamicFactoryVbPath}");

            const string consumerVb = """
                Imports System
                Imports Stunts
                Imports Xunit

                Public Interface IVbService
                    Function [Get]() As String
                End Interface

                Public Class VbServiceBase
                    Public ReadOnly Property Seen As String

                    Public Sub New()
                        Seen = [Get]()
                    End Sub

                    Public Overridable Function [Get]() As String
                        Return "base"
                    End Function
                End Class

                Public NotInheritable Class VbCounterBehavior
                    Implements IStuntBehavior, ICloneable

                    Public Property Calls As Integer
                    Public Property Clones As Integer

                    Public Function AppliesTo(invocation As IMethodInvocation) As Boolean Implements IStuntBehavior.AppliesTo
                        Return Not invocation.MethodBase.IsConstructor
                    End Function

                    Public Function Execute(invocation As IMethodInvocation, nextHandler As NextHandler) As IMethodReturn Implements IStuntBehavior.Execute
                        Calls += 1
                        Return nextHandler(invocation)
                    End Function

                    Public Function Clone() As Object Implements ICloneable.Clone
                        Clones += 1
                        Return New VbCounterBehavior()
                    End Function
                End Class

                Public Class VbConsumer
                    Public Sub Verify()
                        ' Stunt.For(Of T)() keeps the exact ICloneable instance added before ToObject().
                        Dim counter As New VbCounterBehavior()
                        Dim reference As StuntReference(Of IVbService) = Stunt.For(Of IVbService)() _
                            .AddBehavior(counter) _
                            .AddBehavior(New DefaultValueBehavior())
                        Dim service As IVbService = reference.ToObject()
                        service.Get()

                        Assert.Equal(1, counter.Calls)
                        Assert.Equal(0, counter.Clones)
                        Assert.Contains(counter, reference.Behaviors)
                        Assert.Same(counter, reference.Behaviors(0))

                        ' Base-class constructor virtual calls also hit the exact instance.
                        Dim ctorCounter As New VbCounterBehavior()
                        Dim baseRef As StuntReference(Of VbServiceBase) = Stunt.For(Of VbServiceBase)() _
                            .AddBehavior(ctorCounter)
                        Dim baseService As VbServiceBase = baseRef.ToObject()

                        Assert.Equal("base", baseService.Seen)
                        Assert.Equal(1, ctorCounter.Calls)
                        Assert.Equal(0, ctorCounter.Clones)
                        Assert.Same(ctorCounter, baseRef.Behaviors(0))

                        ' Behavior factory runs once on ToObject() without cloning the created ICloneable instance.
                        Dim factoryCalls As Integer = 0
                        Dim created As VbCounterBehavior = Nothing
                        Dim factoryRef As StuntReference(Of IVbService) = Stunt.For(Of IVbService)() _
                            .AddBehavior(Function() As IStuntBehavior
                                             factoryCalls += 1
                                             created = New VbCounterBehavior()
                                             Return created
                                         End Function) _
                            .AddBehavior(New DefaultValueBehavior())
                        Assert.Equal(0, factoryCalls)
                        factoryRef.ToObject().Get()
                        Assert.Equal(1, factoryCalls)
                        Assert.NotNull(created)
                        Assert.Equal(1, created.Calls)
                        Assert.Equal(0, created.Clones)
                        Assert.Same(created, factoryRef.Behaviors(0))

                        ' Stunt.Builder() continues cloning ICloneable behaviors across built stunts.
                        Dim builderCounter As New VbCounterBehavior()
                        Dim builder As StuntBuilder = Stunt.Builder() _
                            .AddBehavior(builderCounter) _
                            .AddBehavior(New DefaultValueBehavior())
                        Dim first As IVbService = builder.Build(Of IVbService)()
                        Dim second As IVbService = builder.Build(Of IVbService)()

                        Dim firstCounter As VbCounterBehavior = Assert.IsType(Of VbCounterBehavior)(Stunt.Get(first).Behaviors(0))
                        Dim secondCounter As VbCounterBehavior = Assert.IsType(Of VbCounterBehavior)(Stunt.Get(second).Behaviors(0))

                        Assert.Equal(2, builderCounter.Clones)
                        Assert.NotSame(builderCounter, firstCounter)
                        Assert.NotSame(builderCounter, secondCounter)
                        Assert.NotSame(firstCounter, secondCounter)

                        first.Get()
                        Assert.Equal(0, builderCounter.Calls)
                        Assert.Equal(1, firstCounter.Calls)
                        Assert.Equal(0, secondCounter.Calls)
                    End Sub
                End Class
                """;

            var parseOptions = VisualBasicParseOptions.Default
                .WithLanguageVersion(Microsoft.CodeAnalysis.VisualBasic.LanguageVersion.Latest)
                .WithPreprocessorSymbols(new[] { new KeyValuePair<string, object>("NET5_0_OR_GREATER", true) });

            var trees = new[]
            {
                VisualBasicSyntaxTree.ParseText(File.ReadAllText(stuntVbPath), parseOptions, path: "Stunt.vb"),
                VisualBasicSyntaxTree.ParseText(File.ReadAllText(dynamicFactoryVbPath), parseOptions, path: "Stunt.DynamicFactory.vb"),
                VisualBasicSyntaxTree.ParseText(consumerVb, parseOptions, path: "Consumer.vb"),
            };

            var tpa = ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!)
                .Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries);
            var referencePaths = new HashSet<string>(tpa, StringComparer.OrdinalIgnoreCase)
            {
                typeof(IStunt).Assembly.Location,
                typeof(DynamicStuntFactory).Assembly.Location,
                typeof(Assert).Assembly.Location,
            };
            var references = referencePaths
                .Where(p => !string.IsNullOrEmpty(p) && File.Exists(p))
                .Select(p => MetadataReference.CreateFromFile(p))
                .ToArray();

            var compilation = VisualBasicCompilation.Create(
                "StuntsVbCloneableCheck_" + Guid.NewGuid().ToString("N"),
                trees,
                references,
                new VisualBasicCompilationOptions(
                    OutputKind.DynamicallyLinkedLibrary,
                    optionExplicit: true,
                    optionInfer: true,
                    optionStrict: OptionStrict.On));

            using var stream = new MemoryStream();
            var emit = compilation.Emit(stream);
            var errorsAndWarnings = compilation.GetDiagnostics()
                .Where(d => d.Severity is DiagnosticSeverity.Error or DiagnosticSeverity.Warning)
                .ToList();

            Assert.True(emit.Success, string.Join(Environment.NewLine, emit.Diagnostics));
            Assert.Empty(errorsAndWarnings);

            var assembly = Assembly.Load(stream.ToArray());
            try
            {
                var consumerType = assembly.GetType("VbConsumer", throwOnError: true)!;
                var consumer = Activator.CreateInstance(consumerType);
                try
                {
                    consumerType.InvokeMember(
                        "Verify",
                        BindingFlags.Public | BindingFlags.Instance | BindingFlags.InvokeMethod,
                        null,
                        consumer,
                        null);
                }
                catch (TargetInvocationException tie) when (tie.InnerException != null)
                {
                    ExceptionDispatchInfo.Capture(tie.InnerException).Throw();
                }
            }
            finally
            {
                StuntFactory.Unregister(assembly);
            }
        }

        static string FindSourceDirectory()
        {
            var dir = new DirectoryInfo(AppContext.BaseDirectory);
            while (dir != null)
            {
                if (File.Exists(Path.Combine(dir.FullName, "Stunts.Package", "Stunt.vb")))
                    return dir.FullName;

                dir = dir.Parent;
            }

            throw new DirectoryNotFoundException($"Could not locate Stunts.Package/Stunt.vb from {AppContext.BaseDirectory}.");
        }

        sealed class PendingStunt(IList<IStuntBehavior> behaviors) : IStunt
        {
            public IList<IStuntBehavior> Behaviors => behaviors;
        }
    }
}
