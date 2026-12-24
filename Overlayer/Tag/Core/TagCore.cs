using Microsoft.ClearScript;
using Overlayer.Tag.Compile;
using System.Linq.Expressions;
using System.Reflection;

namespace Overlayer.Tag.Core;

[Flags]
public enum TagType {
    None = 0,

    ProcessFormat = 1 << 8,

    JsOnly = 1 << 9,

    Hide = 1 << 16,

    Advanced = 1 << 24,
}

public enum TagMemberType {
    Unknown = 0,
    Method,
    Property,
    Field,
    JS,
    O5Script,
}

public class TagCore {
    public string Name { get; }
    public string Description { get; } = null;
    public TagType TagType { get; }
    public MemberInfo Member { get; }
    public TagMemberType MemberType { get; }
    public ScriptObject JSFunction { get; }
    public O5ScriptTagSource Script { get; }
    public ParameterInfo[] Parameters { get; }
    public int RequiredParameterCount { get; }
    public Type ReturnType { get; }

    private Func<object[], object> _compiledDelegate;
    // All-defaults arguments, normalized once (DefaultValue reads are reflection).
    private object[] _defaultArgs;
    private object[] DefaultArgs => _defaultArgs ??= NormalizeArgs([], 0);
    private readonly Type[] _parameterTypes = [];
    private readonly bool _variadic;

    public bool IsMethod => MemberType == TagMemberType.Method;
    public bool IsProperty => MemberType == TagMemberType.Property;
    public bool IsField => MemberType == TagMemberType.Field;
    public bool IsJS => MemberType == TagMemberType.JS;
    public bool IsO5Script => MemberType == TagMemberType.O5Script;
    public bool IsHidden => (TagType & TagType.Hide) != 0;

    public TagCore(string name, MemberInfo member, TagType tagType, string description = null) {
        Name = name;
        Description = description;
        TagType = tagType;
        Member = member;

        if (member is MethodInfo) {
            MemberType = TagMemberType.Method;
        } else if (member is PropertyInfo) {
            MemberType = TagMemberType.Property;
        } else if (member is FieldInfo) {
            MemberType = TagMemberType.Field;
        }

        switch (member) {
            case MethodInfo method:
                Parameters = method.GetParameters();
                ReturnType = method.ReturnType;
                break;
            case PropertyInfo prop:
                Parameters = prop.GetGetMethod()?.GetParameters() ?? [];
                ReturnType = prop.PropertyType;
                break;
            case FieldInfo field:
                Parameters = [];
                ReturnType = field.FieldType;
                break;
            default:
                Parameters = [];
                ReturnType = typeof(void);
                break;
        }

        _parameterTypes = [.. Parameters.Select(p => p.ParameterType)];
        _variadic = Parameters is [.., var last]
            && last.GetCustomAttribute<ParamArrayAttribute>() is not null;

        RequiredParameterCount = 0;
        foreach (var p in Parameters) {
            if (!p.HasDefaultValue) {
                RequiredParameterCount++;
            }
        }
    }

    /// <summary>Returns made-up values in place of <see cref="Member"/> (HUD preview).</summary>
    internal bool IsStandIn { get; }

    // Same name, arguments and result type as the real tag, so a text compiles the same way.
    private TagCore(TagCore real, Func<object[], object> values) {
        Name = real.Name;
        Description = real.Description;
        TagType = real.TagType;
        Member = real.Member;
        MemberType = real.MemberType;
        Script = real.Script;
        Parameters = real.Parameters;
        RequiredParameterCount = real.RequiredParameterCount;
        ReturnType = real.ReturnType;
        _parameterTypes = real._parameterTypes;
        _variadic = real._variadic;
        IsStandIn = true;
        Type result = ReturnType;
        _compiledDelegate = args => result == typeof(void) ? null : CoerceArg(values(args), result);
    }

    /// <summary>A stand-in for <paramref name="real"/> whose value comes from <paramref name="values"/> (gets the call's arguments).</summary>
    internal static TagCore StandIn(TagCore real, Func<object[], object> values) => new(real, values);

    public class JSParameterInfo : ParameterInfo {
        private readonly string _name;
        private readonly Type _type;
        private readonly bool _hasDefault;

        public JSParameterInfo(string name, Type type, int position, bool hasDefault = false) {
            _name = name;
            _type = type;
            _hasDefault = hasDefault;
            NameImpl = name;
            ClassImpl = type;
            PositionImpl = position;
            AttrsImpl = hasDefault ? ParameterAttributes.HasDefault : ParameterAttributes.None;
        }

