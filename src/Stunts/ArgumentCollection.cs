using System;
using System.Collections;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Linq;
using System.Reflection;

namespace Stunts
{
    /// <summary>
    /// Contains the arguments of a method invocation as well as their 
    /// parameter information.
    /// </summary>
    //[DebuggerTypeProxy(typeof(DebugView))]
    //[DebuggerDisplay("Count = {Count}")]
    public partial class ArgumentCollection : IArgumentCollection
    {
        const int DictionaryThreshold = 8;

        internal static readonly ArgumentCollection Empty = new(Array.Empty<ParameterInfo>(), Array.Empty<Argument?>());

        readonly Argument?[] values;
        Dictionary<string, int>? nameIndex;
        Dictionary<string, Argument>? extra;

        /// <summary>
        /// Creates a new argument collection.
        /// </summary>
        public ArgumentCollection(params Argument[] arguments)
        {
            if (arguments == null || arguments.Length == 0)
            {
                Parameters = Array.Empty<ParameterInfo>();
                values = Array.Empty<Argument?>();
                return;
            }

            var parameters = new ParameterInfo[arguments.Length];
            var items = new Argument?[arguments.Length];
            for (var i = 0; i < arguments.Length; i++)
            {
                var arg = arguments[i];
                parameters[i] = arg.Parameter;
                items[i] = arg;
            }

            Parameters = parameters;
            values = items;
        }

        /// <summary>
        /// Creates a new argument collection with the given parameters, where the 
        /// argument values are provided using object initializer syntax.
        /// </summary>
        /// <example>
        /// This constructor overload, in combination with the <see cref="Add{T}(string, T)"/> and 
        /// <see cref="Add{T}(int, T)"/> methods, enables the following usage:
        /// <c>
        /// var args = new ArgumentCollection(method.GetParameters())
        /// {
        ///   { "foo", "bar" },
        ///   { "value", 23 },
        ///   { "enabled", true }
        /// };
        /// </c>
        /// This is an alternative to the <c>ArgumentCollection.Create</c> factory methods that 
        /// might be more intuitive or appropriate depending on the needs (i.e. compile-time 
        /// code generation uses this syntax).
        /// </example>
        [EditorBrowsable(EditorBrowsableState.Never)]
        public ArgumentCollection(ParameterInfo[] parameters)
            : this(parameters, parameters.Length == 0 ? Array.Empty<Argument?>() : new Argument?[parameters.Length])
        { }

        internal ArgumentCollection(ParameterInfo[] parameters, Argument?[] values)
            => (Parameters, this.values) = (parameters, values);

        /// <summary>
        /// The <see cref="ParameterInfo"/> definitions for all arguments in the collection.
        /// </summary>
        public ParameterInfo[] Parameters { get; }

        /// <inheritdoc />
        public int Count => Parameters.Length;

        /// <inheritdoc />
        public bool Contains(string name)
        {
            var index = IndexOf(name);
            if (index >= 0)
                return values[index] != null;

            return extra != null && extra.ContainsKey(name);
        }

        /// <inheritdoc />
        public Argument this[int index] => index >= 0 && index < Parameters.Length
            ? values[index] ?? throw new KeyNotFoundException(ThisAssembly.Strings.ArgumentNotFound(Parameters[index].Name))
            : throw new IndexOutOfRangeException(ThisAssembly.Strings.ArgumentIndexNotFound(index));

        /// <inheritdoc />
        public Argument this[string name]
        {
            get
            {
                if (TryGetArgument(name, out var argument))
                    return argument!;

                throw new KeyNotFoundException(ThisAssembly.Strings.ArgumentNotFound(name));
            }
            set
            {
                var index = IndexOf(name);
                if (index >= 0)
                    values[index] = value;
                else
                    (extra ??= new Dictionary<string, Argument>(StringComparer.Ordinal))[name] = value;
            }
        }

        /// <summary>
        /// Gets the value of the argument with the given name.
        /// </summary>
        /// <param name="name">Name of the argument to retrieve.</param>
        /// <returns>The <see cref="Argument.RawValue"/>.</returns>
        /// <exception cref="KeyNotFoundException">The collection does not contain an argument value with the given name.</exception>
        public object? GetValue(string name) => TryGetArgument(name, out var argument)
            ? argument!.RawValue
            : throw new KeyNotFoundException(ThisAssembly.Strings.ArgumentNotFound(name));

