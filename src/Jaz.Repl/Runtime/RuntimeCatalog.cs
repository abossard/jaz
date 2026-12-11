using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Jaz.Repl.Ast;
using Jaz.Repl.Security;

namespace Jaz;

internal sealed record StaticTypeBinding(string Name);

internal enum RuntimeArgumentDirection
{
    Value,
    Out
}

internal sealed class RuntimeArgument
{
    public RuntimeArgument(
        object? value,
        string? name = null,
        RuntimeArgumentDirection direction = RuntimeArgumentDirection.Value,
        Action<object?>? outWriter = null)
    {
        Value = value;
        Name = name;
        Direction = direction;
        OutWriter = outWriter;
    }

    public object? Value { get; }

    public string? Name { get; }

    public RuntimeArgumentDirection Direction { get; }

    public Action<object?>? OutWriter { get; }
}

internal sealed class ScriptFunction
{
    private readonly Func<IReadOnlyList<object?>, CancellationToken, ValueTask<object?>> _invoker;

    public ScriptFunction(
        Func<IReadOnlyList<object?>, CancellationToken, ValueTask<object?>> invoker)
    {
        _invoker = invoker ?? throw new ArgumentNullException(nameof(invoker));
    }

    public ValueTask<object?> InvokeAsync(
        IReadOnlyList<object?> arguments,
        CancellationToken cancellationToken = default) =>
        _invoker(arguments, cancellationToken);

    public object? Invoke(
        IReadOnlyList<object?> arguments,
        CancellationToken cancellationToken = default) =>
        _invoker(arguments, cancellationToken).AsTask().GetAwaiter().GetResult();
}

internal sealed class ReplAwaitable
{
    private readonly Func<CancellationToken, ValueTask<object?>> _operation;

    public ReplAwaitable(Func<CancellationToken, ValueTask<object?>> operation) =>
        _operation = operation ?? throw new ArgumentNullException(nameof(operation));

    public ValueTask<object?> InvokeAsync(CancellationToken cancellationToken = default) =>
        _operation(cancellationToken);
}

internal sealed class GatherFunction
{
    public static GatherFunction Instance { get; } = new();

    private GatherFunction()
    {
    }
}

internal sealed record BoundedRegex(Regex Regex)
{
    public const double TimeoutSeconds = 2;
}

internal sealed record OrderedRuntimeItem(
    object? Value,
    IReadOnlyList<object?> Keys,
    int Index);

internal sealed class OrderedRuntimeSequence : IEnumerable<object?>
{
    public OrderedRuntimeSequence(
        IReadOnlyList<OrderedRuntimeItem> items,
        IReadOnlyList<bool> descending)
    {
        Items = items;
        Descending = descending;
    }

    public IReadOnlyList<OrderedRuntimeItem> Items { get; }

    public IReadOnlyList<bool> Descending { get; }

    public IEnumerator<object?> GetEnumerator() =>
        Items.Select(static item => item.Value).GetEnumerator();

    System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() =>
        GetEnumerator();
}

internal sealed class RuntimeGrouping(object? key) : IEnumerable<object?>
{
    public object? Key { get; } = key;

    public List<object?> Values { get; } = [];

    public IEnumerator<object?> GetEnumerator() => Values.GetEnumerator();

    System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() =>
        GetEnumerator();
}

internal sealed class RuntimeCatalog
{
    private readonly IReadOnlyList<string> _allowedPatterns;
    private readonly SandboxedFileSystem _fileSystem;
    private readonly string[] _staticTypes =
    [
        "Console",
        "Convert",
        "Math",
        "string",
        "int",
        "long",
        "double",
        "decimal",
        "bool",
        "char",
        "JsonNode",
        "Regex",
        "DateTime",
        "DateTimeOffset",
        "TimeSpan",
        "Guid",
        "Enumerable",
        "File",
        "Directory",
        "Path",
        "Array",
        "List",
        "Dictionary",
        "StringBuilder"
    ];

    public RuntimeCatalog(
        IReadOnlyList<string> allowedPatterns,
        SandboxedFileSystem fileSystem)
    {
        _allowedPatterns = allowedPatterns ?? throw new ArgumentNullException(nameof(allowedPatterns));
        _fileSystem = fileSystem ?? throw new ArgumentNullException(nameof(fileSystem));
    }

    public bool TryResolveStatic(string name, out object? value)
    {
        if (_staticTypes.Contains(name, StringComparer.Ordinal))
        {
            value = new StaticTypeBinding(name);
            return true;
        }

        if (name == "PI" || name == "E")
        {
            value = name == "PI" ? Math.PI : Math.E;
            return true;
        }

        value = null;
        return false;
    }

    public object? GetMember(
        object? receiver,
        string name,
        IReadOnlyList<string> typeArguments)
    {
        try
        {
            return GetMemberCore(receiver, name, typeArguments);
        }
        catch (UnsupportedMemberException)
        {
            throw new InvalidOperationException(
                $"The member '{DescribeReceiver(receiver)}.{name}' is not supported.");
        }
    }

    public async ValueTask<object?> InvokeMemberAsync(
        object? receiver,
        string name,
        IReadOnlyList<RuntimeArgument> arguments,
        IReadOnlyList<string> typeArguments,
        CancellationToken cancellationToken)
    {
        try
        {
            return await InvokeMemberCoreAsync(
                    receiver,
                    name,
                    arguments,
                    typeArguments,
                    cancellationToken)
                .ConfigureAwait(false);
        }
        catch (UnsupportedMemberException)
        {
            throw new InvalidOperationException(
                $"The member '{DescribeReceiver(receiver)}.{name}' is not supported.");
        }
    }

    private static string DescribeReceiver(object? receiver) =>
        receiver is StaticTypeBinding staticType ? staticType.Name : FamilyOf(receiver);

    private object? GetMemberCore(
        object? receiver,
        string name,
        IReadOnlyList<string> typeArguments)
    {
        if (receiver is StaticTypeBinding staticType)
        {
            string key = staticType.Name + "." + name;
            RequireAllowed(key);
            return staticType.Name switch
            {
                "Math" when name == "PI" => Math.PI,
                "Math" when name == "E" => Math.E,
                "int" when name == "MaxValue" => int.MaxValue,
                "int" when name == "MinValue" => int.MinValue,
                "long" when name == "MaxValue" => long.MaxValue,
                "long" when name == "MinValue" => long.MinValue,
                "double" when name == "NaN" => double.NaN,
                "double" when name == "PositiveInfinity" => double.PositiveInfinity,
                "double" when name == "NegativeInfinity" => double.NegativeInfinity,
                "DateTime" when name == "Now" => DateTime.Now,
                "DateTime" when name == "UtcNow" => DateTime.UtcNow,
                "DateTime" when name == "Today" => DateTime.Today,
                "DateTime" when name == "MinValue" => DateTime.MinValue,
                "DateTime" when name == "MaxValue" => DateTime.MaxValue,
                "DateTimeOffset" when name == "Now" => DateTimeOffset.Now,
                "DateTimeOffset" when name == "UtcNow" => DateTimeOffset.UtcNow,
                "DateTimeOffset" when name == "MinValue" => DateTimeOffset.MinValue,
                "DateTimeOffset" when name == "MaxValue" => DateTimeOffset.MaxValue,
                "TimeSpan" when name == "Zero" => TimeSpan.Zero,
                "TimeSpan" when name == "MinValue" => TimeSpan.MinValue,
                "TimeSpan" when name == "MaxValue" => TimeSpan.MaxValue,
                "Guid" when name == "Empty" => Guid.Empty,
                _ => ThrowMember()
            };
        }

        string family = FamilyOf(receiver);
        RequireAllowed(receiver, family + "." + name, "IEnumerable." + name);
        return receiver switch
        {
            string text => GetStringMember(text, name),
            StringBuilder builder => name switch
            {
                "Length" => builder.Length,
                _ => ThrowMember()
            },
            RuntimeGrouping group => name switch
            {
                "Key" => group.Key,
                "Count" => group.Values.Count,
                _ => ThrowMember()
            },
            Array array => GetArrayMember(array, name),
            System.Collections.IList list => GetListMember(list, name),
            System.Collections.IDictionary dictionary => GetDictionaryMember(dictionary, name),
            JsonNode node => GetJsonMember(node, name),
            DateTime value => GetDateTimeMember(value, name),
            DateTimeOffset value => GetDateTimeOffsetMember(value, name),
            TimeSpan value => GetTimeSpanMember(value, name),
            Guid => GetGuidMember(receiver, name),
            Match match => GetMatchMember(match, name),
            Group group => GetGroupMember(group, name),
            Exception exception => name switch
            {
                "Message" => exception.Message,
                "InnerException" => exception.InnerException,
                _ => ThrowMember()
            },
            System.Collections.DictionaryEntry entry => name switch
            {
                "Key" => entry.Key,
                "Value" => entry.Value,
                _ => ThrowMember()
            },
            JazTool tool => name switch
            {
                "Name" => tool.Name,
                "Description" => tool.Description,
                _ => ThrowMember()
            },
            JazToolGroup group => name switch
            {
                "Name" => group.Name,
                "Description" => group.Describe(),
                "Tools" => group.Tools,
                _ => ThrowMember()
            },
            null => throw new NullReferenceException($"Cannot read member '{name}' from null."),
            _ => ThrowMember()
        };
    }

    private async ValueTask<object?> InvokeMemberCoreAsync(
        object? receiver,
        string name,
        IReadOnlyList<RuntimeArgument> arguments,
        IReadOnlyList<string> typeArguments,
        CancellationToken cancellationToken)
    {
        if (receiver is StaticTypeBinding staticType)
        {
            RequireAllowed(staticType.Name + "." + name);
            return await InvokeStaticAsync(
                    staticType.Name,
                    name,
                    arguments,
                    typeArguments,
                    cancellationToken)
                .ConfigureAwait(false);
        }

        string family = FamilyOf(receiver);
        RequireAllowed(receiver, family + "." + name, "IEnumerable." + name);

        if (receiver is string text)
        {
            return InvokeString(text, name, arguments);
        }

        if (receiver is StringBuilder builder)
        {
            return InvokeStringBuilder(builder, name, arguments);
        }

        if (receiver is Array array && IsEnumerableMember(name))
        {
            return await InvokeEnumerableAsync(
                    array,
                    name,
                    arguments,
                    cancellationToken)
                .ConfigureAwait(false);
        }

        if (receiver is System.Collections.IList list &&
            receiver is not Array)
        {
            if (IsEnumerableMember(name) && !IsListOnlyMember(name))
            {
                return await InvokeEnumerableAsync(
                        list,
                        name,
                        arguments,
                        cancellationToken)
                    .ConfigureAwait(false);
            }

            return InvokeList(list, name, arguments);
        }

        if (receiver is System.Collections.IDictionary dictionary)
        {
            if (IsEnumerableMember(name))
            {
                return await InvokeEnumerableAsync(
                        dictionary,
                        name,
                        arguments,
                        cancellationToken)
                    .ConfigureAwait(false);
            }

            return InvokeDictionary(dictionary, name, arguments);
        }

        if (receiver is DateTime dateTime)
        {
            return InvokeDateTime(dateTime, name, arguments);
        }

        if (receiver is DateTimeOffset dateTimeOffset)
        {
            return InvokeDateTimeOffset(dateTimeOffset, name, arguments);
        }

        if (receiver is TimeSpan timeSpan)
        {
            return InvokeTimeSpan(timeSpan, name, arguments);
        }

        if (receiver is Guid guid)
        {
            return name switch
            {
                "ToString" => guid.ToString(Format(arguments)),
                _ => ThrowMember()
            };
        }

        if (receiver is JsonNode node)
        {
            return InvokeJson(node, name, arguments, typeArguments);
        }

        if (receiver is BoundedRegex regex)
        {
            return InvokeRegex(regex.Regex, name, arguments);
        }

        if (receiver is System.Collections.IEnumerable enumerable)
        {
            return await InvokeEnumerableAsync(
                    enumerable,
                    name,
                    arguments,
                    cancellationToken)
                .ConfigureAwait(false);
        }

        if (receiver is int or long or short or byte or sbyte or ushort or uint or ulong
            or float or double or decimal or bool or char)
        {
            return name switch
            {
                "ToString" => FormatValue(receiver, arguments),
                _ => ThrowMember()
            };
        }

        return name switch
        {
            _ when receiver is null => throw new NullReferenceException($"Cannot call '{name}' on null."),
            _ => ThrowMember()
        };
    }