        public override string Name => _name ?? NameImpl;
        public override Type ParameterType => _type ?? ClassImpl;

        public override bool HasDefaultValue => _hasDefault;
        public override object DefaultValue => Undefined.Value;
        public override object RawDefaultValue => Undefined.Value;
    }

    public TagCore(string name, ScriptObject jsInvoker, string[] paramNames, TagType tagType, string description = null, Type returnType = null) {
        Name = name;
        Description = description;
        TagType = tagType & ~TagType.Advanced;
        Member = null;
        MemberType = TagMemberType.JS;
        JSFunction = jsInvoker;
        ReturnType = returnType ?? typeof(object);

        Parameters = new ParameterInfo[paramNames.Length];
        for (int i = 0; i < paramNames.Length; i++) {
            string paramName = paramNames[i];
            bool isOptional = paramName.EndsWith('?');
            if (isOptional) {
                paramName = paramName[..^1];
            }

            Parameters[i] = new JSParameterInfo(paramName, typeof(object), i, isOptional);
        }

        RequiredParameterCount = Parameters.Count(p => !p.HasDefaultValue);
    }

    public TagCore(string name, O5ScriptTagSource script, string description = null) {
        Name = name;
        Description = description;
        MemberType = TagMemberType.O5Script;
        Script = script;
        ReturnType = script.ReturnType;
        Parameters = [];
    }

    internal static object CoerceArg(object value, Type target) {
        if (target == null) {
            throw new ArgumentNullException(nameof(target));
        }
        if (value == null) {
            return target.IsValueType && Nullable.GetUnderlyingType(target) == null
                ? Activator.CreateInstance(target)
                : null;
        }
        if (target.IsInstanceOfType(value)) {
            return value;
        }
        Type nonNullable = Nullable.GetUnderlyingType(target) ?? target;
        if (target != nonNullable) {
            return CoerceArg(value, nonNullable);
        }
        if (target == typeof(string)) {
            return value.ToString();
        }
        if (target.IsEnum) {
            if (value is string name) {
                return Enum.Parse(target, name, true);
            }
            return Enum.ToObject(target, value);
        }
        if (value is string text) {
            return ArgConverter.Convert(text, target);
        }
        if (value is IConvertible && (target.IsPrimitive || target == typeof(decimal))) {
            return Convert.ChangeType(value, target, System.Globalization.CultureInfo.InvariantCulture);
        }
        throw new InvalidCastException(
            $"Cannot convert '{value.GetType().FullName}' to '{target.FullName}'.");
    }

    private static object DefaultOf(Type type) {
        return type.IsValueType ? Activator.CreateInstance(type) : null;
    }

    private object[] NormalizeArgs(object[] args, int count) {
        var parameters = Parameters;
        int fixedCount = _variadic ? parameters.Length - 1 : parameters.Length;
        var normalized = new object[parameters.Length];
        for (int i = 0; i < parameters.Length; i++) {
            if (_variadic && i == parameters.Length - 1) {
                Type elementType = parameters[i].ParameterType.GetElementType() ?? typeof(object);
                int extra = Math.Max(0, count - fixedCount);
                var packed = Array.CreateInstance(elementType, extra);
                for (int j = 0; j < extra; j++) {
                    packed.SetValue(CoerceArg(args[fixedCount + j], elementType), j);
                }
                normalized[i] = packed;
            } else if (i < count) {
                normalized[i] = CoerceArg(args[i], _parameterTypes[i]);
            } else if (count > 0) {
                normalized[i] = DefaultArgs[i];
            } else if (parameters[i].HasDefaultValue) {
                try {
                    object fallback = parameters[i].DefaultValue;
                    if (fallback == null || fallback == DBNull.Value || fallback == Type.Missing) {
                        normalized[i] = DefaultOf(parameters[i].ParameterType);
                    } else {
                        normalized[i] = CoerceArg(fallback, parameters[i].ParameterType);
                    }
                } catch {
                    normalized[i] = DefaultOf(parameters[i].ParameterType);
                }
            } else {
                normalized[i] = DefaultOf(parameters[i].ParameterType);
            }
        }
        return normalized;
    }

    // Normalize once, then InvokeNormalized each frame (no coercion or reflection).
    internal object[] NormalizeForInvoke(object[] args) =>
        IsJS || (args != null && args.Length == 0 && Parameters.Length == 0) ? args : NormalizeArgs(args, args?.Length ?? 0);