        /// <summary>
        /// Gets the value of the argument at the given index.
        /// </summary>
        /// <param name="index">Index of argument to retrieve.</param>
        /// <returns>The <see cref="Argument.RawValue"/>.</returns>
        /// <exception cref="IndexOutOfRangeException">The index is outside of the bounds of <see cref="Parameters"/>.</exception>
        public object? GetValue(int index) => this[index].RawValue;

        /// <summary>
        /// Sets the raw value of the argument with the given name.
        /// </summary>
        /// <param name="name">Name of the argument to assign.</param>
        /// <param name="value">The value of the argument, which must be compatible with the 
        /// corresponding <see cref="ParameterInfo"/> from <see cref="Parameters"/>.</param>
        /// <returns>The <see cref="Argument.RawValue"/>.</returns>
        /// <exception cref="KeyNotFoundException">The collection does not contain an argument value with the given name.</exception>
        public IArgumentCollection SetValue(string name, object? value)
        {
            var index = IndexOf(name);
            if (index >= 0)
            {
                var argument = values[index];
                if (argument == null)
                    throw new KeyNotFoundException(ThisAssembly.Strings.ArgumentNotFound(name));

                values[index] = argument.WithRawValue(value);
                return this;
            }

            if (extra != null && extra.TryGetValue(name, out var extraArg))
            {
                extra[name] = extraArg.WithRawValue(value);
                return this;
            }

            throw new KeyNotFoundException(ThisAssembly.Strings.ArgumentNotFound(name));
        }

        /// <summary>
        /// Sets the value of the argument at the given index.
        /// </summary>
        /// <param name="index">Index of argument to assign.</param>
        /// <param name="value">The value of the argument, which must be compatible with the 
        /// corresponding <see cref="ParameterInfo"/> from <see cref="Parameters"/>.</param>
        /// <returns>The <see cref="Argument.RawValue"/>.</returns>
        /// <exception cref="IndexOutOfRangeException">The index is outside of the bounds of <see cref="Parameters"/>.</exception>
        public IArgumentCollection SetValue(int index, object? value)
        {
            if (index < 0 || index >= Parameters.Length)
                throw new IndexOutOfRangeException(ThisAssembly.Strings.ArgumentIndexNotFound(index));

            var argument = values[index];
            if (argument == null)
                throw new KeyNotFoundException(ThisAssembly.Strings.ArgumentNotFound(Parameters[index].Name));

            values[index] = argument.WithRawValue(value);
            return this;
        }

        /// <summary>
        /// Sets (or adds) the value of the parameter with the given name.
        /// </summary>
        /// <typeparam name="T">Type of the value being set.</typeparam>
        /// <param name="name">Name of the argument being set.</param>
        /// <param name="value">Value of the argument.</param>
        /// <remarks>
        /// This method is similar to <see cref="SetValue(int, object?)"/> but 
        /// can also add values to parameters which haven't been assigned a value 
        /// yet, and supports object initialization syntax so you can write code like:
        /// <code>
        /// var args = new ArgumentCollection(parameters) 
        /// {
        ///   { "message", "hello" },
        ///   { "count", 25 },
        ///   { "enabled", true },
        /// };
        /// </code>
        /// </remarks>
        [EditorBrowsable(EditorBrowsableState.Never)]
        public void Add<T>(string name, T? value)
        {
            var index = IndexOf(name);
            if (index < 0)
                throw new KeyNotFoundException(ThisAssembly.Strings.ArgumentNotFound(name));

            Add(index, value);
        }