    public object? GetIndex(object? receiver, IReadOnlyList<object?> arguments)
    {
        if (receiver is JazToolGroup group && arguments.Count == 1)
        {
            return group[Convert.ToString(arguments[0], CultureInfo.InvariantCulture)
                ?? throw new ArgumentException("A tool name is required.")];
        }

        if (receiver is string text && arguments.Count == 1)
        {
            return text[Convert.ToInt32(arguments[0], CultureInfo.InvariantCulture)];
        }

        if (receiver is Array array)
        {
            int[] indexes = arguments.Select(ConvertIndex).ToArray();
            return array.GetValue(indexes);
        }

        if (receiver is System.Collections.IList list && arguments.Count == 1)
        {
            return list[ConvertIndex(arguments[0])];
        }

        if (receiver is System.Collections.IDictionary dictionary && arguments.Count == 1)
        {
            return dictionary[RequireNonNull(arguments[0], "index")];
        }

        if (receiver is JsonArray jsonArray && arguments.Count == 1)
        {
            return jsonArray[ConvertIndex(arguments[0])];
        }

        if (receiver is JsonObject jsonObject && arguments.Count == 1)
        {
            string key = Convert.ToString(arguments[0], CultureInfo.InvariantCulture)
                ?? throw new ArgumentException("A JSON key is required.");
            return jsonObject[key];
        }

        throw new InvalidOperationException($"The value '{FamilyOf(receiver)}' does not have an allowed indexer.");
    }

    public void SetIndex(
        object? receiver,
        IReadOnlyList<object?> arguments,
        object? value)
    {
        if (receiver is Array array)
        {
            int[] indexes = arguments.Select(ConvertIndex).ToArray();
            array.SetValue(value, indexes);
            return;
        }

        if (receiver is System.Collections.IList list && arguments.Count == 1)
        {
            list[ConvertIndex(arguments[0])] = value;
            return;
        }

        if (receiver is System.Collections.IDictionary dictionary && arguments.Count == 1)
        {
            dictionary[RequireNonNull(arguments[0], "index")] = value;
            return;
        }

        if (receiver is JsonArray jsonArray && arguments.Count == 1)
        {
            jsonArray[ConvertIndex(arguments[0])] = ToJsonNode(value);
            return;
        }

        if (receiver is JsonObject jsonObject && arguments.Count == 1)
        {
            string key = Convert.ToString(arguments[0], CultureInfo.InvariantCulture)
                ?? throw new ArgumentException("A JSON key is required.");
            jsonObject[key] = ToJsonNode(value);
            return;
        }

        throw new InvalidOperationException($"The value '{FamilyOf(receiver)}' does not have an allowed writable indexer.");
    }

    public object? CreateValue(
        string type,
        IReadOnlyList<ReplTypeSyntax> typeArguments,
        IReadOnlyList<object?> arguments)
    {
        return type switch
        {
            "List" => CreateList(),
            "Dictionary" => CreateDictionary(),
            "StringBuilder" => arguments.Count switch
            {
                0 => new StringBuilder(),
                1 => new StringBuilder(ReplText.Of(ValueOrNull(arguments, 0))),
                _ => throw new ArgumentException("StringBuilder constructors accept zero or one argument.")
            },
            "Exception" => new Exception((string?)ValueOrNull(arguments, 0)),
            "ArgumentException" => new ArgumentException((string?)ValueOrNull(arguments, 0)),
            "ArgumentNullException" => new ArgumentNullException((string?)ValueOrNull(arguments, 0)),
            "InvalidOperationException" => new InvalidOperationException((string?)ValueOrNull(arguments, 0)),
            "NotSupportedException" => new NotSupportedException((string?)ValueOrNull(arguments, 0)),
            "FormatException" => new FormatException((string?)ValueOrNull(arguments, 0)),
            "OverflowException" => new OverflowException((string?)ValueOrNull(arguments, 0)),
            "NullReferenceException" => new NullReferenceException((string?)ValueOrNull(arguments, 0)),
            "Regex" => new BoundedRegex(CreateRegex(
                Convert.ToString(ValueOrNull(arguments, 0), CultureInfo.InvariantCulture)
                ?? throw new ArgumentException("A regular expression pattern is required."))),
            "DateTime" => CreateDateTime(arguments),
            "DateTimeOffset" => CreateDateTimeOffset(arguments),
            "TimeSpan" => CreateTimeSpan(arguments),
            "Guid" => arguments.Count switch
            {
                0 => Guid.Empty,
                1 => Guid.Parse(Convert.ToString(arguments[0], CultureInfo.InvariantCulture)!),
                _ => throw new ArgumentException("Guid constructors accept zero or one argument.")
            },
            _ => throw new CSharpSyntaxException($"The type '{type}' cannot be constructed.")
        };
    }

    public Array CreateArray(
        ReplTypeSyntax? elementType,
        IReadOnlyList<object?> values,
        IReadOnlyList<int> lengths)
    {
        int length = lengths.Count == 0 ? values.Count : lengths[0];
        Array result = elementType?.Name switch
        {
            "byte" => new byte[length],
            "sbyte" => new sbyte[length],
            "short" => new short[length],
            "ushort" => new ushort[length],
            "int" => new int[length],
            "uint" => new uint[length],
            "long" => new long[length],
            "ulong" => new ulong[length],
            "float" => new float[length],
            "double" => new double[length],
            "decimal" => new decimal[length],
            "bool" => new bool[length],
            "char" => new char[length],
            "string" => new string?[length],
            null or "object" => new object?[length],
            _ => new object?[length]
        };

        for (int index = 0; index < values.Count && index < length; index++)
        {
            result.SetValue(ConvertToType(values[index], elementType), index);
        }

        return result;
    }

    public object? ConvertToType(object? value, ReplTypeSyntax? type)
    {
        if (type is null || type.Name == "var")
        {
            return value;
        }

        if (type.ArrayRank > 0)
        {
            if (value is Array array)
            {
                return array;
            }

            if (value is System.Collections.IEnumerable enumerable)
            {
                return CreateArray(type with { ArrayRank = 0 }, ToObjects(enumerable), []);
            }
        }

        if (type.IsNullable && value is null)
        {
            return null;
        }

        bool values = TryConvert(value, type.Name, out object? converted);
        if (!values)
        {
            throw new InvalidCastException($"Cannot convert a value to '{FormatType(type)}'.");
        }

        return converted;
    }

    public bool MatchesType(object? value, ReplTypeSyntax type)
    {
        if (type.ArrayRank > 0)
        {
            return value is Array;
        }

        if (value is null)
        {
            return type.Name is "object" || type.IsNullable;
        }

        return type.Name switch
        {
            "var" or "object" => true,
            "string" => value is string,
            "char" => value is char,
            "bool" => value is bool,
            "byte" => value is byte,
            "sbyte" => value is sbyte,
            "short" => value is short,
            "ushort" => value is ushort,
            "int" => value is int,
            "uint" => value is uint,
            "long" => value is long,
            "ulong" => value is ulong,
            "float" => value is float,
            "double" => value is double,
            "decimal" => value is decimal,
            "List" or "IReadOnlyList" or "IEnumerable" => value is System.Collections.IEnumerable and not string,
            "StringBuilder" => value is StringBuilder,
            "Dictionary" or "IReadOnlyDictionary" => value is System.Collections.IDictionary,
            "JsonNode" or "JsonObject" or "JsonArray" or "JsonValue" => MatchesJson(value, type.Name),
            "Exception" => value is Exception,
            "ArgumentException" => value is ArgumentException,
            "ArgumentNullException" => value is ArgumentNullException,
            "InvalidOperationException" => value is InvalidOperationException,
            "FormatException" => value is FormatException,
            "OverflowException" => value is OverflowException,
            "DivideByZeroException" => value is DivideByZeroException,
            "NullReferenceException" => value is NullReferenceException,
            "IndexOutOfRangeException" => value is IndexOutOfRangeException,
            "KeyNotFoundException" => value is KeyNotFoundException,
            "IOException" => value is IOException,
            "DateTime" => value is DateTime,
            "DateTimeOffset" => value is DateTimeOffset,
            "TimeSpan" => value is TimeSpan,
            "Guid" => value is Guid,
            "Regex" => value is BoundedRegex,
            "Index" => value is Index,
            "Range" => value is Range,
            "ReplAwaitable" => value is ReplAwaitable,
            _ => false
        };
    }

    public Type GetAllowedType(ReplTypeSyntax type)
    {
        if (type.ArrayRank > 0)
        {
            return type.Name switch
            {
                "int" => typeof(int[]),
                "long" => typeof(long[]),
                "double" => typeof(double[]),
                "decimal" => typeof(decimal[]),
                "bool" => typeof(bool[]),
                "char" => typeof(char[]),
                "string" => typeof(string[]),
                "object" => typeof(object[]),
                _ => throw new CSharpSyntaxException($"The type '{FormatType(type)}' cannot be used with typeof.")
            };
        }

        return type.Name switch
        {
            "object" => typeof(object),
            "string" => typeof(string),
            "char" => typeof(char),
            "bool" => typeof(bool),
            "byte" => typeof(byte),
            "sbyte" => typeof(sbyte),
            "short" => typeof(short),
            "ushort" => typeof(ushort),
            "int" => typeof(int),
            "uint" => typeof(uint),
            "long" => typeof(long),
            "ulong" => typeof(ulong),
            "float" => typeof(float),
            "double" => typeof(double),
            "decimal" => typeof(decimal),
            "JsonNode" => typeof(JsonNode),
            "DateTime" => typeof(DateTime),
            "DateTimeOffset" => typeof(DateTimeOffset),
            "TimeSpan" => typeof(TimeSpan),
            "Guid" => typeof(Guid),
            "Exception" => typeof(Exception),
            "List" => typeof(List<object?>),
            "Dictionary" => typeof(Dictionary<object, object?>),
            "StringBuilder" => typeof(StringBuilder),
            "Regex" => typeof(Regex),
            "Index" => typeof(Index),
            "Range" => typeof(Range),
            _ => throw new CSharpSyntaxException($"The type '{FormatType(type)}' cannot be used with typeof.")
        };
    }

    public static string FormatType(ReplTypeSyntax type)
    {
        string result = type.TypeArguments.Count == 0
            ? type.Name
            : $"{type.Name}<{string.Join(", ", type.TypeArguments.Select(FormatType))}>";
        result += string.Concat(Enumerable.Repeat("[]", type.ArrayRank));
        if (type.IsNullable)
        {
            result += "?";
        }

        return result;
    }

    public static IReadOnlyList<object?> ToObjects(System.Collections.IEnumerable enumerable)
    {
        List<object?> result = [];
        if (enumerable is System.Collections.IDictionary dictionary)
        {
            System.Collections.IDictionaryEnumerator entries = dictionary.GetEnumerator();
            while (entries.MoveNext())
            {
                result.Add(entries.Entry);
            }

            return result;
        }

        foreach (object? value in enumerable)
        {
            result.Add(value);
        }

        return result;
    }

    internal bool IsAllowed(string apiName) =>
        EvaluateApiPattern(apiName);

    private async ValueTask<object?> InvokeStaticAsync(
        string type,
        string member,
        IReadOnlyList<RuntimeArgument> arguments,
        IReadOnlyList<string> typeArguments,
        CancellationToken cancellationToken)
    {
        object?[] values = ValueArguments(arguments);
        if (type == "Console")
        {
            if (member == "Write")
            {
                Console.Write(JoinConsole(values));
                return null;
            }

            if (member == "WriteLine")
            {
                Console.WriteLine(JoinConsole(values));
                return null;
            }

            return ThrowMember();
        }

        if (type == "Math")
        {
            return InvokeMath(member, arguments);
        }

        if (type == "string")
        {
            return InvokeStringStatic(member, arguments);
        }

        if (type is "int" or "long" or "double" or "decimal" or "bool" or "char")
        {
            return InvokePrimitiveStatic(type, member, arguments);
        }

        if (type == "Convert")
        {
            return InvokeConvert(member, arguments);
        }

        if (type == "JsonNode")
        {
            return member switch
            {
                "Parse" => JsonNode.Parse(
                    RequireString(arguments, 0)
                    ?? throw new ArgumentException("JSON text cannot be null.")),
                _ => ThrowMember()
            };
        }

        if (type == "Regex")
        {
            return InvokeRegexStatic(member, arguments);
        }

        if (type == "DateTime")
        {
            return InvokeDateTimeStatic(member, arguments);
        }

        if (type == "DateTimeOffset")
        {
            return InvokeDateTimeOffsetStatic(member, arguments);
        }

        if (type == "TimeSpan")
        {
            return InvokeTimeSpanStatic(member, arguments);
        }

        if (type == "Guid")
        {
            return member switch
            {
                "NewGuid" => Guid.NewGuid(),
                "Parse" => Guid.Parse(RequireString(arguments, 0)!),
                "TryParse" => TryParseGuid(arguments),
                _ => ThrowMember()
            };
        }

        if (type == "Enumerable")
        {
            return await InvokeEnumerableStaticAsync(member, arguments, cancellationToken).ConfigureAwait(false);
        }

        if (type == "File")
        {
            return InvokeFile(member, arguments);
        }

        if (type == "Directory")
        {
            return InvokeDirectory(member, arguments);
        }

        if (type == "Path")
        {
            return InvokePath(member, arguments);
        }

        return ThrowMember();
    }