    // Already what NormalizeArgs would return, so the array can be passed on as it is.
    private bool IsNormalized(object[] args) {
        if (args.Length != _parameterTypes.Length || _variadic) return false;
        for (int i = 0; i < args.Length; i++) {
            if (args[i] == null || !_parameterTypes[i].IsInstanceOfType(args[i])) return false;
        }
        return true;
    }

    /// <summary>
    /// Compiles a call with fixed arguments (from <see cref="NormalizeForInvoke"/>, or the defaults) that
    /// returns its result unboxed. Null for tags without a member of their own (JS, script, stand-in).
    /// The tag's exceptions are not wrapped.
    /// </summary>
    internal Func<T> CreateReader<T>(object[] normalized = null) {
        if (IsStandIn || Member == null) return null;
        normalized ??= DefaultArgs;
        if (Runtime.FixedCall.Bind(Member, normalized) is Func<T> direct) return direct;
        Expression call = Member switch {
            MethodInfo method => Expression.Call(null, method, normalized.Select((arg, i) => Expression.Constant(arg, _parameterTypes[i]))),
            PropertyInfo property => Expression.Property(null, property),
            FieldInfo field => Expression.Field(null, field),
            _ => throw new NotSupportedException($"Unsupported MemberType: {MemberType}"),
        };
        return Expression.Lambda<Func<T>>(Expression.Convert(call, typeof(T))).Compile();
    }

    internal object InvokeNormalized(object[] normalized) {
        if (IsJS || _compiledDelegate == null) return Invoke(normalized);
        try {
            return _compiledDelegate(normalized);
        } catch (Exception e) {
            throw new TargetInvocationException(e);
        }
    }

    private static object[] First(object[] args, int count) {
        var first = new object[count];
        Array.Copy(args, first, count);
        return first;
    }

    public object Invoke(params object[] args) => InvokeFirst(args, args?.Length ?? 0);

    /// <summary>Passes only the first <paramref name="count"/> arguments; the other parameters take their defaults.</summary>
    internal object InvokeFirst(object[] args, int count) {
        if (IsJS) {
            try {
                return JSFunction.Invoke(false, args != null && count < args.Length ? First(args, count) : args);
            } catch (ObjectDisposedException) {
                return null;
            }
        }

        if (!IsStandIn) {
            if (IsO5Script) {
                return Script.GetValue();
            }
            if (MemberType == TagMemberType.Unknown || Member == null) {
                return null;
            }
        }

        if (_compiledDelegate == null) {
            var argsParam = Expression.Parameter(typeof(object[]), "args");
            Expression call;

            switch (MemberType) {
                case TagMemberType.Method:
                    var method = (MethodInfo)Member;
                    var paramExpressions = new Expression[Parameters.Length];
                    for (int i = 0; i < Parameters.Length; i++) {
                        var accessor = Expression.ArrayIndex(argsParam, Expression.Constant(i));
                        paramExpressions[i] = Expression.Convert(accessor, Parameters[i].ParameterType);
                    }
                    call = Expression.Call(null, method, paramExpressions);
                    break;

                case TagMemberType.Property:
                    call = Expression.Property(null, (PropertyInfo)Member);
                    break;

                case TagMemberType.Field:
                    call = Expression.Field(null, (FieldInfo)Member);
                    break;

                default:
                    throw new NotSupportedException($"Unsupported MemberType: {MemberType}");
            }

            var castResult = Expression.Convert(call, typeof(object));
            _compiledDelegate = Expression.Lambda<Func<object[], object>>(castResult, argsParam).Compile();
        }

        object[] normalized = args == null || count == 0
            ? DefaultArgs
            : count == args.Length && IsNormalized(args) ? args : NormalizeArgs(args, count);
        try {
            return _compiledDelegate(normalized);
        } catch (Exception e) {
            throw new TargetInvocationException(e);
        }
    }

    public override string ToString() {
        var paramList = Parameters.Length > 0
            ? string.Join(", ", Parameters.Select(p => p != null ? $"{p.ParameterType.Name} {p.Name}" : "object arg"))
            : "None";

        return $"Name: {Name} | " +
               $"Type: {TagType} | " +
               $"Return: {ReturnType.Name} | " +
               $"Params: ({paramList}) | " +
               $"IsJS: {IsJS} | " +
               $"Compiled: {(_compiledDelegate != null || IsJS ? "Yes" : "No")}";
    }
}
