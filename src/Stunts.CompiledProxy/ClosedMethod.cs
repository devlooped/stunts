using System.Collections.Generic;
using System.Linq;
using Microsoft.CodeAnalysis;
using Stunts.CodeAnalysis;
using Stunts.Processors;

namespace Stunts
{
    static class ClosedMethod
    {
        public static string? Expression(IMethodSymbol method, INamedTypeSymbol? explicitInterface)
        {
            if (method.ReturnsByRef || method.ReturnsByRefReadonly || MemberScaffold.Holder(method.ReturnType) != null ||
                method.TypeParameters.Any(t => t.AllowsRefLikeType) ||
                method.Parameters.Any(p => p.RefKind != RefKind.None || MemberScaffold.Holder(p.Type) != null))
                return null;

            var types = string.Join(", ", method.TypeParameters.Select(t => MemberScaffold.IdentifierToken(t.Name).Text));
            var name = $"{MemberScaffold.IdentifierToken(method.Name).Text}<{types}>";
            var parameters = method.Parameters.Select(p => TypeName(p.Type));

            // For an override returning T (or e.g. Task<T>), taking a delegate can fail native
            // code generation for shared reference-type instantiations. An uncompiled expression
            // tree embeds the closed method token without executing the call.
            // It also covers implicit interface methods too wide for Action or Func.
            if (method.ContainingType.TypeKind == TypeKind.Interface
                ? explicitInterface == null && method.Parameters.Length > 16
                : StuntClosure.ContainsTypeParameter(method.ReturnType))
            {
                var arguments = string.Join(", ", parameters.Select(type => $"default({type})!"));
                return "((global::System.Linq.Expressions.MethodCallExpression)" +
                    $"((global::System.Linq.Expressions.Expression<global::System.Action>)(() => this.{name}({arguments}))).Body).Method";
            }

            // For fixed returns Roslyn emits the base method token in an expression tree.
            // Delegate.Method resolves the override and explicit interface implementations.
            if (method.Parameters.Length > 16)
                return null;

            var receiver = explicitInterface == null ? "this" : $"(({TypeName(explicitInterface)})this)";
            var signature = method.ReturnsVoid ? parameters : parameters.Append(TypeName(method.ReturnType));
            var args = string.Join(", ", signature);
            var kind = method.ReturnsVoid ? "Action" : "Func";
            var typeArguments = args.Length == 0 ? "" : $"<{args}>";
            return $"new global::System.{kind}{typeArguments}({receiver}.{name}).Method";

            static string TypeName(ITypeSymbol type)
                => type.TypeKind == TypeKind.Dynamic ? "object" : type.ToDisplayString(MemberScaffold.TypeFormat);
        }

        // One slot per method and type argument list. Only the MethodBase survives the first call.
        public static string Cache(string expression, string? contract, int index, IEnumerable<string> typeParameters,
            out string declaration, out string field)
        {
            var name = "__stunt_g" + index;
            var parameters = string.Join(", ", typeParameters.Select((_, i) => "T" + i));
            declaration = $"private static class {name}<{parameters}> {{ public static MethodBase Value; }}";
            field = $"{name}<{string.Join(", ", typeParameters)}>.Value";
            if (contract != null)
                expression = $"MethodInvocation.WithContract({expression}, typeof({contract}))";
            return $"({field} ??= {expression})";
        }
    }
}
