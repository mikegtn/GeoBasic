using System.Reflection;
using System.Reflection.Emit;

namespace GeoBasic.Core;

internal sealed partial class NativeBlock
{
    private sealed partial class Emitter
    {
        private static MethodInfo StringMethod(string name, params Type[] parameterTypes) =>
            typeof(string).GetMethod(name, parameterTypes)!;
        private static MethodInfo LibraryMethod(string name) => typeof(StandardLibrary).GetMethod(name, Members)!;
        private static MethodInfo CollectionLibraryMethod(string name) => typeof(CollectionLibrary).GetMethod(name, Members)!;

        private ValueType StringBinary(string operation)
        {
            switch (operation)
            {
                case "&":
                    il.Emit(OpCodes.Call, StringMethod(nameof(string.Concat), typeof(string), typeof(string)));
                    return ValueType.String;
                case "=": case "<>":
                    il.Emit(OpCodes.Call, StringMethod(nameof(string.Equals), typeof(string), typeof(string)));
                    if (operation == "<>")
                        InvertBoolean();
                    return ValueType.Boolean;
                case "<": case "<=": case ">": case ">=":
                    il.Emit(OpCodes.Call, StringMethod(nameof(string.CompareOrdinal), typeof(string), typeof(string)));
                    il.Emit(OpCodes.Ldc_I4_0);
                    il.Emit(operation is "<" or ">=" ? OpCodes.Clt : OpCodes.Cgt);
                    if (operation is "<=" or ">=")
                        InvertBoolean();
                    return ValueType.Boolean;
                default:
                    throw new UnsupportedBlockException();
            }
        }

