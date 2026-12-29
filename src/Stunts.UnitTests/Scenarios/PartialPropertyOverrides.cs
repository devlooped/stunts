#pragma warning disable IDE0079
#pragma warning disable CS0436
#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Xunit;

namespace Stunts.Scenarios.PartialPropertyOverrides
{
    [AttributeUsage(AttributeTargets.All, Inherited = false)]
    public sealed class MarkAttribute : Attribute
    {
        public MarkAttribute(string name) => Name = name;
        public string Name { get; }
    }

    public interface IOther { void Run(); }
    public interface IValue { int Value { get; set; } }

    public class Parent<T>
    {
        public List<string> Calls { get; } = new();

        public virtual T Value { get => Call<T>("get"); [Mark("inherited")] set => Calls.Add("set " + value); }
        public virtual T WriteOnly { [Mark("inherited")] get => Call<T>("get"); set => Calls.Add("set " + value); }
        public virtual int Protected { get => 1; protected set => Calls.Add("protected " + value); }
        public virtual int Init { get => 1; init => Calls.Add("init " + value); }
        public virtual int this[int index] { get => index; set => Calls.Add(index + "=" + value); }
        public virtual int this[string index] { get => index.Length; set => Calls.Add(index + "=" + value); }

        public void SetProtected(int value) => Protected = value;

        TResult Call<TResult>(string call)
        {
            Calls.Add(call);
            return default!;
        }
    }

    public class Child : Parent<int>
    {
        // Implements the member of IOther without a virtual member, so a stunt of both uses the syntax processors.
        public void Run() { }

        public override int Value { [Mark("own")] get => 42; }
        public override int WriteOnly { set => Calls.Add("child " + value); }
        public override int Protected { get => 2; }
        public override int Init { get => 2; }
        public override int this[int index] { get => index * 10; }
        public override int this[string index] { set => Calls.Add("child " + index + "=" + value); }
    }

    public abstract class AbstractParent
    {
        public int Stored = 5;

        public abstract int Pending { get; set; }
        public virtual int Reopened { get => Stored; set => Stored = value; }
    }

    // Leaves the setter of Pending abstract, and makes only the getter of Reopened abstract.
    public abstract class AbstractChild : AbstractParent
    {
        public void Run() { }

        public override int Pending { get => 7; }
        public abstract override int Reopened { get; }
    }

    public class AbstractImplementation : AbstractChild
    {
        public int Assigned;

        public override int Pending { set => Assigned = value; }
        public override int Reopened { get => Stored; }
    }

    public class Test : IRunnable
    {
        public void Run()
        {
            Check(builder => builder.Build<Child>(), builder => builder.Build<AbstractChild>(), compiled: true);
            Check(builder => builder.Build<Child, IOther>(), builder => builder.Build<AbstractChild, IOther>(), compiled: true);
            CheckInterface(Stunt.Of<Child, IValue>());

            using var factory = StuntFactory.UseAmbient(new DynamicStuntFactory());
            Check(builder => builder.Build<Child>(), builder => builder.Build<AbstractChild>(), compiled: false);
        }