    private object? InvokeMath(string member, IReadOnlyList<RuntimeArgument> arguments)
    {
        if (member is not ("Abs" or "Sqrt" or "Pow" or "Floor" or "Ceiling" or "Round"
                or "Min" or "Max" or "Sin" or "Cos" or "Tan" or "Log" or "Log10"
                or "Exp" or "Clamp" or "Sign"))
        {
            return ThrowMember();
        }

        object? first = RequireValue(arguments, 0);
        return member switch
        {
            "Abs" => MathAbs(first),
            "Sqrt" => Math.Sqrt(ToDouble(first)),
            "Pow" => Math.Pow(ToDouble(first), RequireDouble(arguments, 1)),
            "Floor" => first is decimal decimalFloor
                ? Math.Floor(decimalFloor)
                : Math.Floor(ToDouble(first)),
            "Ceiling" => first is decimal decimalCeiling
                ? Math.Ceiling(decimalCeiling)
                : Math.Ceiling(ToDouble(first)),
            "Round" => Round(first, arguments),
            "Min" => MathMin(first, RequireValue(arguments, 1)),
            "Max" => MathMax(first, RequireValue(arguments, 1)),
            "Sin" => Math.Sin(ToDouble(first)),
            "Cos" => Math.Cos(ToDouble(first)),
            "Tan" => Math.Tan(ToDouble(first)),
            "Log" => arguments.Count == 1
                ? Math.Log(ToDouble(first))
                : Math.Log(ToDouble(first), RequireDouble(arguments, 1)),
            "Log10" => Math.Log10(ToDouble(first)),
            "Exp" => Math.Exp(ToDouble(first)),
            "Clamp" => MathClamp(first, RequireValue(arguments, 1), RequireValue(arguments, 2)),
            "Sign" => MathSign(first),
            _ => ThrowMember()
        };
    }

    private object? InvokeStringStatic(string member, IReadOnlyList<RuntimeArgument> arguments) =>
        member switch
        {
            "Format" => string.Format(
                CultureInfo.InvariantCulture,
                RequireString(arguments, 0) ?? string.Empty,
                ValueArguments(arguments).Skip(1).ToArray()),
            "Join" => string.Join(
                RequireString(arguments, 0) ?? string.Empty,
                RequireEnumerable(arguments, 1)
                    .Select(static item => Convert.ToString(item, CultureInfo.InvariantCulture))),
            "IsNullOrEmpty" => string.IsNullOrEmpty(RequireString(arguments, 0)),
            "IsNullOrWhiteSpace" => string.IsNullOrWhiteSpace(RequireString(arguments, 0)),
            "Compare" => string.Compare(
                RequireString(arguments, 0),
                RequireString(arguments, 1),
                StringComparison.Ordinal),
            _ => ThrowMember()
        };

    private object? InvokeString(string value, string member, IReadOnlyList<RuntimeArgument> arguments) =>
        member switch
        {
            "Length" => value.Length,
            "Substring" => arguments.Count == 1
                ? value.Substring(RequireInt(arguments, 0))
                : value.Substring(RequireInt(arguments, 0), RequireInt(arguments, 1)),
            "Split" => SplitString(value, arguments),
            "Replace" => value.Replace(
                RequireString(arguments, 0)!,
                RequireString(arguments, 1) ?? string.Empty,
                StringComparison.Ordinal),
            "Trim" => value.Trim(),
            "TrimStart" => value.TrimStart(),
            "TrimEnd" => value.TrimEnd(),
            "ToLower" => value.ToLower(CultureInfo.InvariantCulture),
            "ToLowerInvariant" => value.ToLowerInvariant(),
            "ToUpper" => value.ToUpper(CultureInfo.InvariantCulture),
            "ToUpperInvariant" => value.ToUpperInvariant(),
            "Contains" => value.Contains(RequireString(arguments, 0)!, StringComparison.Ordinal),
            "StartsWith" => value.StartsWith(RequireString(arguments, 0)!, StringComparison.Ordinal),
            "EndsWith" => value.EndsWith(RequireString(arguments, 0)!, StringComparison.Ordinal),
            "IndexOf" => value.IndexOf(RequireString(arguments, 0)!, StringComparison.Ordinal),
            "LastIndexOf" => value.LastIndexOf(RequireString(arguments, 0)!, StringComparison.Ordinal),
            "PadLeft" => arguments.Count == 1
                ? value.PadLeft(RequireInt(arguments, 0))
                : value.PadLeft(RequireInt(arguments, 0), RequireChar(arguments, 1)),
            "PadRight" => arguments.Count == 1
                ? value.PadRight(RequireInt(arguments, 0))
                : value.PadRight(RequireInt(arguments, 0), RequireChar(arguments, 1)),
            "ToString" => value,
            _ => ThrowMember()
        };

    private static IReadOnlyList<string> SplitString(
        string value,
        IReadOnlyList<RuntimeArgument> arguments)
    {
        if (arguments.Count == 0)
        {
            return value.Split((char[]?)null);
        }

        object? separator = RequireValue(arguments, 0);
        StringSplitOptions options = arguments.Count > 1
            ? (StringSplitOptions)RequireInt(arguments, 1)
            : StringSplitOptions.None;
        return separator switch
        {
            char character => value.Split([character], options),
            string text => value.Split(text, options),
            System.Collections.IEnumerable enumerable => value.Split(
                ToObjects(enumerable)
                    .Select(Convert.ToChar)
                    .ToArray(),
                options),
            _ => throw new ArgumentException("The split separator must be a string, character, or sequence.")
        };
    }

    private object? InvokePrimitiveStatic(
        string type,
        string member,
        IReadOnlyList<RuntimeArgument> arguments)
    {
        if (type == "char")
        {
            if (member is "Parse" or "TryParse")
            {
                return TryParsePrimitive(type, member, arguments);
            }

            if (member is not ("IsDigit" or "IsLetter" or "IsLetterOrDigit" or "IsWhiteSpace"
                    or "ToLower" or "ToLowerInvariant" or "ToUpper" or "ToUpperInvariant"))
            {
                return ThrowMember();
            }

            char value = RequireChar(arguments, 0);
            return member switch
            {
                "IsDigit" => char.IsDigit(value),
                "IsLetter" => char.IsLetter(value),
                "IsLetterOrDigit" => char.IsLetterOrDigit(value),
                "IsWhiteSpace" => char.IsWhiteSpace(value),
                "ToLower" => char.ToLower(value, CultureInfo.InvariantCulture),
                "ToLowerInvariant" => char.ToLowerInvariant(value),
                "ToUpper" => char.ToUpper(value, CultureInfo.InvariantCulture),
                "ToUpperInvariant" => char.ToUpperInvariant(value),
                _ => ThrowMember()
            };
        }

        if (member is not ("Parse" or "TryParse"))
        {
            return ThrowMember();
        }

        return TryParsePrimitive(type, member, arguments);
    }

    private static object? TryParsePrimitive(
        string type,
        string member,
        IReadOnlyList<RuntimeArgument> arguments)
    {
        string text = RequireString(arguments, 0) ?? string.Empty;
        if (member == "TryParse")
        {
            bool success = TryPrimitiveParse(type, text, out object? result);
            if (arguments.Count > 1 && arguments[1].OutWriter is not null)
            {
                arguments[1].OutWriter!(result);
            }

            return success;
        }

        if (member != "Parse")
        {
            return ThrowMember();
        }

        if (!TryPrimitiveParse(type, text, out object? parsed))
        {
            throw new FormatException($"The text '{text}' is not a valid {type}.");
        }

        return parsed;
    }

    private static object? InvokeConvert(
        string member,
        IReadOnlyList<RuntimeArgument> arguments)
    {
        object? value = RequireValue(arguments, 0);
        return member switch
        {
            "ToInt32" => ToInt32(value),
            "ToInt64" => ToInt64(value),
            "ToDouble" => ToDouble(value),
            "ToDecimal" => ToDecimal(value),
            "ToBoolean" => ToBoolean(value),
            "ToString" => ReplText.Of(value),
            _ => ThrowMember()
        };
    }

    private static object? InvokeStringBuilder(
        StringBuilder builder,
        string member,
        IReadOnlyList<RuntimeArgument> arguments) =>
        member switch
        {
            "Append" => builder.Append(ReplText.Of(RequireValue(arguments, 0))),
            "AppendLine" => arguments.Count == 0
                ? builder.AppendLine()
                : builder.AppendLine(ReplText.Of(RequireValue(arguments, 0))),
            "ToString" => builder.ToString(),
            "Clear" => builder.Clear(),
            _ => ThrowMember()
        };

    private object? InvokeList(
        System.Collections.IList list,
        string member,
        IReadOnlyList<RuntimeArgument> arguments) =>
        member switch
        {
            "Add" => AddList(list, RequireValue(arguments, 0)),
            "AddRange" => AddRange(list, RequireValue(arguments, 0)),
            "Remove" => RemoveList(list, RequireValue(arguments, 0)),
            "RemoveAt" => RemoveAt(list, RequireInt(arguments, 0)),
            "Insert" => Insert(list, RequireInt(arguments, 0), RequireValue(arguments, 1)),
            "Clear" => ClearList(list),
            "Reverse" => ReverseList(list),
            "Sort" => SortList(list),
            "Contains" => list.Contains(RequireValue(arguments, 0)),
            "IndexOf" => list.IndexOf(RequireValue(arguments, 0)),
            _ => ThrowMember()
        };

    private object? InvokeDictionary(
        System.Collections.IDictionary dictionary,
        string member,
        IReadOnlyList<RuntimeArgument> arguments) =>
        member switch
        {
            "ContainsKey" => dictionary.Contains(RequireNonNull(RequireValue(arguments, 0), "key")),
            "TryGetValue" => TryGetDictionary(dictionary, arguments),
            "Add" => AddDictionary(dictionary, RequireValue(arguments, 0), RequireValue(arguments, 1)),
            "Remove" => RemoveDictionary(dictionary, RequireValue(arguments, 0)),
            "Clear" => ClearDictionary(dictionary),
            "Contains" => dictionary.Contains(RequireNonNull(RequireValue(arguments, 0), "key")),
            _ => ThrowMember()
        };

    private object? InvokeJson(
        JsonNode node,
        string member,
        IReadOnlyList<RuntimeArgument> arguments,
        IReadOnlyList<string> typeArguments) =>
        member switch
        {
            "ToJsonString" => node.ToJsonString(),
            "AsObject" => node.AsObject(),
            "AsArray" => node.AsArray(),
            "DeepClone" => node.DeepClone(),
            "GetValue" => GetJsonValue(node, typeArguments),
            _ => ThrowMember()
        };

    private object? InvokeRegex(BoundedRegex regex, string member, IReadOnlyList<RuntimeArgument> arguments) =>
        InvokeRegex(regex.Regex, member, arguments);

    private object? InvokeRegex(Regex regex, string member, IReadOnlyList<RuntimeArgument> arguments) =>
        member switch
        {
            "IsMatch" => regex.IsMatch(RequireString(arguments, 0)!),
            "Match" => regex.Match(RequireString(arguments, 0)!),
            "Matches" => ToList(regex.Matches(RequireString(arguments, 0)!)),
            "Replace" => arguments.Count == 2
                ? regex.Replace(RequireString(arguments, 0)!, RequireString(arguments, 1) ?? string.Empty)
                : regex.Replace(
                    RequireString(arguments, 0)!,
                    RequireString(arguments, 1) ?? string.Empty,
                    RequireInt(arguments, 2)),
            "Split" => regex.Split(RequireString(arguments, 0)!),
            _ => ThrowMember()
        };

    private object? InvokeRegexStatic(string member, IReadOnlyList<RuntimeArgument> arguments)
    {
        string input = RequireString(arguments, 0)!;
        string pattern = RequireString(arguments, 1)!;
        Regex regex = CreateRegex(pattern);
        return member switch
        {
            "IsMatch" => regex.IsMatch(input),
            "Match" => regex.Match(input),
            "Matches" => ToList(regex.Matches(input)),
            "Replace" => arguments.Count >= 3
                ? regex.Replace(input, RequireString(arguments, 2) ?? string.Empty)
                : ThrowMember(),
            "Split" => ToList(regex.Split(input)),
            _ => ThrowMember()
        };
    }