        private bool TryStringBuiltin(CallExpr call, out ValueType result)
        {
            result = ValueType.Nothing;
            if (call.TypeArguments is { Count: > 0 })
                return false;

            string name;
            IReadOnlyList<Expr> arguments = call.Arguments;
            if (call.Callee is MemberExpr receiver && call.ReceiverRoutine is { IsBuiltin: true } binding)
            {
                name = binding.Name;
                arguments = [receiver.Receiver, .. call.Arguments];
            }
            else if (call.Callee is BuiltinNameExpr builtin)
                name = builtin.Name;
            else if (call.Callee is NameExpr plain && isUnshadowedBuiltin?.Invoke(plain.Name) == true)
                name = plain.Name;
            else
                return false;

            switch (name.ToUpperInvariant())
            {
                case "LEN":
                    RequireArgumentCount(1);
                    var sized = Expression(arguments[0]);
                    if (sized == ValueType.String)
                    {
                        il.Emit(OpCodes.Callvirt, typeof(string).GetProperty(nameof(string.Length))!.GetMethod!);
                        il.Emit(OpCodes.Conv_I8);
                    }
                    else if (IsArray(sized))
                    {
                        Span();
                        il.Emit(OpCodes.Call, LibraryMethod(nameof(StandardLibrary.Length)));
                    }
                    else
                        throw new UnsupportedBlockException();
                    result = ValueType.Integer;
                    return true;
                case "TOSTR":
                    RequireArgumentCount(1);
                    var converted = Expression(arguments[0]);
                    if (converted != ValueType.String)
                        il.Emit(OpCodes.Call, LibraryMethod(converted switch
                        {
                            ValueType.Integer => nameof(StandardLibrary.FormatInteger),
                            ValueType.Double => nameof(StandardLibrary.FormatDouble),
                            ValueType.Boolean => nameof(StandardLibrary.FormatBoolean),
                            _ => throw new UnsupportedBlockException()
                        }));
                    result = ValueType.String;
                    return true;
                case "LEFT": case "RIGHT":
                    Arguments(ValueType.String, ValueType.Integer);
                    Span();
                    il.Emit(OpCodes.Call, LibraryMethod(name.Equals("Left", StringComparison.OrdinalIgnoreCase)
                        ? nameof(StandardLibrary.Left) : nameof(StandardLibrary.Right)));
                    result = ValueType.String;
                    return true;
                case "MID":
                    Arguments(ValueType.String, ValueType.Integer, ValueType.Integer);
                    Span();
                    il.Emit(OpCodes.Call, LibraryMethod(nameof(StandardLibrary.Mid)));
                    result = ValueType.String;
                    return true;
                case "TRIM": case "UCASE": case "LCASE":
                    Arguments(ValueType.String);
                    il.Emit(OpCodes.Callvirt, StringMethod(name.ToUpperInvariant() switch
                    {
                        "TRIM" => nameof(string.Trim),
                        "UCASE" => nameof(string.ToUpperInvariant),
                        _ => nameof(string.ToLowerInvariant)
                    }));
                    result = ValueType.String;
                    return true;
                case "INSTR":
                    RequireArgumentCount(2);
                    Require(Expression(arguments[0]), ValueType.String);
                    if (arguments[1] is LiteralExpr { Value: string { Length: 1 } character })
                    {
                        // The char overload has the same ordinal, UTF-16
                        // code-unit search semantics as the string overload.
                        il.Emit(OpCodes.Ldc_I4, (int)character[0]);
                        il.Emit(OpCodes.Callvirt, StringMethod(nameof(string.IndexOf), typeof(char)));
                        il.Emit(OpCodes.Conv_I8);
                        il.Emit(OpCodes.Ldc_I8, 1L);
                        il.Emit(OpCodes.Add);
                    }
                    else
                    {
                        Require(Expression(arguments[1]), ValueType.String);
                        il.Emit(OpCodes.Call, LibraryMethod(nameof(StandardLibrary.InStr)));
                    }
                    result = ValueType.Integer;
                    return true;
                case "INSTRANY": case "INSTRNOTANY":
                    Arguments(ValueType.String, ValueType.String, ValueType.Integer);
                    Span();
                    il.Emit(OpCodes.Call, LibraryMethod(name.Equals("InStrAny", StringComparison.OrdinalIgnoreCase)
                        ? nameof(StandardLibrary.InStrAny) : nameof(StandardLibrary.InStrNotAny)));
                    result = ValueType.Integer;
                    return true;
                case "URLENCODE": case "URLDECODE":
                    Arguments(ValueType.String);
                    Span();
                    il.Emit(OpCodes.Call, typeof(UrlText).GetMethod(name.Equals("URLEncode", StringComparison.OrdinalIgnoreCase)
                        ? nameof(UrlText.Encode) : nameof(UrlText.Decode), Members)!);
                    result = ValueType.String;
                    return true;
                case "CHARCODE":
                    Arguments(ValueType.String);
                    Span();
                    il.Emit(OpCodes.Call, LibraryMethod(nameof(StandardLibrary.CharCode)));
                    result = ValueType.Integer;
                    return true;
                case "CHARFROMCODE":
                    Arguments(ValueType.Integer);
                    Span();
                    il.Emit(OpCodes.Call, LibraryMethod(nameof(StandardLibrary.CharFromCode)));
                    result = ValueType.String;
                    return true;
                case "CHARISLETTER": case "CHARISDIGIT": case "CHARISWHITESPACE":
                    Arguments(ValueType.String);
                    Span();
                    il.Emit(OpCodes.Call, LibraryMethod(name.ToUpperInvariant() switch
                    {
                        "CHARISLETTER" => nameof(StandardLibrary.CharIsLetter),
                        "CHARISDIGIT" => nameof(StandardLibrary.CharIsDigit),
                        _ => nameof(StandardLibrary.CharIsWhitespace)
                    }));
                    result = ValueType.Boolean;
                    return true;
                case "REPLACE":
                    il.Emit(OpCodes.Ldstr, name);
                    Arguments(ValueType.String, ValueType.String, ValueType.String);
                    Span();
                    il.Emit(OpCodes.Call, LibraryMethod(nameof(StandardLibrary.Replace)));
                    result = ValueType.String;
                    return true;
                case "SPLIT":
                    Arguments(ValueType.String, ValueType.String);
                    Span();
                    il.Emit(OpCodes.Call, CollectionLibraryMethod(nameof(CollectionLibrary.Split)));
                    result = ValueType.StringArray;
                    return true;
                case "JOIN":
                    il.Emit(OpCodes.Ldstr, name);
                    Arguments(ValueType.StringArray, ValueType.String);
                    Span();
                    il.Emit(OpCodes.Call, CollectionLibraryMethod(nameof(CollectionLibrary.Join)));
                    result = ValueType.String;
                    return true;
                default:
                    return false;
            }

            void RequireArgumentCount(int count)
            {
                if (arguments.Count != count)
                    throw new UnsupportedBlockException();
            }

            void Arguments(params ValueType[] types)
            {
                RequireArgumentCount(types.Length);
                for (int i = 0; i < types.Length; i++)
                    Require(Expression(arguments[i]), types[i]);
            }

            void Span()
            {
                il.Emit(OpCodes.Ldarg_0);
                il.Emit(OpCodes.Ldc_I4, Location(call.Span));
                il.Emit(OpCodes.Call, ContextMethod("GetLocation"));
            }
        }
    }
}
