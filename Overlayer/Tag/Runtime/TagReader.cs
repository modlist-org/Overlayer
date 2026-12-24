using Overlayer.Native;
using Overlayer.Patch.Lazy;
using Overlayer.Tag.Core;
using Overlayer.V8;

namespace Overlayer.Tag.Runtime;

/// <summary>Reads a tag for a native expression, with the value and the side effects of <c>Tag.Name(…)</c> in V8.</summary>
internal abstract unsafe class TagReader {
    private string name;
    private bool patched;
    private int touched;

    /// <summary>Resumes the evaluation with the tag's value and returns where it stops next.</summary>
    internal abstract int Read(OvState* state);

    /// <summary>Null when V8 has to run the expression.</summary>
    internal static TagReader Create(TagCore tag, OvExpr.Site site) {
        if (tag == null || tag.IsJS) {
            return null;
        }
        var reader = tag.IsO5Script && !tag.IsStandIn ? new Script(tag.Script) : CreateForMember(tag, site);
        if (reader != null) {
            reader.name = tag.Name;
            reader.patched = NeedsPatchResolver.GetRequiredPatchTypes(tag).Count > 0;
            reader.touched = Environment.TickCount - 1000;
        }
        return reader;
    }

    private static TagReader CreateForMember(TagCore tag, OvExpr.Site site) {
        if (tag.Member == null && !tag.IsStandIn) {
            return null;
        }
        object[] literals = site.Literals;
        int count = site.ArgumentCount;
        if (site.Bare) {
            // Only then the generated function converts to a value.
            if (tag.RequiredParameterCount > 0) {
                return null;
            }
        } else if (!site.Qualified) {
            if (!ImplJsGenerator.HasFunction(tag)) {
                return null;
            }
            // The generated function passes the parameters it declares and nothing more.
            count = Math.Min(count, tag.Parameters.Length);
            if (literals != null && literals.Length > count) {
                Array.Resize(ref literals, count);
            }
        }
        var type = tag.ReturnType;
        if (literals == null || tag.IsStandIn) {
            return Boxed.Supports(type) ? new Boxed(tag, literals, count) : null;
        }
        object[] arguments;
        try {
            arguments = tag.NormalizeForInvoke(literals);
        } catch {
            // V8 reports the bad argument.
            return null;
        }
        if (type == typeof(double)) return new Double(tag.CreateReader<double>(arguments));
        if (type == typeof(float)) return new Single(tag.CreateReader<float>(arguments));
        if (type == typeof(int)) return new Int32(tag.CreateReader<int>(arguments));
        if (type == typeof(bool)) return new Boolean(tag.CreateReader<bool>(arguments));
        if (type == typeof(string)) return new Text(tag.CreateReader<string>(arguments));
        if (type == typeof(long) || type == typeof(uint) || type == typeof(short) || type == typeof(ushort)
            || type == typeof(byte) || type == typeof(sbyte)) return new Double(tag.CreateReader<double>(arguments));
        return null;
    }

    private void Touch() {
        int now = Environment.TickCount;
        if (unchecked(now - touched) >= 1000) {
            touched = now;
            LazyPatchController.Touch(name);
        }
    }

    // As in V8 the caller sees null.
    private int Fail(OvState* state, Exception e) {
        TagAccessHelper.Report(name, e);
        return OvExpr.ResumeNull(state);
    }

    private sealed class Double(Func<double> read) : TagReader {
        internal override int Read(OvState* state) {
            double value;
            try {
                if (patched) Touch();
                value = read();
            } catch (Exception e) {
                return Fail(state, e);
            }
            return OvExpr.Resume(state, value);
        }
    }

    private sealed class Single(Func<float> read) : TagReader {
        internal override int Read(OvState* state) {
            float value;
            try {
                if (patched) Touch();
                value = read();
            } catch (Exception e) {
                return Fail(state, e);
            }
            return OvExpr.Resume(state, (double)value);
        }
    }

    private sealed class Int32(Func<int> read) : TagReader {
        internal override int Read(OvState* state) {
            int value;
            try {
                if (patched) Touch();
                value = read();
            } catch (Exception e) {
                return Fail(state, e);
            }
            return OvExpr.Resume(state, (double)value);
        }
    }

    private sealed class Boolean(Func<bool> read) : TagReader {
        internal override int Read(OvState* state) {
            bool value;
            try {
                if (patched) Touch();
                value = read();
            } catch (Exception e) {
                return Fail(state, e);
            }
            return OvExpr.Resume(state, value);
        }
    }

    private sealed class Text(Func<string> read) : TagReader {
        internal override int Read(OvState* state) {
            string value;
            try {
                if (patched) Touch();
                value = read();
            } catch (Exception e) {
                return Fail(state, e);
            }
            return OvExpr.Resume(state, value);
        }
    }

    private sealed class Script(O5ScriptTagSource script) : TagReader {
        internal override int Read(OvState* state) {
            double number;
            string text;
            try {
                if (!script.TryEvaluate(out number, out text)) {
                    return OvExpr.ResumeNull(state);
                }
            } catch (Exception e) {
                return Fail(state, e);
            }
            return text != null ? OvExpr.Resume(state, text) : OvExpr.Resume(state, number);
        }
    }

    /// <summary>A tag called with arguments that change, or a stand-in.</summary>
    private sealed class Boxed(TagCore tag, object[] literals, int count) : TagReader {
        internal static bool Supports(Type type) => type == typeof(string) || !type.IsEnum
            && Type.GetTypeCode(type) is TypeCode.Boolean or (>= TypeCode.SByte and <= TypeCode.UInt32) or TypeCode.Int64 or TypeCode.Single or TypeCode.Double;

        internal override int Read(OvState* state) {
            object value;
            try {
                if (patched) Touch();
                var arguments = literals;
                if (arguments == null) {
                    arguments = new object[count];
                    for (int i = 0; i < count; i++) {
                        arguments[i] = OvExpr.Argument(state, i);
                    }
                }
                value = tag.InvokeFirst(arguments, count);
            } catch (Exception e) {
                return Fail(state, e);
            }
            return value switch {
                null => OvExpr.ResumeNull(state),
                double number => OvExpr.Resume(state, number),
                string text => OvExpr.Resume(state, text),
                bool flag => OvExpr.Resume(state, flag),
                _ => OvExpr.Resume(state, Convert.ToDouble(value, System.Globalization.CultureInfo.InvariantCulture)),
            };
        }
    }

    /// <summary>A number that is not a tag's, such as a graph's time.</summary>
    internal sealed class Variable : TagReader {
        internal double Value;

        internal override int Read(OvState* state) => OvExpr.Resume(state, Value);
    }
}