    private static Regex CreateRegex(string pattern) =>
        new(
            pattern ?? throw new ArgumentNullException(nameof(pattern)),
            RegexOptions.CultureInvariant,
            TimeSpan.FromSeconds(BoundedRegex.TimeoutSeconds));

    private async ValueTask<object?> InvokeEnumerableAsync(
        System.Collections.IEnumerable source,
        string member,
        IReadOnlyList<RuntimeArgument> arguments,
        CancellationToken cancellationToken)
    {
        List<object?> values = ToObjects(source).ToList();
        switch (member)
        {
            case "Where":
                return await FilterAsync(values, RequireFunction(arguments, 0), cancellationToken).ConfigureAwait(false);
            case "Select":
                return await SelectAsync(values, RequireFunction(arguments, 0), cancellationToken).ConfigureAwait(false);
            case "SelectMany":
                return await SelectManyAsync(values, RequireFunction(arguments, 0), cancellationToken).ConfigureAwait(false);
            case "Any":
                if (arguments.Count == 0)
                {
                    return values.Count > 0;
                }

                ScriptFunction any = RequireFunction(arguments, 0);
                foreach (object? value in values)
                {
                    if (ToBoolean(await any.InvokeAsync([value], cancellationToken).ConfigureAwait(false)))
                    {
                        return true;
                    }
                }

                return false;
            case "All":
                ScriptFunction all = RequireFunction(arguments, 0);
                foreach (object? value in values)
                {
                    if (!ToBoolean(await all.InvokeAsync([value], cancellationToken).ConfigureAwait(false)))
                    {
                        return false;
                    }
                }

                return true;
            case "First":
                return await SelectMatching(
                        values,
                        arguments,
                        cancellationToken,
                        allowEmpty: false,
                        first: true)
                    .ConfigureAwait(false);
            case "FirstOrDefault":
                return await SelectMatching(values, arguments, cancellationToken, allowEmpty: true, first: true).ConfigureAwait(false);
            case "Last":
                return await SelectMatching(values, arguments, cancellationToken, allowEmpty: false, first: false).ConfigureAwait(false);
            case "LastOrDefault":
                return await SelectMatching(values, arguments, cancellationToken, allowEmpty: true, first: false).ConfigureAwait(false);
            case "Single":
                return await SingleAsync(values, arguments, cancellationToken, allowEmpty: false).ConfigureAwait(false);
            case "SingleOrDefault":
                return await SingleAsync(values, arguments, cancellationToken, allowEmpty: true).ConfigureAwait(false);
            case "OrderBy":
                return await OrderAsync(values, RequireFunction(arguments, 0), descending: false, cancellationToken).ConfigureAwait(false);
            case "OrderByDescending":
                return await OrderAsync(values, RequireFunction(arguments, 0), descending: true, cancellationToken).ConfigureAwait(false);
            case "ThenBy":
                return await ThenByAsync(
                        source as OrderedRuntimeSequence
                            ?? throw new ArgumentException("ThenBy requires an ordered sequence."),
                        RequireFunction(arguments, 0),
                        descending: false,
                        cancellationToken)
                    .ConfigureAwait(false);
            case "ThenByDescending":
                return await ThenByAsync(
                        source as OrderedRuntimeSequence
                            ?? throw new ArgumentException("ThenByDescending requires an ordered sequence."),
                        RequireFunction(arguments, 0),
                        descending: true,
                        cancellationToken)
                    .ConfigureAwait(false);
            case "GroupBy":
                return await GroupByAsync(
                        values,
                        RequireFunction(arguments, 0),
                        cancellationToken)
                    .ConfigureAwait(false);
            case "Distinct":
                return values.Distinct().ToList();
            case "Take":
                return values.Take(RequireInt(arguments, 0)).ToList();
            case "Skip":
                return values.Skip(RequireInt(arguments, 0)).ToList();
            case "Reverse":
                return values.AsEnumerable().Reverse().ToList();
            case "Concat":
                return values.Concat(
                    RequireEnumerable(arguments, 0)).ToList();
            case "Zip":
                return await ZipAsync(values, arguments, cancellationToken).ConfigureAwait(false);
            case "Count":
                return arguments.Count == 0
                    ? values.Count
                    : await CountAsync(values, RequireFunction(arguments, 0), cancellationToken).ConfigureAwait(false);
            case "Sum":
                return Sum(
                    arguments.Count == 0
                        ? values
                        : await SelectAsync(
                            values,
                            RequireFunction(arguments, 0),
                            cancellationToken).ConfigureAwait(false),
                    []);
            case "Average":
                return Average(
                    arguments.Count == 0
                        ? values
                        : await SelectAsync(
                            values,
                            RequireFunction(arguments, 0),
                            cancellationToken).ConfigureAwait(false));
            case "Min":
                return arguments.Count == 0
                    ? values.Min()
                    : (await SelectAsync(
                        values,
                        RequireFunction(arguments, 0),
                        cancellationToken).ConfigureAwait(false)).Min();
            case "Max":
                return arguments.Count == 0
                    ? values.Max()
                    : (await SelectAsync(
                        values,
                        RequireFunction(arguments, 0),
                        cancellationToken).ConfigureAwait(false)).Max();
            case "Aggregate":
                return await AggregateAsync(values, arguments, cancellationToken).ConfigureAwait(false);
            case "Contains":
                return values.Contains(RequireValue(arguments, 0));
            case "ToList":
                return values;
            case "ToArray":
                return values.ToArray();
            case "ToDictionary":
                return await ToDictionaryAsync(values, arguments, cancellationToken).ConfigureAwait(false);
            default:
                return ThrowMember();
        }
    }

    private async ValueTask<object?> InvokeEnumerableStaticAsync(
        string member,
        IReadOnlyList<RuntimeArgument> arguments,
        CancellationToken cancellationToken)
    {
        if (member == "Range")
        {
            int start = RequireInt(arguments, 0);
            int count = RequireInt(arguments, 1);
            return System.Linq.Enumerable.Range(start, count).Cast<object?>().ToList();
        }

        if (member == "Repeat")
        {
            object? value = RequireValue(arguments, 0);
            int count = RequireInt(arguments, 1);
            return System.Linq.Enumerable.Repeat(value, count).ToList();
        }

        if (arguments.Count == 0)
        {
            return ThrowMember();
        }

        return await InvokeEnumerableAsync(
            RequireEnumerableInstance(arguments, 0),
            member,
            arguments.Skip(1).ToArray(),
            cancellationToken).ConfigureAwait(false);
    }

    private static async ValueTask<List<object?>> FilterAsync(
        List<object?> values,
        ScriptFunction function,
        CancellationToken token)
    {
        List<object?> result = [];
        foreach (object? value in values)
        {
            if (ToBoolean(await function.InvokeAsync([value], token).ConfigureAwait(false)))
            {
                result.Add(value);
            }
        }

        return result;
    }

    private static async ValueTask<List<object?>> SelectAsync(
        List<object?> values,
        ScriptFunction function,
        CancellationToken token)
    {
        List<object?> result = new(values.Count);
        foreach (object? value in values)
        {
            result.Add(await function.InvokeAsync([value], token).ConfigureAwait(false));
        }

        return result;
    }

    private static async ValueTask<List<object?>> SelectManyAsync(
        List<object?> values,
        ScriptFunction function,
        CancellationToken token)
    {
        List<object?> result = [];
        foreach (object? value in values)
        {
            object? selected = await function.InvokeAsync([value], token).ConfigureAwait(false);
            if (selected is System.Collections.IEnumerable enumerable && selected is not string)
            {
                result.AddRange(ToObjects(enumerable));
            }
        }

        return result;
    }

    private static async Task<object?> SelectMatching(
        List<object?> values,
        IReadOnlyList<RuntimeArgument> arguments,
        CancellationToken token,
        bool allowEmpty,
        bool first)
    {
        ScriptFunction? predicate = arguments.Count > 0 ? RequireFunction(arguments, 0) : null;
        IEnumerable<object?> source = first ? values : values.AsEnumerable().Reverse();
        foreach (object? item in source)
        {
            if (predicate is null ||
                ToBoolean(await predicate.InvokeAsync([item], token).ConfigureAwait(false)))
            {
                return item;
            }
        }

        if (allowEmpty)
        {
            return null;
        }

        throw new InvalidOperationException("The sequence contains no matching element.");
    }

    private static async ValueTask<object?> SingleAsync(
        List<object?> values,
        IReadOnlyList<RuntimeArgument> arguments,
        CancellationToken token,
        bool allowEmpty)
    {
        List<object?> matching = arguments.Count == 0
            ? values
            : await FilterAsync(values, RequireFunction(arguments, 0), token).ConfigureAwait(false);
        return matching.Count switch
        {
            0 when allowEmpty => null,
            1 => matching[0],
            0 => throw new InvalidOperationException("The sequence contains no matching element."),
            _ => throw new InvalidOperationException("The sequence contains more than one matching element.")
        };
    }

    private static async ValueTask<OrderedRuntimeSequence> OrderAsync(
        List<object?> values,
        ScriptFunction function,
        bool descending,
        CancellationToken token)
    {
        List<OrderedRuntimeItem> keyed = new(values.Count);
        for (int index = 0; index < values.Count; index++)
        {
            keyed.Add(new OrderedRuntimeItem(
                values[index],
                [await function.InvokeAsync([values[index]], token).ConfigureAwait(false)],
                index));
        }

        bool[] descendingKeys = [descending];
        keyed.Sort(new OrderedRuntimeItemComparer(descendingKeys));
        return new OrderedRuntimeSequence(keyed, descendingKeys);
    }

    private static async ValueTask<OrderedRuntimeSequence> ThenByAsync(
        OrderedRuntimeSequence source,
        ScriptFunction function,
        bool descending,
        CancellationToken token)
    {
        List<OrderedRuntimeItem> keyed = new(source.Items.Count);
        foreach (OrderedRuntimeItem item in source.Items)
        {
            List<object?> keys = [.. item.Keys,
                await function.InvokeAsync([item.Value], token).ConfigureAwait(false)];
            keyed.Add(new OrderedRuntimeItem(item.Value, keys, item.Index));
        }

        bool[] descendingKeys = [.. source.Descending, descending];
        keyed.Sort(new OrderedRuntimeItemComparer(descendingKeys));
        return new OrderedRuntimeSequence(keyed, descendingKeys);
    }

    private static async ValueTask<List<object?>> GroupByAsync(
        List<object?> values,
        ScriptFunction function,
        CancellationToken token)
    {
        List<RuntimeGrouping> groups = [];
        foreach (object? value in values)
        {
            object? key = await function.InvokeAsync([value], token).ConfigureAwait(false);
            RuntimeGrouping? group = groups.FirstOrDefault(
                candidate => Equals(candidate.Key, key));
            if (group is null)
            {
                group = new RuntimeGrouping(key);
                groups.Add(group);
            }

            group.Values.Add(value);
        }

        return groups.Cast<object?>().ToList();
    }

    private static async ValueTask<Dictionary<object, object?>> ToDictionaryAsync(
        List<object?> values,
        IReadOnlyList<RuntimeArgument> arguments,
        CancellationToken token)
    {
        ScriptFunction keyFunction = RequireFunction(arguments, 0);
        ScriptFunction? valueFunction = arguments.Count > 1 ? RequireFunction(arguments, 1) : null;
        Dictionary<object, object?> result = [];
        foreach (object? value in values)
        {
            object? key = await keyFunction.InvokeAsync([value], token).ConfigureAwait(false)
                ?? throw new ArgumentNullException("key");
            object? dictionaryValue = valueFunction is null
                ? value
                : await valueFunction.InvokeAsync([value], token).ConfigureAwait(false);
            result.Add(key, dictionaryValue);
        }

        return result;
    }

    private static async ValueTask<object?> AggregateAsync(
        List<object?> values,
        IReadOnlyList<RuntimeArgument> arguments,
        CancellationToken token)
    {
        ScriptFunction function;
        object? accumulator;
        int index;
        if (arguments.Count == 1)
        {
            if (values.Count == 0)
            {
                throw new InvalidOperationException("The sequence is empty.");
            }

            accumulator = values[0];
            index = 1;
            function = RequireFunction(arguments, 0);
        }
        else
        {
            accumulator = RequireValue(arguments, 0);
            index = 0;
            function = RequireFunction(arguments, 1);
        }

        for (; index < values.Count; index++)
        {
            accumulator = await function.InvokeAsync([accumulator, values[index]], token).ConfigureAwait(false);
        }

        return accumulator;
    }