        /// <summary>
        /// Sets the value of the parameter with the given index.
        /// </summary>
        /// <typeparam name="T">Type of the value being set.</typeparam>
        /// <param name="index">Index of the argument being set.</param>
        /// <param name="value">Value of the argument.</param>
        /// <remarks>
        /// This method is equivalent to <see cref="SetValue(int, object?)"/> and 
        /// supports object initialization syntax so you can write code like:
        /// <code>
        /// var args = new ArgumentCollection(parameters) 
        /// {
        ///   { 0, "hello" },
        ///   { 1, 25 },
        ///   { 2, true },
        /// };
        /// </code>
        /// </remarks>
        [EditorBrowsable(EditorBrowsableState.Never)]
        public void Add<T>(int index, T? value)
        {
            if (index < 0 || index >= Parameters.Length)
                throw new IndexOutOfRangeException(ThisAssembly.Strings.ArgumentIndexNotFound(index));

            var argument = values[index];
            if (argument == null)
            {
                values[index] = Argument.Create(Parameters[index], value);
            }
            else if (argument is Argument<T> typed)
            {
                // Avoid boxing whenever possible.
                values[index] = typed.WithValue(value);
            }
            else
            {
                values[index] = argument.WithRawValue(value);
            }
        }

        /// <inheritdoc />
        public IEnumerator<Argument> GetEnumerator()
        {
            for (var i = 0; i < values.Length; i++)
            {
                if (values[i] is Argument argument)
                    yield return argument;
            }

            if (extra != null)
            {
                foreach (var argument in extra.Values)
                    yield return argument;
            }
        }

        /// <inheritdoc />
        [DebuggerNonUserCode]
        [ExcludeFromCodeCoverage]
        public override string ToString() => string.Join(", ", Parameters.Select(ToString));

        [ExcludeFromCodeCoverage]
        [DebuggerNonUserCode]
        string ToString(ParameterInfo parameter) =>
            (parameter.IsOut ? parameter.ParameterType.GetDisplayName().Replace("ref ", "out ") : parameter.ParameterType.GetDisplayName()) +
            " " + parameter.Name +
            (parameter.IsOut ? "" :
                (": " + (!TryGetArgument(parameter.Name, out var argument) ? "null" :
                    ((IsString(parameter.ParameterType) && argument!.RawValue != null) ? "\"" + argument.RawValue + "\"" :
                        // render boolean as lowercase to match C#
                        (argument!.RawValue is bool b) ? b.ToString().ToLowerInvariant() :
                        argument.RawValue ?? "null"))
                )
            );

        static bool IsString(Type type) => type == typeof(string) ||
            (type.IsByRef && type.HasElementType && type.GetElementType() == typeof(string));

        /// <inheritdoc />
        public override bool Equals(object obj)
            => obj is IArgumentCollection collection && this.SequenceEqual(collection);

        /// <inheritdoc />
        public override int GetHashCode()
        {
            var hash = new HashCode();
            for (var i = 0; i < values.Length; i++)
            {
                if (values[i] is Argument arg)
                    hash.Add(arg);
            }

            if (extra != null)
            {
                foreach (var arg in extra.Values)
                    hash.Add(arg);
            }

            return hash.ToHashCode();
        }

        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();

        int IndexOf(string name)
        {
            if (name == null)
                return -1;

            var parameters = Parameters;
            if (parameters.Length <= DictionaryThreshold)
            {
                for (var i = 0; i < parameters.Length; i++)
                {
                    if (string.Equals(parameters[i].Name, name, StringComparison.Ordinal))
                        return i;
                }

                return -1;
            }

            var map = nameIndex;
            if (map == null)
            {
                map = new Dictionary<string, int>(parameters.Length, StringComparer.Ordinal);
                for (var i = 0; i < parameters.Length; i++)
                {
                    if (parameters[i].Name is string paramName)
                        map[paramName] = i;
                }
                nameIndex = map;
            }

            return map.TryGetValue(name, out var index) ? index : -1;
        }

        bool TryGetArgument(string name, out Argument? argument)
        {
            var index = IndexOf(name);
            if (index >= 0)
            {
                argument = values[index];
                return argument != null;
            }

            if (extra != null && extra.TryGetValue(name, out argument))
                return true;

            argument = null;
            return false;
        }

        [ExcludeFromCodeCoverage]
        [DebuggerNonUserCode]
        class DebugView
        {
            readonly ArgumentCollection arguments;
            public DebugView(ArgumentCollection arguments) => this.arguments = arguments;

            [DebuggerBrowsable(DebuggerBrowsableState.RootHidden)]
            public KeyValuePair<ParameterInfo, object?>[] Items => arguments.Parameters
                // TODO: get value display, not the actual value??
                .Select(info => new KeyValuePair<ParameterInfo, object?>(info, arguments.GetValue(info.Name)))
                .ToArray();
        }
    }
}
