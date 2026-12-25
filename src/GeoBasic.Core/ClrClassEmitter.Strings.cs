using System.Reflection;
using System.Reflection.Emit;

namespace GeoBasic.Core;

internal sealed partial class ClrClassEmitter
{
    private static MethodInfo StringMethod(string name, params Type[] types) =>
        typeof(string).GetMethod(name, types)!;

    private static MethodInfo StringRuntimeMethod(string name) => typeof(ClrStringRuntime).GetMethod(name)!;

    private Type EmitStringBuiltin(CallExpr call, string name, IReadOnlyList<Expr> arguments)
    {
        Type result = typeof(string);
        switch (name.ToUpperInvariant())
        {
            case "LEN":
                RequireCount(1);
                var sized = EmitExpression(arguments[0]);
                if (sized == typeof(string))
                {
                    il.Emit(OpCodes.Callvirt, typeof(string).GetProperty(nameof(string.Length))!.GetMethod!);
                    il.Emit(OpCodes.Conv_I8);
                }
                else if (sized?.IsArray == true)
                {
                    Span();
                    il.Emit(OpCodes.Call, StringRuntimeMethod(nameof(ClrStringRuntime.ArrayLength)));
                }
                else
                    throw new ClrClassUnsupportedException();
                result = typeof(long);
                break;
            case "TOSTR":
                RequireCount(1);
                var converted = EmitExpression(arguments[0]);
                if (converted != typeof(string))
                    il.Emit(OpCodes.Call, StringRuntimeMethod(converted switch
                    {
                        var type when type == typeof(long) => nameof(ClrStringRuntime.FormatInteger),
                        var type when type == typeof(double) => nameof(ClrStringRuntime.FormatDouble),
                        var type when type == typeof(bool) => nameof(ClrStringRuntime.FormatBoolean),
                        _ => throw new ClrClassUnsupportedException()
                    }));
                break;
            case "TRIM": case "UCASE": case "LCASE":
                EmitArgumentsOfTypes(typeof(string));
                il.Emit(OpCodes.Callvirt, StringMethod(name.ToUpperInvariant() switch
                {
                    "TRIM" => nameof(string.Trim),
                    "UCASE" => nameof(string.ToUpperInvariant),
                    _ => nameof(string.ToLowerInvariant)
                }));
                break;
            case "LEFT": case "RIGHT":
                EmitArgumentsOfTypes(typeof(string), typeof(long));
                Span();
                il.Emit(OpCodes.Call, StringRuntimeMethod(name.Equals("Left", StringComparison.OrdinalIgnoreCase)
                    ? nameof(ClrStringRuntime.Left) : nameof(ClrStringRuntime.Right)));
                break;
            case "MID":
                EmitArgumentsOfTypes(typeof(string), typeof(long), typeof(long));
                Span();
                il.Emit(OpCodes.Call, StringRuntimeMethod(nameof(ClrStringRuntime.Mid)));
                break;
            case "INSTR":
                RequireCount(2);
                Require(EmitExpression(arguments[0]), typeof(string));
                if (arguments[1] is LiteralExpr { Value: string { Length: 1 } character })
                {
                    il.Emit(OpCodes.Ldc_I4, (int)character[0]);
                    il.Emit(OpCodes.Callvirt, StringMethod(nameof(string.IndexOf), typeof(char)));
                    il.Emit(OpCodes.Conv_I8);
                    il.Emit(OpCodes.Ldc_I8, 1L);
                    il.Emit(OpCodes.Add);
                }
                else
                {
                    Require(EmitExpression(arguments[1]), typeof(string));
                    il.Emit(OpCodes.Call, StringRuntimeMethod(nameof(ClrStringRuntime.InStr)));
                }
                result = typeof(long);
                break;
            case "INSTRANY": case "INSTRNOTANY":
                EmitArgumentsOfTypes(typeof(string), typeof(string), typeof(long));
                Span();
                il.Emit(OpCodes.Call, StringRuntimeMethod(name.Equals("InStrAny", StringComparison.OrdinalIgnoreCase)
                    ? nameof(ClrStringRuntime.InStrAny) : nameof(ClrStringRuntime.InStrNotAny)));
                result = typeof(long);
                break;
            case "URLENCODE": case "URLDECODE":
                EmitArgumentsOfTypes(typeof(string));
                Span();
                il.Emit(OpCodes.Call, StringRuntimeMethod(name.Equals("URLEncode", StringComparison.OrdinalIgnoreCase)
                    ? nameof(ClrStringRuntime.UrlEncode) : nameof(ClrStringRuntime.UrlDecode)));
                break;
            case "CHARCODE":
                EmitArgumentsOfTypes(typeof(string));
                Span();
                il.Emit(OpCodes.Call, StringRuntimeMethod(nameof(ClrStringRuntime.CharCode)));
                result = typeof(long);
                break;
            case "CHARFROMCODE":
                EmitArgumentsOfTypes(typeof(long));
                Span();
                il.Emit(OpCodes.Call, StringRuntimeMethod(nameof(ClrStringRuntime.CharFromCode)));
                break;
            case "CHARISLETTER": case "CHARISDIGIT": case "CHARISWHITESPACE":
                EmitArgumentsOfTypes(typeof(string));
                Span();
                il.Emit(OpCodes.Call, StringRuntimeMethod(name.ToUpperInvariant() switch
                {
                    "CHARISLETTER" => nameof(ClrStringRuntime.CharIsLetter),
                    "CHARISDIGIT" => nameof(ClrStringRuntime.CharIsDigit),
                    _ => nameof(ClrStringRuntime.CharIsWhitespace)
                }));
                result = typeof(bool);
                break;
            case "REPLACE":
                il.Emit(OpCodes.Ldstr, name);
                EmitArgumentsOfTypes(typeof(string), typeof(string), typeof(string));
                Span();
                il.Emit(OpCodes.Call, StringRuntimeMethod(nameof(ClrStringRuntime.Replace)));
                break;
            case "SPLIT":
                EmitArgumentsOfTypes(typeof(string), typeof(string));
                Span();
                il.Emit(OpCodes.Call, StringRuntimeMethod(nameof(ClrStringRuntime.Split)));
                result = typeof(string[]);
                break;
            case "JOIN":
                il.Emit(OpCodes.Ldstr, name);
                EmitArgumentsOfTypes(typeof(string[]), typeof(string));
                Span();
                il.Emit(OpCodes.Call, StringRuntimeMethod(nameof(ClrStringRuntime.Join)));
                break;
            default:
                throw new ClrClassUnsupportedException();
        }
        return result;

        void RequireCount(int count)
        {
            if (arguments.Count != count)
                throw new ClrClassUnsupportedException();
        }

        void EmitArgumentsOfTypes(params Type[] types)
        {
            RequireCount(types.Length);
            for (int i = 0; i < types.Length; i++)
                Require(EmitExpression(arguments[i]), types[i]);
        }

        void Span() => LoadCollectionSpan(call.Span);
    }
}