    private static async ValueTask<object?> ZipAsync(
        List<object?> values,
        IReadOnlyList<RuntimeArgument> arguments,
        CancellationToken token)
    {
        List<object?> other = RequireEnumerable(arguments, 0).ToList();
        ScriptFunction? selector = arguments.Count > 1 ? RequireFunction(arguments, 1) : null;
        List<object?> result = new(Math.Min(values.Count, other.Count));
        for (int index = 0; index < values.Count && index < other.Count; index++)
        {
            result.Add(selector is null
                ? RuntimeTuple.Create([values[index], other[index]])
                : await selector.InvokeAsync([values[index], other[index]], token).ConfigureAwait(false));
        }

        return result;
    }

    private static async Task<int> CountAsync(
        List<object?> values,
        ScriptFunction predicate,
        CancellationToken token)
    {
        int count = 0;
        foreach (object? value in values)
        {
            if (ToBoolean(await predicate.InvokeAsync([value], token).ConfigureAwait(false)))
            {
                count++;
            }
        }

        return count;
    }

    private static object? Sum(
        List<object?> values,
        IReadOnlyList<RuntimeArgument> arguments)
    {
        if (values.Count == 0)
        {
            return 0;
        }

        object? total = 0;
        foreach (object? value in values)
        {
            total = Numeric.Add(total, value);
        }

        return total;
    }

    private static object Average(List<object?> values)
    {
        if (values.Count == 0)
        {
            throw new InvalidOperationException("The sequence contains no elements.");
        }

        return ToDouble(Sum(values, [])) / values.Count;
    }

    private object? InvokeDateTime(
        DateTime value,
        string member,
        IReadOnlyList<RuntimeArgument> arguments) =>
        member switch
        {
            "Year" => value.Year,
            "Month" => value.Month,
            "Day" => value.Day,
            "Hour" => value.Hour,
            "Minute" => value.Minute,
            "Second" => value.Second,
            "Millisecond" => value.Millisecond,
            "Date" => value.Date,
            "DayOfWeek" => value.DayOfWeek,
            "DayOfYear" => value.DayOfYear,
            "Kind" => value.Kind,
            "Ticks" => value.Ticks,
            "ToUniversalTime" => value.ToUniversalTime(),
            "ToLocalTime" => value.ToLocalTime(),
            "Add" => value.Add(RequireTimeSpan(arguments, 0)),
            "AddYears" => value.AddYears(RequireInt(arguments, 0)),
            "AddMonths" => value.AddMonths(RequireInt(arguments, 0)),
            "AddDays" => value.AddDays(RequireDouble(arguments, 0)),
            "AddHours" => value.AddHours(RequireDouble(arguments, 0)),
            "AddMinutes" => value.AddMinutes(RequireDouble(arguments, 0)),
            "AddSeconds" => value.AddSeconds(RequireDouble(arguments, 0)),
            "AddMilliseconds" => value.AddMilliseconds(RequireDouble(arguments, 0)),
            "AddTicks" => value.AddTicks(Convert.ToInt64(RequireValue(arguments, 0), CultureInfo.InvariantCulture)),
            "ToString" => FormatDateTime(value, arguments),
            _ => ThrowMember()
        };

    private object? InvokeDateTimeOffset(
        DateTimeOffset value,
        string member,
        IReadOnlyList<RuntimeArgument> arguments) =>
        member switch
        {
            "Year" => value.Year,
            "Month" => value.Month,
            "Day" => value.Day,
            "Hour" => value.Hour,
            "Minute" => value.Minute,
            "Second" => value.Second,
            "Millisecond" => value.Millisecond,
            "Date" => value.Date,
            "DateTime" => value.DateTime,
            "UtcDateTime" => value.UtcDateTime,
            "Offset" => value.Offset,
            "Ticks" => value.Ticks,
            "Add" => value.Add(RequireTimeSpan(arguments, 0)),
            "AddYears" => value.AddYears(RequireInt(arguments, 0)),
            "AddMonths" => value.AddMonths(RequireInt(arguments, 0)),
            "AddDays" => value.AddDays(RequireDouble(arguments, 0)),
            "AddHours" => value.AddHours(RequireDouble(arguments, 0)),
            "AddMinutes" => value.AddMinutes(RequireDouble(arguments, 0)),
            "AddSeconds" => value.AddSeconds(RequireDouble(arguments, 0)),
            "ToUniversalTime" => value.ToUniversalTime(),
            "ToLocalTime" => value.ToLocalTime(),
            "ToString" => FormatDateTimeOffset(value, arguments),
            _ => ThrowMember()
        };

    private object? InvokeTimeSpan(
        TimeSpan value,
        string member,
        IReadOnlyList<RuntimeArgument> arguments) =>
        member switch
        {
            "Days" => value.Days,
            "Hours" => value.Hours,
            "Minutes" => value.Minutes,
            "Seconds" => value.Seconds,
            "Milliseconds" => value.Milliseconds,
            "Ticks" => value.Ticks,
            "TotalDays" => value.TotalDays,
            "TotalHours" => value.TotalHours,
            "TotalMinutes" => value.TotalMinutes,
            "TotalSeconds" => value.TotalSeconds,
            "TotalMilliseconds" => value.TotalMilliseconds,
            "Negate" => value.Negate(),
            "Duration" => value.Duration(),
            "Add" => value.Add(RequireTimeSpan(arguments, 0)),
            "Subtract" => value.Subtract(RequireTimeSpan(arguments, 0)),
            "ToString" => Format(arguments, 0) is { } format ? value.ToString(format) : value.ToString(),
            _ => ThrowMember()
        };

    private object? InvokeDateTimeStatic(string member, IReadOnlyList<RuntimeArgument> arguments) =>
        member switch
        {
            "Parse" => DateTime.Parse(
                RequireString(arguments, 0)!,
                CultureInfo.InvariantCulture,
                DateTimeStyles.RoundtripKind),
            "TryParse" => TryParseDateTime(arguments),
            "DaysInMonth" => DateTime.DaysInMonth(RequireInt(arguments, 0), RequireInt(arguments, 1)),
            "IsLeapYear" => DateTime.IsLeapYear(RequireInt(arguments, 0)),
            "Compare" => DateTime.Compare(
                RequireDateTime(arguments, 0),
                RequireDateTime(arguments, 1)),
            "SpecifyKind" => DateTime.SpecifyKind(
                RequireDateTime(arguments, 0),
                (DateTimeKind)RequireInt(arguments, 1)),
            _ => ThrowMember()
        };

    private object? InvokeDateTimeOffsetStatic(string member, IReadOnlyList<RuntimeArgument> arguments) =>
        member switch
        {
            "Parse" => DateTimeOffset.Parse(
                RequireString(arguments, 0)!,
                CultureInfo.InvariantCulture,
                DateTimeStyles.RoundtripKind),
            "TryParse" => TryParseDateTimeOffset(arguments),
            "Compare" => DateTimeOffset.Compare(
                RequireDateTimeOffset(arguments, 0),
                RequireDateTimeOffset(arguments, 1)),
            "FromUnixTimeSeconds" => DateTimeOffset.FromUnixTimeSeconds(
                Convert.ToInt64(RequireValue(arguments, 0), CultureInfo.InvariantCulture)),
            "FromUnixTimeMilliseconds" => DateTimeOffset.FromUnixTimeMilliseconds(
                Convert.ToInt64(RequireValue(arguments, 0), CultureInfo.InvariantCulture)),
            _ => ThrowMember()
        };

    private object? InvokeTimeSpanStatic(string member, IReadOnlyList<RuntimeArgument> arguments) =>
        member switch
        {
            "Parse" => TimeSpan.Parse(RequireString(arguments, 0)!, CultureInfo.InvariantCulture),
            "TryParse" => TryParseTimeSpan(arguments),
            "FromDays" => TimeSpan.FromDays(RequireDouble(arguments, 0)),
            "FromHours" => TimeSpan.FromHours(RequireDouble(arguments, 0)),
            "FromMinutes" => TimeSpan.FromMinutes(RequireDouble(arguments, 0)),
            "FromSeconds" => TimeSpan.FromSeconds(RequireDouble(arguments, 0)),
            "FromMilliseconds" => TimeSpan.FromMilliseconds(RequireDouble(arguments, 0)),
            "FromTicks" => TimeSpan.FromTicks(
                Convert.ToInt64(RequireValue(arguments, 0), CultureInfo.InvariantCulture)),
            "Compare" => TimeSpan.Compare(
                RequireTimeSpan(arguments, 0),
                RequireTimeSpan(arguments, 1)),
            _ => ThrowMember()
        };

    private object? InvokeFile(string member, IReadOnlyList<RuntimeArgument> arguments) =>
        member switch
        {
            "ReadAllText" => _fileSystem.ReadAllText(RequireString(arguments, 0)!),
            "ReadAllLines" => _fileSystem.ReadAllLines(RequireString(arguments, 0)!),
            "ReadAllBytes" => _fileSystem.ReadAllBytes(RequireString(arguments, 0)!),
            "WriteAllText" => WriteAllTextFile(arguments),
            "WriteAllLines" => WriteAllLinesFile(arguments),
            "WriteAllBytes" => WriteAllBytesFile(arguments),
            "AppendAllText" => AppendAllTextFile(arguments),
            "Exists" => _fileSystem.FileExists(RequireString(arguments, 0)!),
            "Delete" => DeleteFile(RequireString(arguments, 0)!),
            "Copy" => CopyFile(arguments),
            "Move" => MoveFile(arguments),
            _ => ThrowMember()
        };

    private object? InvokeDirectory(string member, IReadOnlyList<RuntimeArgument> arguments) =>
        member switch
        {
            "Exists" => _fileSystem.DirectoryExists(RequireString(arguments, 0)!),
            "CreateDirectory" => _fileSystem.CreateDirectory(RequireString(arguments, 0)!),
            "Delete" => DeleteDirectory(arguments),
            "GetFiles" or "EnumerateFiles" => _fileSystem.EnumerateFiles(
                RequireString(arguments, 0)!,
                arguments.Count > 1 ? RequireString(arguments, 1) ?? "*" : "*",
                SearchOptionFrom(arguments, 2)),
            "GetDirectories" or "EnumerateDirectories" => _fileSystem.EnumerateDirectories(
                RequireString(arguments, 0)!,
                arguments.Count > 1 ? RequireString(arguments, 1) ?? "*" : "*",
                SearchOptionFrom(arguments, 2)),
            "GetFileSystemEntries" or "EnumerateFileSystemEntries" => _fileSystem.EnumerateFileSystemEntries(
                RequireString(arguments, 0)!,
                arguments.Count > 1 ? RequireString(arguments, 1) ?? "*" : "*",
                SearchOptionFrom(arguments, 2)),
            _ => ThrowMember()
        };

    private static object? InvokePath(string member, IReadOnlyList<RuntimeArgument> arguments) =>
        member switch
        {
            "Combine" => Path.Combine(ValueArguments(arguments).Select(static value =>
                Convert.ToString(value, CultureInfo.InvariantCulture) ?? string.Empty).ToArray()),
            "GetFullPath" => Path.GetFullPath(RequireString(arguments, 0)!),
            "GetFileName" => Path.GetFileName(RequireString(arguments, 0)),
            "GetFileNameWithoutExtension" => Path.GetFileNameWithoutExtension(
                RequireString(arguments, 0)),
            "GetExtension" => Path.GetExtension(RequireString(arguments, 0)),
            "GetDirectoryName" => Path.GetDirectoryName(RequireString(arguments, 0)),
            "ChangeExtension" => Path.ChangeExtension(
                RequireString(arguments, 0),
                RequireString(arguments, 1)),
            "HasExtension" => Path.HasExtension(RequireString(arguments, 0)),
            "GetRelativePath" => Path.GetRelativePath(
                RequireString(arguments, 0)!,
                RequireString(arguments, 1)!),
            _ => ThrowMember()
        };

    private static object? GetStringMember(string value, string name) =>
        name switch
        {
            "Length" => value.Length,
            _ => ThrowMember()
        };

    private static object? GetArrayMember(Array value, string name) =>
        name switch
        {
            "Length" => value.Length,
            "LongLength" => value.LongLength,
            "Rank" => value.Rank,
            _ => ThrowMember()
        };

    private static object? GetListMember(System.Collections.IList value, string name) =>
        name switch
        {
            "Count" => value.Count,
            _ => ThrowMember()
        };