        static void Check(Func<StuntBuilder, Child> create, Func<StuntBuilder, AbstractChild> createAbstract, bool compiled)
        {
            var calls = new List<IMethodInvocation>();
            StuntBuilder Recorder() => Stunt.Builder().AddBehavior((call, next) =>
            {
                if (!call.MethodBase.IsConstructor)
                    calls.Add(call);
                return next(call);
            });

            void Called(string method, Type contract, bool implemented = true)
            {
                var call = Assert.Single(calls);
                Assert.Equal(method, call.MethodBase.Name);
                Assert.Equal(contract, call.ContractType);
                Assert.Equal(implemented, call.HasImplementation);
                calls.Clear();
            }

            var child = create(Recorder());
            calls.Clear();
            child.Value = 1;
            Called("set_Value", typeof(Parent<int>));
            Assert.Equal(42, child.Value);
            Called("get_Value", typeof(Child));
            child.WriteOnly = 2;
            Called("set_WriteOnly", typeof(Child));
            Assert.Equal(0, child.WriteOnly);
            Called("get_WriteOnly", typeof(Parent<int>));
            child.SetProtected(3);
            Called("set_Protected", typeof(Parent<int>));
            child[4] = 5;
            Called("set_Item", typeof(Parent<int>));
            Assert.Equal(40, child[4]);
            Called("get_Item", typeof(Child));
            child["six"] = 6;
            Called("set_Item", typeof(Child));
            Assert.Equal(3, child["six"]);
            Called("get_Item", typeof(Parent<int>));
            // An init accessor is a method with a modreq, which only object creation can call from C#.
            typeof(Child).GetProperty("Init")!.DeclaringType!.BaseType!.GetProperty("Init")!.SetValue(child, 7);
            Called("set_Init", typeof(Parent<int>));
            Assert.Equal(new[] { "set 1", "child 2", "get", "protected 3", "4=5", "child six=6", "init 7" }, child.Calls);

            // The base accessor runs with the arguments the pipeline carries, or not at all.
            child = create(Stunt.Builder().AddBehavior((call, next) => call.MethodBase.Name == "set_Value"
                ? next(call.WithArguments(args => args.Set("value", 10)))
                : call.MethodBase.IsConstructor ? next(call) : call.CreateReturn(), AppliesTo.PropertySetters));
            child.Value = 1;
            child[1] = 2;
            Assert.Equal(new[] { "set 10" }, child.Calls);

            // Forwards to another instance.
            var target = new Child();
            child = create(Stunt.Builder().AddBehavior(new TargetBehavior(target)));
            child.Value = 1;
            child[2] = 3;
            _ = child.WriteOnly;
            Assert.Equal(new[] { "set 1", "2=3", "get" }, target.Calls);
            Assert.Empty(child.Calls);

            var contract = createAbstract(Recorder().AddBehavior(new DefaultValueBehavior(), AppliesTo.Methods));
            calls.Clear();
            Assert.Equal(7, contract.Pending);
            Called("get_Pending", typeof(AbstractChild));
            Assert.Throws<NotImplementedException>(() => contract.Pending = 1);
            Called("set_Pending", typeof(AbstractParent), implemented: false);
            contract.Reopened = 8;
            Called("set_Reopened", typeof(AbstractParent));
            Assert.Equal(8, contract.Stored);
            Assert.Throws<NotImplementedException>(() => contract.Reopened);
            Called("get_Reopened", typeof(AbstractChild), implemented: false);

            var implementation = new AbstractImplementation();
            contract = createAbstract(Stunt.Builder().AddBehavior(new TargetBehavior(implementation)));
            contract.Pending = 9;
            Assert.Equal(9, implementation.Assigned);

            if (compiled)
            {
                static string[] Marks(MethodInfo? method) => method!.GetCustomAttributes<MarkAttribute>(false).Select(mark => mark.Name).ToArray();
                Assert.Equal(new[] { "own" }, Marks(child.GetType().GetProperty("Value")!.GetMethod));
                Assert.Equal(new[] { "inherited" }, Marks(child.GetType().GetProperty("Value")!.SetMethod));
                Assert.Equal(new[] { "inherited" }, Marks(child.GetType().GetProperty("WriteOnly")!.GetMethod));
            }
        }

        // Both calls reach the accessors that the stunt overrides.
        static void CheckInterface(Child child)
        {
            var recorder = new RecordingBehavior();
            ((IStunt)child).AddBehavior(recorder);
            ((IValue)child).Value = 1;
            Assert.Equal(42, ((IValue)child).Value);
            Assert.Equal(2, recorder.Invocations.Count);
            Assert.Equal(new[] { "set 1" }, child.Calls);
        }
    }
}
