using System.Linq.Expressions;
using System.Reflection;

namespace Overlayer.Tag.Runtime;

/// <summary>
/// Names a static method of the same type that takes the tag's arguments and returns a <c>Func</c> of the tag's
/// result, for tags whose fixed arguments can be looked up once instead of at every call.
/// </summary>
[AttributeUsage(AttributeTargets.Method)]
internal sealed class FixedArgumentsAttribute(string binder) : Attribute {
    public string Binder { get; } = binder;
}

/// <summary>
/// Turns a static member and its arguments into a <c>Func</c>. Plain delegates cost a few microseconds to make;
/// a compiled expression tree costs close to a millisecond on Mono.
/// </summary>
internal static class FixedCall {
    private const int MaxArguments = 8;

    /// <summary>A <c>Func</c> of the member's own type, or null when the member needs a compiled tree.</summary>
    internal static Delegate Bind(MemberInfo member, object[] arguments) {
        try {
            var method = member as MethodInfo ?? (member as PropertyInfo)?.GetGetMethod(true);
            if (method is not { IsStatic: true, ContainsGenericParameters: false } || method.ReturnType == typeof(void)) {
                return null;
            }
            var parameters = method.GetParameters();
            if (parameters.Length > MaxArguments || parameters.Length != arguments.Length
                || Array.Exists(parameters, p => p.ParameterType.IsByRef || p.ParameterType.IsPointer)) {
                return null;
            }
            string binder = method.GetCustomAttribute<FixedArgumentsAttribute>()?.Binder;
            if (binder != null) {
                return (Delegate)method.DeclaringType!
                    .GetMethod(binder, BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public)!
                    .Invoke(null, [arguments]);
            }
            var types = new Type[parameters.Length + 1];
            for (int i = 0; i < parameters.Length; i++) {
                types[i] = parameters[i].ParameterType;
            }
            types[parameters.Length] = method.ReturnType;
            var direct = method.CreateDelegate(Expression.GetFuncType(types));
            if (parameters.Length == 0) {
                return direct;
            }
            return (Delegate)typeof(FixedCall)
                .GetMethod(nameof(Close) + parameters.Length, BindingFlags.Static | BindingFlags.NonPublic)!
                .MakeGenericMethod(types)
                .Invoke(null, [direct, arguments]);
        } catch {
            return null;
        }
    }

    private const string Close = "Close";

    private static Func<R> Close1<A, R>(Func<A, R> f, object[] x) {
        var a = (A)x[0];
        return () => f(a);
    }

    private static Func<R> Close2<A, B, R>(Func<A, B, R> f, object[] x) {
        var (a, b) = ((A)x[0], (B)x[1]);
        return () => f(a, b);
    }

    private static Func<R> Close3<A, B, C, R>(Func<A, B, C, R> f, object[] x) {
        var (a, b, c) = ((A)x[0], (B)x[1], (C)x[2]);
        return () => f(a, b, c);
    }

    private static Func<R> Close4<A, B, C, D, R>(Func<A, B, C, D, R> f, object[] x) {
        var (a, b, c, d) = ((A)x[0], (B)x[1], (C)x[2], (D)x[3]);
        return () => f(a, b, c, d);
    }

    private static Func<R> Close5<A, B, C, D, E, R>(Func<A, B, C, D, E, R> f, object[] x) {
        var (a, b, c, d, e) = ((A)x[0], (B)x[1], (C)x[2], (D)x[3], (E)x[4]);
        return () => f(a, b, c, d, e);
    }

    private static Func<R> Close6<A, B, C, D, E, F, R>(Func<A, B, C, D, E, F, R> f, object[] x) {
        var (a, b, c, d, e, g) = ((A)x[0], (B)x[1], (C)x[2], (D)x[3], (E)x[4], (F)x[5]);
        return () => f(a, b, c, d, e, g);
    }

    private static Func<R> Close7<A, B, C, D, E, F, G, R>(Func<A, B, C, D, E, F, G, R> f, object[] x) {
        var (a, b, c, d, e, g, h) = ((A)x[0], (B)x[1], (C)x[2], (D)x[3], (E)x[4], (F)x[5], (G)x[6]);
        return () => f(a, b, c, d, e, g, h);
    }

    private static Func<R> Close8<A, B, C, D, E, F, G, H, R>(Func<A, B, C, D, E, F, G, H, R> f, object[] x) {
        var (a, b, c, d, e, g, h, i) = ((A)x[0], (B)x[1], (C)x[2], (D)x[3], (E)x[4], (F)x[5], (G)x[6], (H)x[7]);
        return () => f(a, b, c, d, e, g, h, i);
    }
}