    private static object? GetDictionaryMember(System.Collections.IDictionary value, string name) =>
        name switch
        {
            "Count" => value.Count,
            "Keys" => ToObjects(value.Keys),
            "Values" => ToObjects(value.Values),
            _ => ThrowMember()
        };

    private static object? GetJsonMember(JsonNode node, string name) => name switch
    {
        _ => ThrowMember()
    };

    private static object? GetDateTimeMember(DateTime value, string name) =>
        name switch
        {
            "Year" => value.Year,
            "Month" => value.Month,
            "Day" => value.Day,
            "Hour" => value.Hour,
            "Minute" => value.Minute,
            "Second" => value.Second,
            "Millisecond" => value.Millisecond,
            "Date" => value.Date,
            "DayOfWeek" => value.DayOfWeek,
            "DayOfYear" => value.DayOfYear,
            "Kind" => value.Kind,
            "Ticks" => value.Ticks,
            _ => ThrowMember()
        };

    private static object? GetDateTimeOffsetMember(DateTimeOffset value, string name) =>
        name switch
        {
            "Year" => value.Year,
            "Month" => value.Month,
            "Day" => value.Day,
            "Hour" => value.Hour,
            "Minute" => value.Minute,
            "Second" => value.Second,
            "Millisecond" => value.Millisecond,
            "Date" => value.Date,
            "DateTime" => value.DateTime,
            "UtcDateTime" => value.UtcDateTime,
            "Offset" => value.Offset,
            "Ticks" => value.Ticks,
            _ => ThrowMember()
        };

    private static object? GetTimeSpanMember(TimeSpan value, string name) =>
        name switch
        {
            "Days" => value.Days,
            "Hours" => value.Hours,
            "Minutes" => value.Minutes,
            "Seconds" => value.Seconds,
            "Milliseconds" => value.Milliseconds,
            "Ticks" => value.Ticks,
            "TotalDays" => value.TotalDays,
            "TotalHours" => value.TotalHours,
            "TotalMinutes" => value.TotalMinutes,
            "TotalSeconds" => value.TotalSeconds,
            "TotalMilliseconds" => value.TotalMilliseconds,
            _ => ThrowMember()
        };

    private static object? GetGuidMember(object value, string name) => name switch
    {
        _ => ThrowMember()
    };

    private static object? GetMatchMember(Match value, string name) => name switch
    {
        "Success" => value.Success,
        "Value" => value.Value,
        "Index" => value.Index,
        "Length" => value.Length,
        "Groups" => ToList(value.Groups),
        "Name" => value.Name,
        _ => ThrowMember()
    };

    private static object? GetGroupMember(Group value, string name) => name switch
    {
        "Success" => value.Success,
        "Value" => value.Value,
        "Index" => value.Index,
        "Length" => value.Length,
        "Captures" => ToList(value.Captures),
        "Name" => value.Name,
        _ => ThrowMember()
    };

    private static object? GetJsonValue(JsonNode node, IReadOnlyList<string> typeArguments)
    {
        if (typeArguments.Count != 1)
        {
            throw new ArgumentException("JsonNode.GetValue requires one type argument.");
        }

        return typeArguments[0] switch
        {
            "int" => node.GetValue<int>(),
            "long" => node.GetValue<long>(),
            "double" => node.GetValue<double>(),
            "decimal" => node.GetValue<decimal>(),
            "bool" => node.GetValue<bool>(),
            "string" => node.GetValue<string>(),
            "char" => node.GetValue<char>(),
            "DateTime" => node.GetValue<DateTime>(),
            "DateTimeOffset" => node.GetValue<DateTimeOffset>(),
            "Guid" => node.GetValue<Guid>(),
            _ => throw new ArgumentException($"JsonNode.GetValue<{typeArguments[0]}> is not allowed.")
        };
    }

    private static DateTime CreateDateTime(IReadOnlyList<object?> arguments) =>
        arguments.Count switch
        {
            0 => default,
            1 => new DateTime(Convert.ToInt64(arguments[0], CultureInfo.InvariantCulture)),
            3 => new DateTime(
                Convert.ToInt32(arguments[0], CultureInfo.InvariantCulture),
                Convert.ToInt32(arguments[1], CultureInfo.InvariantCulture),
                Convert.ToInt32(arguments[2], CultureInfo.InvariantCulture)),
            6 => new DateTime(
                Convert.ToInt32(arguments[0], CultureInfo.InvariantCulture),
                Convert.ToInt32(arguments[1], CultureInfo.InvariantCulture),
                Convert.ToInt32(arguments[2], CultureInfo.InvariantCulture),
                Convert.ToInt32(arguments[3], CultureInfo.InvariantCulture),
                Convert.ToInt32(arguments[4], CultureInfo.InvariantCulture),
                Convert.ToInt32(arguments[5], CultureInfo.InvariantCulture)),
            7 => new DateTime(
                Convert.ToInt32(arguments[0], CultureInfo.InvariantCulture),
                Convert.ToInt32(arguments[1], CultureInfo.InvariantCulture),
                Convert.ToInt32(arguments[2], CultureInfo.InvariantCulture),
                Convert.ToInt32(arguments[3], CultureInfo.InvariantCulture),
                Convert.ToInt32(arguments[4], CultureInfo.InvariantCulture),
                Convert.ToInt32(arguments[5], CultureInfo.InvariantCulture),
                Convert.ToInt32(arguments[6], CultureInfo.InvariantCulture)),
            _ => throw new ArgumentException("The DateTime constructor arguments are not supported.")
        };

    private static DateTimeOffset CreateDateTimeOffset(IReadOnlyList<object?> arguments) =>
        arguments.Count switch
        {
            1 => new DateTimeOffset(
                arguments[0] as DateTime? ?? throw new ArgumentException("A DateTime value is required.")),
            2 => new DateTimeOffset(
                arguments[0] as DateTime? ?? throw new ArgumentException("A DateTime value is required."),
                arguments[1] as TimeSpan? ?? throw new ArgumentException("A TimeSpan value is required.")),
            7 => new DateTimeOffset(
                Convert.ToInt32(arguments[0], CultureInfo.InvariantCulture),
                Convert.ToInt32(arguments[1], CultureInfo.InvariantCulture),
                Convert.ToInt32(arguments[2], CultureInfo.InvariantCulture),
                Convert.ToInt32(arguments[3], CultureInfo.InvariantCulture),
                Convert.ToInt32(arguments[4], CultureInfo.InvariantCulture),
                Convert.ToInt32(arguments[5], CultureInfo.InvariantCulture),
                arguments[6] as TimeSpan? ?? throw new ArgumentException("A TimeSpan value is required.")),
            _ => throw new ArgumentException("The DateTimeOffset constructor arguments are not supported.")
        };

    private static TimeSpan CreateTimeSpan(IReadOnlyList<object?> arguments) =>
        arguments.Count switch
        {
            1 => new TimeSpan(Convert.ToInt64(arguments[0], CultureInfo.InvariantCulture)),
            3 => new TimeSpan(
                Convert.ToInt32(arguments[0], CultureInfo.InvariantCulture),
                Convert.ToInt32(arguments[1], CultureInfo.InvariantCulture),
                Convert.ToInt32(arguments[2], CultureInfo.InvariantCulture)),
            4 => new TimeSpan(
                Convert.ToInt32(arguments[0], CultureInfo.InvariantCulture),
                Convert.ToInt32(arguments[1], CultureInfo.InvariantCulture),
                Convert.ToInt32(arguments[2], CultureInfo.InvariantCulture),
                Convert.ToInt32(arguments[3], CultureInfo.InvariantCulture)),
            5 => new TimeSpan(
                Convert.ToInt32(arguments[0], CultureInfo.InvariantCulture),
                Convert.ToInt32(arguments[1], CultureInfo.InvariantCulture),
                Convert.ToInt32(arguments[2], CultureInfo.InvariantCulture),
                Convert.ToInt32(arguments[3], CultureInfo.InvariantCulture),
                Convert.ToInt32(arguments[4], CultureInfo.InvariantCulture)),
            _ => throw new ArgumentException("The TimeSpan constructor arguments are not supported.")
        };

    private object? WriteAllTextFile(IReadOnlyList<RuntimeArgument> arguments)
    {
        _fileSystem.WriteAllText(
            RequireString(arguments, 0)!,
            RequireString(arguments, 1));
        return null;
    }

    private object? WriteAllLinesFile(IReadOnlyList<RuntimeArgument> arguments)
    {
        _fileSystem.WriteAllLines(
            RequireString(arguments, 0)!,
            RequireValue(arguments, 1));
        return null;
    }

    private object? WriteAllBytesFile(IReadOnlyList<RuntimeArgument> arguments)
    {
        byte[] bytes = RequireValue(arguments, 1) is byte[] array
            ? array
            : RequireEnumerable(arguments, 1)
                .Select(static value => Convert.ToByte(value, CultureInfo.InvariantCulture))
                .ToArray();
        _fileSystem.WriteAllBytes(RequireString(arguments, 0)!, bytes);
        return null;
    }

    private object? AppendAllTextFile(IReadOnlyList<RuntimeArgument> arguments)
    {
        _fileSystem.AppendAllText(
            RequireString(arguments, 0)!,
            RequireString(arguments, 1));
        return null;
    }

    private object? DeleteFile(string path)
    {
        _fileSystem.DeleteFile(path);
        return null;
    }

    private object? CopyFile(IReadOnlyList<RuntimeArgument> arguments)
    {
        _fileSystem.CopyFile(
            RequireString(arguments, 0)!,
            RequireString(arguments, 1)!,
            arguments.Count > 2 && ToBoolean(RequireValue(arguments, 2)));
        return null;
    }

    private object? MoveFile(IReadOnlyList<RuntimeArgument> arguments)
    {
        _fileSystem.MoveFile(
            RequireString(arguments, 0)!,
            RequireString(arguments, 1)!,
            arguments.Count > 2 && ToBoolean(RequireValue(arguments, 2)));
        return null;
    }

    private object? DeleteDirectory(IReadOnlyList<RuntimeArgument> arguments)
    {
        _fileSystem.DeleteDirectory(
            RequireString(arguments, 0)!,
            arguments.Count > 1 && ToBoolean(RequireValue(arguments, 1)));
        return null;
    }

    private static bool TryGetDictionary(
        System.Collections.IDictionary dictionary,
        IReadOnlyList<RuntimeArgument> arguments)
    {
        object? key = RequireValue(arguments, 0);
        bool found = dictionary.Contains(key!);
        if (arguments.Count > 1 && arguments[1].OutWriter is not null)
        {
            arguments[1].OutWriter!(found ? dictionary[key!] : null);
        }

        return found;
    }

    private static object? AddDictionary(
        System.Collections.IDictionary dictionary,
        object? key,
        object? value)
    {
        dictionary.Add(key!, value);
        return null;
    }

    private static object? RemoveDictionary(System.Collections.IDictionary dictionary, object? key)
    {
        bool contains = dictionary.Contains(key!);
        dictionary.Remove(key!);
        return contains;
    }

    private static object? ClearDictionary(System.Collections.IDictionary dictionary)
    {
        dictionary.Clear();
        return null;
    }

    private static object? AddList(System.Collections.IList list, object? value)
    {
        list.Add(value);
        return null;
    }

    private static bool RemoveList(System.Collections.IList list, object? value)
    {
        bool result = list.Contains(value);
        list.Remove(value);
        return result;
    }

    private static object? AddRange(System.Collections.IList list, object? values)
    {
        foreach (object? value in (System.Collections.IEnumerable)
                 (values ?? throw new ArgumentNullException(nameof(values))))
        {
            list.Add(value);
        }

        return null;
    }

    private static object? RemoveAt(System.Collections.IList list, int index)
    {
        list.RemoveAt(index);
        return null;
    }

    private static object? Insert(System.Collections.IList list, int index, object? value)
    {
        list.Insert(index, value);
        return null;
    }

    private static object? ClearList(System.Collections.IList list)
    {
        list.Clear();
        return null;
    }

    private static object? ReverseList(System.Collections.IList list)
    {
        for (int start = 0, end = list.Count - 1; start < end; start++, end--)
        {
            (list[start], list[end]) = (list[end], list[start]);
        }

        return list;
    }

    private static object? SortList(System.Collections.IList list)
    {
        List<object?> sorted = ToObjects(list).ToList();
        sorted.Sort(ObjectComparer.Instance);
        list.Clear();
        foreach (object? value in sorted)
        {
            list.Add(value);
        }

        return list;
    }

