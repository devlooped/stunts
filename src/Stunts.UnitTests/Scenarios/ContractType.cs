#pragma warning disable IDE0079
#pragma warning disable CS0436
#nullable enable
using System;
using System.Collections.Generic;
using Xunit;

namespace Stunts.Scenarios.Contracts
{
    public interface ILeft { void Run(); }
    public interface IRight { void Run(); }
    public interface IParent<T>
    {
        void Send<U>();
        int Count { get; }
        event EventHandler Changed;
    }
    public interface IChild : IParent<string> { }

    public class Parent
    {
        public virtual void Save(int count) { }
    }

    public class Child : Parent
    {
        public void Run() { }
    }

    public class Test : IRunnable
    {
        public void Run()
        {
            Check(compiled: true);
            using var factory = StuntFactory.UseAmbient(new DynamicStuntFactory());
            Check(compiled: false);
        }

        static void Check(bool compiled)
        {
            var constructors = 0;
            var contracts = new List<Type?>();
            IMethodReturn Capture(IMethodInvocation call, NextHandler next)
            {
                if (call.MethodBase.IsConstructor)
                {
                    constructors++;
                    Assert.Null(call.ContractType);
                }
                else
                    contracts.Add(call.ContractType);
                if (call.MethodBase.Name == nameof(Parent.Save))
                {
                    var copy = call.WithArguments(args => args.Set("count", 2));
                    Assert.Same(call.ContractType, copy.ContractType);
                    return next(copy);
                }

                return next(call);
            }

            var builder = Stunt.Builder().AddBehavior(Capture).AddBehavior(new DefaultValueBehavior());
            ILeft left = builder.Build<ILeft, IRight, IChild>();
            Assert.Equal(compiled ? 1 : 0, constructors);
            CheckInterfaces(left);

            Child child = builder.Build<Child>();
            child.Save(1);
            Assert.Equal(typeof(Parent), Assert.Single(contracts));
            contracts.Clear();

            // The non-virtual Run forces the syntax processor path for the compiled proxy.
            Child mixed = builder.Build<Child, ILeft, IRight, IChild>();
            mixed.Save(1);
            Assert.Equal(typeof(Parent), Assert.Single(contracts));
            contracts.Clear();
            CheckInterfaces((ILeft)mixed);

            Action action = builder.Build<Action>();
            action();
            Assert.Equal(typeof(Action), Assert.Single(contracts));

            void CheckInterfaces(ILeft value)
            {
                value.Run();
                ((IRight)value).Run();
                var inherited = (IChild)value;
                inherited.Send<int>();
                inherited.Send<Guid>();
                _ = inherited.Count;
                inherited.Changed += OnChanged;
                inherited.Changed -= OnChanged;

                var parent = typeof(IParent<string>);
                Assert.Equal(new[] { typeof(ILeft), typeof(IRight), parent, parent, parent, parent, parent }, contracts);
                contracts.Clear();
            }

            static void OnChanged(object? sender, EventArgs e) { }
        }
    }
}