    private static object MathAbs(object? value) => value switch
    {
        int integer => Math.Abs(integer),
        long integer => Math.Abs(integer),
        short integer => Math.Abs(integer),
        decimal number => Math.Abs(number),
        float number => Math.Abs(number),
        double number => Math.Abs(number),
        _ => Math.Abs(ToDouble(value))
    };

    private static object Round(object? value, IReadOnlyList<RuntimeArgument> arguments)
    {
        if (value is decimal decimalValue)
        {
            return arguments.Count == 1
                ? Math.Round(decimalValue)
                : Math.Round(decimalValue, RequireInt(arguments, 1));
        }

        return arguments.Count == 1
            ? Math.Round(ToDouble(value))
            : Math.Round(ToDouble(value), RequireInt(arguments, 1));
    }

    private static object MathMin(object? left, object? right)
    {
        if (left is decimal || right is decimal)
        {
            return Math.Min(ToDecimal(left), ToDecimal(right));
        }

        if (left is long || right is long)
        {
            return Math.Min(ToInt64(left), ToInt64(right));
        }

        if (left is double || right is double || left is float || right is float)
        {
            return Math.Min(ToDouble(left), ToDouble(right));
        }

        return Math.Min(ToInt32(left), ToInt32(right));
    }

    private static object MathMax(object? left, object? right)
    {
        if (left is decimal || right is decimal)
        {
            return Math.Max(ToDecimal(left), ToDecimal(right));
        }

        if (left is long || right is long)
        {
            return Math.Max(ToInt64(left), ToInt64(right));
        }

        if (left is double || right is double || left is float || right is float)
        {
            return Math.Max(ToDouble(left), ToDouble(right));
        }

        return Math.Max(ToInt32(left), ToInt32(right));
    }

    private static object MathClamp(object? value, object? minimum, object? maximum)
    {
        if (value is decimal || minimum is decimal || maximum is decimal)
        {
            return Math.Clamp(ToDecimal(value), ToDecimal(minimum), ToDecimal(maximum));
        }

        if (value is long || minimum is long || maximum is long)
        {
            return Math.Clamp(ToInt64(value), ToInt64(minimum), ToInt64(maximum));
        }

        if (value is double || minimum is double || maximum is double
            || value is float || minimum is float || maximum is float)
        {
            return Math.Clamp(ToDouble(value), ToDouble(minimum), ToDouble(maximum));
        }

        return Math.Clamp(ToInt32(value), ToInt32(minimum), ToInt32(maximum));
    }

    private static int MathSign(object? value) => value switch
    {
        decimal number => Math.Sign(number),
        long number => Math.Sign(number),
        double number => Math.Sign(number),
        float number => Math.Sign(number),
        _ => Math.Sign(ToInt32(value))
    };

    private static bool TryPrimitiveParse(string type, string text, out object? result)
    {
        result = null;
        bool parsed = type switch
        {
            "int" => int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out int intValue) &&
                TrySet(intValue, out result),
            "long" => long.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out long longValue) &&
                TrySet(longValue, out result),
            "double" => double.TryParse(
                text,
                NumberStyles.Float,
                CultureInfo.InvariantCulture,
                out double doubleValue) && TrySet(doubleValue, out result),
            "decimal" => decimal.TryParse(
                text,
                NumberStyles.Number,
                CultureInfo.InvariantCulture,
                out decimal decimalValue) && TrySet(decimalValue, out result),
            "bool" => bool.TryParse(text, out bool boolValue) && TrySet(boolValue, out result),
            "char" => char.TryParse(text, out char charValue) && TrySet(charValue, out result),
            _ => false
        };
        if (!parsed)
        {
            result = null;
        }

        return parsed;
    }

    private static bool TrySet<T>(T value, out object? result)
    {
        result = value;
        return true;
    }

    private static bool TryParseGuid(IReadOnlyList<RuntimeArgument> arguments)
    {
        bool parsed = Guid.TryParse(RequireString(arguments, 0), out Guid value);
        arguments[1].OutWriter?.Invoke(parsed ? value : null);
        return parsed;
    }

    private static bool TryParseDateTime(IReadOnlyList<RuntimeArgument> arguments)
    {
        bool parsed = DateTime.TryParse(
            RequireString(arguments, 0),
            CultureInfo.InvariantCulture,
            DateTimeStyles.RoundtripKind,
            out DateTime value);
        arguments[1].OutWriter?.Invoke(parsed ? value : null);
        return parsed;
    }

    private static bool TryParseDateTimeOffset(IReadOnlyList<RuntimeArgument> arguments)
    {
        bool parsed = DateTimeOffset.TryParse(
            RequireString(arguments, 0),
            CultureInfo.InvariantCulture,
            DateTimeStyles.RoundtripKind,
            out DateTimeOffset value);
        arguments[1].OutWriter?.Invoke(parsed ? value : null);
        return parsed;
    }

    private static bool TryParseTimeSpan(IReadOnlyList<RuntimeArgument> arguments)
    {
        bool parsed = TimeSpan.TryParse(
            RequireString(arguments, 0),
            CultureInfo.InvariantCulture,
            out TimeSpan value);
        arguments[1].OutWriter?.Invoke(parsed ? value : null);
        return parsed;
    }

    private static List<object?> CreateList() => [];

    private static Dictionary<object, object?> CreateDictionary() => [];

    private static List<object?> ToList(System.Collections.IEnumerable value)
    {
        List<object?> result = [];
        foreach (object? item in value)
        {
            result.Add(item);
        }

        return result;
    }

    private static bool TryConvert(object? value, string name, out object? result)
    {
        try
        {
            result = name switch
            {
                "object" => value,
                "string" => value is null ? null : Convert.ToString(value, CultureInfo.InvariantCulture),
                "char" => value is null ? throw new InvalidCastException() : Convert.ToChar(value, CultureInfo.InvariantCulture),
                "bool" => value is null ? throw new InvalidCastException() : Convert.ToBoolean(value, CultureInfo.InvariantCulture),
                "byte" => value is null ? throw new InvalidCastException() : Convert.ToByte(value, CultureInfo.InvariantCulture),
                "sbyte" => value is null ? throw new InvalidCastException() : Convert.ToSByte(value, CultureInfo.InvariantCulture),
                "short" => value is null ? throw new InvalidCastException() : Convert.ToInt16(value, CultureInfo.InvariantCulture),
                "ushort" => value is null ? throw new InvalidCastException() : Convert.ToUInt16(value, CultureInfo.InvariantCulture),
                "int" => value is null ? throw new InvalidCastException() : Convert.ToInt32(value, CultureInfo.InvariantCulture),
                "uint" => value is null ? throw new InvalidCastException() : Convert.ToUInt32(value, CultureInfo.InvariantCulture),
                "long" => value is null ? throw new InvalidCastException() : Convert.ToInt64(value, CultureInfo.InvariantCulture),
                "ulong" => value is null ? throw new InvalidCastException() : Convert.ToUInt64(value, CultureInfo.InvariantCulture),
                "float" => value is null ? throw new InvalidCastException() : Convert.ToSingle(value, CultureInfo.InvariantCulture),
                "double" => value is null ? throw new InvalidCastException() : Convert.ToDouble(value, CultureInfo.InvariantCulture),
                "decimal" => value is null ? throw new InvalidCastException() : Convert.ToDecimal(value, CultureInfo.InvariantCulture),
                "List" or "IReadOnlyList" or "IEnumerable" => value as System.Collections.IEnumerable
                    ?? throw new InvalidCastException(),
                "Dictionary" or "IReadOnlyDictionary" => value as System.Collections.IDictionary
                    ?? throw new InvalidCastException(),
                "JsonNode" => value as JsonNode ?? throw new InvalidCastException(),
                "DateTime" => value is DateTime dateTime ? dateTime : throw new InvalidCastException(),
                "DateTimeOffset" => value is DateTimeOffset dateTimeOffset ? dateTimeOffset : throw new InvalidCastException(),
                "TimeSpan" => value is TimeSpan timeSpan ? timeSpan : throw new InvalidCastException(),
                "Guid" => value is Guid guid ? guid : throw new InvalidCastException(),
                "Regex" => value as BoundedRegex ?? throw new InvalidCastException(),
                "Index" => value is Index index ? index : throw new InvalidCastException(),
                "Range" => value is Range range ? range : throw new InvalidCastException(),
                "Exception" => value as Exception ?? throw new InvalidCastException(),
                _ => throw new InvalidCastException()
            };
            return true;
        }
        catch (Exception exception) when (exception is InvalidCastException or FormatException or OverflowException)
        {
            result = null;
            return false;
        }
    }

    private static bool MatchesJson(object? value, string name) => name switch
    {
        "JsonNode" => value is JsonNode,
        "JsonObject" => value is JsonObject,
        "JsonArray" => value is JsonArray,
        "JsonValue" => value is JsonValue,
        _ => false
    };

    private static string FamilyOf(object? value) => value switch
    {
        null => "null",
        string => "string",
        StringBuilder => "StringBuilder",
        RuntimeGrouping => "IGrouping",
        Array => "Array",
        System.Collections.IDictionary => "Dictionary",
        System.Collections.IList => "List",
        JsonNode => "JsonNode",
        DateTime => "DateTime",
        DateTimeOffset => "DateTimeOffset",
        TimeSpan => "TimeSpan",
        Guid => "Guid",
        BoundedRegex => "Regex",
        Match => "Match",
        System.Collections.DictionaryEntry => "Dictionary",
        Group => "Group",
        int => "int",
        long => "long",
        double => "double",
        float => "double",
        decimal => "decimal",
        bool => "bool",
        char => "char",
        System.Collections.IEnumerable => "IEnumerable",
        _ => "object"
    };

    private static bool IsEnumerableMember(string name) =>
        name is "Where" or "Select" or "SelectMany" or "Any" or "All"
            or "First" or "FirstOrDefault" or "Last" or "LastOrDefault"
            or "Single" or "SingleOrDefault" or "OrderBy" or "OrderByDescending"
            or "ThenBy" or "ThenByDescending" or "GroupBy"
            or "Distinct" or "Take" or "Skip" or "Reverse" or "Concat" or "Zip"
            or "Count" or "Sum" or "Average" or "Min" or "Max" or "Aggregate"
            or "Contains" or "ToList" or "ToArray" or "ToDictionary";

    private static bool IsListOnlyMember(string name) =>
        name is "Reverse" or "Contains";

    private void RequireAllowed(string name)
    {
        if (!EvaluateApiPattern(name))
        {
            throw new InvalidOperationException($"The API '{name}' is not allowed.");
        }
    }

    private void RequireAllowed(
        object? receiver,
        string primaryName,
        string? enumerableName)
    {
        if (EvaluateApiPattern(primaryName) ||
            (enumerableName is not null &&
             receiver is System.Collections.IEnumerable and not string &&
             EvaluateApiPattern(enumerableName)))
        {
            return;
        }

        throw new InvalidOperationException($"The API '{primaryName}' is not allowed.");
    }

    private bool EvaluateApiPattern(string name)
    {
        bool matched = false;
        foreach (string raw in _allowedPatterns)
        {
            string pattern = raw.Trim();
            bool negated = pattern.StartsWith('!');
            if (negated)
            {
                pattern = pattern[1..];
            }

            if (SimpleGlob(pattern, name))
            {
                matched = !negated;
            }
        }

        return matched;
    }

    private static bool SimpleGlob(string pattern, string value)
    {
        int patternIndex = 0;
        int valueIndex = 0;
        int star = -1;
        int retry = -1;
        while (valueIndex < value.Length)
        {
            if (patternIndex < pattern.Length &&
                (pattern[patternIndex] == '?' || pattern[patternIndex] == value[valueIndex]))
            {
                patternIndex++;
                valueIndex++;
                continue;
            }

            if (patternIndex < pattern.Length && pattern[patternIndex] == '*')
            {
                star = patternIndex++;
                retry = valueIndex;
                continue;
            }

            if (star >= 0)
            {
                patternIndex = star + 1;
                valueIndex = ++retry;
                continue;
            }

            return false;
        }

        while (patternIndex < pattern.Length && pattern[patternIndex] == '*')
        {
            patternIndex++;
        }

        return patternIndex == pattern.Length;
    }

    private static ScriptFunction RequireFunction(
        IReadOnlyList<RuntimeArgument> arguments,
        int index)
    {
        RequireCountMinimum(arguments, index + 1);
        return arguments[index].Value as ScriptFunction
            ?? throw new ArgumentException("The argument must be a lambda or local function.");
    }

    private static object?[] ValueArguments(IReadOnlyList<RuntimeArgument> arguments) =>
        arguments.Select(static argument => argument.Value).ToArray();

    private static object? RequireValue(IReadOnlyList<RuntimeArgument> arguments, int index)
    {
        RequireCountMinimum(arguments, index + 1);
        return arguments[index].Value;
    }

    private static string? RequireString(IReadOnlyList<RuntimeArgument> arguments, int index) =>
        RequireValue(arguments, index) switch
        {
            null => null,
            string text => text,
            object value => Convert.ToString(value, CultureInfo.InvariantCulture)
        };

    private static int RequireInt(IReadOnlyList<RuntimeArgument> arguments, int index) =>
        Convert.ToInt32(RequireValue(arguments, index), CultureInfo.InvariantCulture);

    private static double RequireDouble(IReadOnlyList<RuntimeArgument> arguments, int index) =>
        Convert.ToDouble(RequireValue(arguments, index), CultureInfo.InvariantCulture);

    private static char RequireChar(IReadOnlyList<RuntimeArgument> arguments, int index) =>
        Convert.ToChar(RequireValue(arguments, index), CultureInfo.InvariantCulture);

    private static DateTime RequireDateTime(
        IReadOnlyList<RuntimeArgument> arguments,
        int index) =>
        RequireValue(arguments, index) as DateTime?
        ?? throw new ArgumentException("A DateTime value is required.");

    private static DateTimeOffset RequireDateTimeOffset(
        IReadOnlyList<RuntimeArgument> arguments,
        int index) =>
        RequireValue(arguments, index) as DateTimeOffset?
        ?? throw new ArgumentException("A DateTimeOffset value is required.");

    private static TimeSpan RequireTimeSpan(
        IReadOnlyList<RuntimeArgument> arguments,
        int index) =>
        RequireValue(arguments, index) as TimeSpan?
        ?? throw new ArgumentException("A TimeSpan value is required.");

    private static object RequireNonNull(object? value, string name) =>
        value ?? throw new ArgumentNullException(name);

    private static IReadOnlyList<object?> RequireEnumerable(
        IReadOnlyList<RuntimeArgument> arguments,
        int index) =>
        ToObjects(RequireEnumerableInstance(arguments, index));

    private static System.Collections.IEnumerable RequireEnumerableInstance(
        IReadOnlyList<RuntimeArgument> arguments,
        int index) =>
        RequireValue(arguments, index) as System.Collections.IEnumerable
        ?? throw new ArgumentException("An enumerable value is required.");

    private static SearchOption SearchOptionFrom(
        IReadOnlyList<RuntimeArgument> arguments,
        int index)
    {
        if (arguments.Count <= index)
        {
            return SearchOption.TopDirectoryOnly;
        }

        return RequireValue(arguments, index) switch
        {
            SearchOption option => option,
            bool recursive when recursive => SearchOption.AllDirectories,
            bool => SearchOption.TopDirectoryOnly,
            object value => Convert.ToInt32(value, CultureInfo.InvariantCulture) == 0
                ? SearchOption.TopDirectoryOnly
                : SearchOption.AllDirectories,
            null => SearchOption.TopDirectoryOnly
        };
    }

    private static decimal ToDecimal(object? value) =>
        Convert.ToDecimal(value, CultureInfo.InvariantCulture);

    private static double ToDouble(object? value) =>
        Convert.ToDouble(value, CultureInfo.InvariantCulture);

    private static long ToInt64(object? value) =>
        Convert.ToInt64(value, CultureInfo.InvariantCulture);

    private static int ToInt32(object? value) =>
        Convert.ToInt32(value, CultureInfo.InvariantCulture);

    private static int ConvertIndex(object? value) => value switch
    {
        Index index => index.IsFromEnd ? -index.Value : index.Value,
        object number => Convert.ToInt32(number, CultureInfo.InvariantCulture),
        null => throw new ArgumentNullException(nameof(value))
    };

    private static bool ToBoolean(object? value) =>
        Convert.ToBoolean(value, CultureInfo.InvariantCulture);

    private static string JoinConsole(IEnumerable<object?> values) =>
        string.Join(" ", values.Select(static value => ReplText.Of(value)));

    private static string? Format(IReadOnlyList<RuntimeArgument> arguments) =>
        Format(arguments, 0);

    private static string? Format(IReadOnlyList<RuntimeArgument> arguments, int index) =>
        arguments.Count > index ? RequireString(arguments, index) : null;

    private static string FormatValue(object? value, IReadOnlyList<RuntimeArgument> arguments)
    {
        string? format = Format(arguments);
        return format is null
            ? Convert.ToString(value, CultureInfo.InvariantCulture) ?? string.Empty
            : value is IFormattable formattable
                ? formattable.ToString(format, CultureInfo.InvariantCulture)
                : Convert.ToString(value, CultureInfo.InvariantCulture) ?? string.Empty;
    }

    private static string FormatDateTime(
        DateTime value,
        IReadOnlyList<RuntimeArgument> arguments) =>
        Format(arguments) is { } format
            ? value.ToString(format, CultureInfo.InvariantCulture)
            : value.ToString("O", CultureInfo.InvariantCulture);

    private static string FormatDateTimeOffset(
        DateTimeOffset value,
        IReadOnlyList<RuntimeArgument> arguments) =>
        Format(arguments) is { } format
            ? value.ToString(format, CultureInfo.InvariantCulture)
            : value.ToString("O", CultureInfo.InvariantCulture);

    private static object? ValueOrNull(IReadOnlyList<object?> values, int index) =>
        values.Count > index ? values[index] : null;

    private sealed class UnsupportedMemberException() :
        InvalidOperationException("The member is not supported.");

    private static object? ThrowMember() =>
        throw new UnsupportedMemberException();

    private static void RequireCount(
        IReadOnlyList<RuntimeArgument> arguments,
        int minimum)
    {
        if (arguments.Count < minimum)
        {
            throw new ArgumentException($"The call requires at least {minimum} arguments.");
        }
    }

    private static void RequireCountMinimum(
        IReadOnlyList<RuntimeArgument> arguments,
        int minimum)
    {
        if (arguments.Count < minimum)
        {
            throw new ArgumentException($"The call requires at least {minimum} arguments.");
        }
    }

    private static JsonNode? ToJsonNode(object? value) => value switch
    {
        null => null,
        JsonNode node => node,
        string text => JsonValue.Create(text),
        char character => JsonValue.Create(character),
        bool boolean => JsonValue.Create(boolean),
        byte number => JsonValue.Create(number),
        sbyte number => JsonValue.Create(number),
        short number => JsonValue.Create(number),
        ushort number => JsonValue.Create(number),
        int number => JsonValue.Create(number),
        uint number => JsonValue.Create(number),
        long number => JsonValue.Create(number),
        ulong number => JsonValue.Create(number),
        float number => JsonValue.Create(number),
        double number => JsonValue.Create(number),
        decimal number => JsonValue.Create(number),
        DateTime dateTime => JsonValue.Create(dateTime),
        DateTimeOffset dateTimeOffset => JsonValue.Create(dateTimeOffset),
        TimeSpan timeSpan => JsonValue.Create(timeSpan.ToString()),
        Guid guid => JsonValue.Create(guid),
        _ => throw new InvalidCastException("The value cannot be stored in a JSON node.")
    };

    private sealed class ObjectComparer : IComparer<object?>
    {
        public static ObjectComparer Instance { get; } = new();

        public int Compare(object? left, object? right)
        {
            if (ReferenceEquals(left, right))
            {
                return 0;
            }

            if (left is null)
            {
                return -1;
            }

            if (right is null)
            {
                return 1;
            }

            if (left is IComparable comparable)
            {
                return comparable.CompareTo(right);
            }

            return StringComparer.Ordinal.Compare(
                Convert.ToString(left, CultureInfo.InvariantCulture),
                Convert.ToString(right, CultureInfo.InvariantCulture));
        }
    }

    private sealed class OrderedRuntimeItemComparer(IReadOnlyList<bool> descending)
        : IComparer<OrderedRuntimeItem>
    {
        public int Compare(OrderedRuntimeItem? left, OrderedRuntimeItem? right)
        {
            if (ReferenceEquals(left, right))
            {
                return 0;
            }

            if (left is null)
            {
                return -1;
            }

            if (right is null)
            {
                return 1;
            }

            for (int index = 0; index < descending.Count; index++)
            {
                int result = ObjectComparer.Instance.Compare(left.Keys[index], right.Keys[index]);
                if (result != 0)
                {
                    return descending[index] ? -result : result;
                }
            }

            return left.Index.CompareTo(right.Index);
        }
    }
}

internal static class RuntimeTuple
{
    public static object? Create(IReadOnlyList<object?> values) =>
        values.Count switch
        {
            0 => ValueTuple.Create(),
            1 => ValueTuple.Create(values[0]),
            2 => ValueTuple.Create(values[0], values[1]),
            3 => ValueTuple.Create(values[0], values[1], values[2]),
            4 => ValueTuple.Create(values[0], values[1], values[2], values[3]),
            5 => ValueTuple.Create(values[0], values[1], values[2], values[3], values[4]),
            6 => ValueTuple.Create(values[0], values[1], values[2], values[3], values[4], values[5]),
            7 => ValueTuple.Create(values[0], values[1], values[2], values[3], values[4], values[5], values[6]),
            _ => throw new ArgumentException("Tuples can contain at most seven items in the REPL.")
        };
}

internal static class Numeric
{
    public static object? Add(object? left, object? right)
    {
        if (left is string || right is string)
        {
            return string.Concat(ReplText.Of(left), ReplText.Of(right));
        }

        if (left is decimal || right is decimal)
        {
            return ToDecimal(left) + ToDecimal(right);
        }

        if (left is double || right is double || left is float || right is float)
        {
            return ToDouble(left) + ToDouble(right);
        }

        if (left is long || right is long || left is ulong || right is ulong)
        {
            return ToInt64(left) + ToInt64(right);
        }

        return checked(ToInt32(left) + ToInt32(right));
    }

    public static object? Subtract(object? left, object? right)
    {
        if (left is DateTime leftDateTime && right is DateTime rightDateTime)
        {
            return leftDateTime - rightDateTime;
        }

        if (left is TimeSpan leftTime && right is TimeSpan rightTime)
        {
            return leftTime - rightTime;
        }

        if (left is decimal || right is decimal)
        {
            return ToDecimal(left) - ToDecimal(right);
        }

        if (left is double || right is double || left is float || right is float)
        {
            return ToDouble(left) - ToDouble(right);
        }

        if (left is long || right is long || left is ulong || right is ulong)
        {
            return ToInt64(left) - ToInt64(right);
        }

        return checked(ToInt32(left) - ToInt32(right));
    }

    public static object? Multiply(object? left, object? right)
    {
        if (left is decimal || right is decimal)
        {
            return ToDecimal(left) * ToDecimal(right);
        }

        if (left is double || right is double || left is float || right is float)
        {
            return ToDouble(left) * ToDouble(right);
        }

        if (left is long || right is long || left is ulong || right is ulong)
        {
            return ToInt64(left) * ToInt64(right);
        }

        return checked(ToInt32(left) * ToInt32(right));
    }

    public static object? Divide(object? left, object? right)
    {
        if (left is decimal || right is decimal)
        {
            return ToDecimal(left) / ToDecimal(right);
        }

        if (left is double || right is double || left is float || right is float)
        {
            return ToDouble(left) / ToDouble(right);
        }

        if (left is long || right is long || left is ulong || right is ulong)
        {
            return ToInt64(left) / ToInt64(right);
        }

        return ToInt32(left) / ToInt32(right);
    }

    public static object? Modulo(object? left, object? right)
    {
        if (left is decimal || right is decimal)
        {
            return ToDecimal(left) % ToDecimal(right);
        }

        if (left is double || right is double || left is float || right is float)
        {
            return ToDouble(left) % ToDouble(right);
        }

        if (left is long || right is long || left is ulong || right is ulong)
        {
            return ToInt64(left) % ToInt64(right);
        }

        return ToInt32(left) % ToInt32(right);
    }

    public static object? Negate(object? value) => value switch
    {
        decimal number => -number,
        double number => -number,
        float number => -number,
        long number => -number,
        int number => checked(-number),
        _ => -ToDouble(value)
    };

    private static decimal ToDecimal(object? value) =>
        Convert.ToDecimal(value, CultureInfo.InvariantCulture);

    private static double ToDouble(object? value) =>
        Convert.ToDouble(value, CultureInfo.InvariantCulture);

    private static long ToInt64(object? value) =>
        Convert.ToInt64(value, CultureInfo.InvariantCulture);

    private static int ToInt32(object? value) =>
        Convert.ToInt32(value, CultureInfo.InvariantCulture);
}
