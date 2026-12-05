using System.Globalization;
using System.Text;
namespace WebLingo.Runtime;

/// <summary>
/// How a value is shown as text (what <c>write</c> writes; proposed, section 15.2): <c>null</c>, <c>true</c>,
/// <c>false</c>, an int64 in decimal digits, and a binary64 as the shortest decimal that reads back as the same
/// number, always with a decimal point or an exponent so that it is not mistaken for an integer (<c>5.0</c>,
/// <c>3.5</c>, <c>1E+21</c>), or <c>NaN</c>, <c>Infinity</c>, <c>-Infinity</c>. A string is its own text, an array
/// <c>[1, "a", null]</c>, a map <c>{"active": true}</c> and a set <c>#{1, "a"}</c>, their strings quoted, with their
/// escapes (section 3.6). It
/// never depends on the culture.
/// </summary>
public static class WebLingoValueFormatter
{
    /// <summary>The text of a value; a string's, and a collection's, only their heap knows.</summary>
    public static string Format(WebLingoValue value, WebLingoHeap? heap)
    {
        if (heap is null) return Format(value);
        return value.Kind switch
        {
            WebLingoValueKind.String => heap.GetString(value),
            WebLingoValueKind.Bytes => FormatBytes(heap.GetBytes(value)),
            WebLingoValueKind.BytesBuilder => FormatBytes(heap.BuilderBytes(value), "BytesBuilder:["),
            WebLingoValueKind.Decimal => FormatDecimal(heap.GetDecimal(value)),
            WebLingoValueKind.Regex => "Regex:" + RegexText(value, heap),
            WebLingoValueKind.Instance when heap.IsHolding(value) => Held(value, heap),
            WebLingoValueKind.Array or WebLingoValueKind.Map or WebLingoValueKind.Set or WebLingoValueKind.Instance => FormatCollection(value, heap),
            WebLingoValueKind.Class => heap.IsNamed(value) ? "class " + heap.ClassName(value) : "class",
            WebLingoValueKind.Module when heap.ClassOfValue(value) is { Kind: WebLingoValueKind.Class } moduleClass =>
                heap.ClassName(moduleClass) + ":module " + heap.ModuleName(value),
            WebLingoValueKind.Module => "module " + heap.ModuleName(value),
            WebLingoValueKind.Task when heap.ClassOfValue(value) is { Kind: WebLingoValueKind.Class } taskClass => heap.ClassName(taskClass) + ":task",
            _ => Format(value)
        };
    }

    public static string Format(WebLingoValue value) => value.Kind switch
    {
        WebLingoValueKind.Null => "null",
        WebLingoValueKind.String => $"string#{value.Handle}",
        WebLingoValueKind.Function or WebLingoValueKind.Builtin => "function",
        WebLingoValueKind.Cell => "cell",
        WebLingoValueKind.Array => $"array#{value.Handle}",
        WebLingoValueKind.Map => $"map#{value.Handle}",
        WebLingoValueKind.Set => $"set#{value.Handle}",
        WebLingoValueKind.Class => $"class#{value.Handle}",
        WebLingoValueKind.Instance => $"instance#{value.Handle}",
        WebLingoValueKind.BoundMethod => "function",
        WebLingoValueKind.Missing => "missing",
        WebLingoValueKind.Task => "task",
        WebLingoValueKind.Module => $"module#{value.Handle}",
        WebLingoValueKind.Bytes => $"bytes#{value.Handle}",
        WebLingoValueKind.Decimal => $"decimal#{value.Handle}",
        WebLingoValueKind.Regex => $"regex#{value.Handle}",
        WebLingoValueKind.BytesBuilder => $"bytesBuilder#{value.Handle}",
        // A date and time's text (section 3.2, "Dates and times"): its class's name, a colon, and ISO 8601's.
        WebLingoValueKind.DateTime => "DateTime:" + WebLingoMembers.IsoText(value),
        WebLingoValueKind.Boolean => value.AsBoolean ? "true" : "false",
        WebLingoValueKind.Int64 => FormatInt64(value.AsInt64),
        _ => FormatBinary64(value.AsBinary64)
    };

    /// <summary>Formats an int64 in invariant base-10 digits without culture lookup overhead.</summary>
    public static string FormatInt64(long number)
    {
        if ((ulong)number < (ulong)s_smallInts.Length) return s_smallInts[(int)number];
        var buf = new char[24];
        var pos = WebLingoHeap.FormatInt64Into(buf, number);
        return new string(buf, pos, 24 - pos);
    }

    private static readonly string[] s_smallInts = MakeSmallInts();

    private static string[] MakeSmallInts()
    {
        var table = new string[256];
        var buf = new char[24];
        for (var i = 0; i < table.Length; i++)
        {
            var pos = WebLingoHeap.FormatInt64Into(buf, i);
            table[i] = new string(buf, pos, 24 - pos);
        }
        return table;
    }

    /// <summary>A value described in a message: its kind, and the value itself where that helps.</summary>
    public static string Describe(WebLingoValue value) => value.Kind switch
    {
        WebLingoValueKind.Null => "null",
        WebLingoValueKind.Boolean => $"the Boolean {Format(value)}",
        WebLingoValueKind.Int64 => $"the integer {Format(value)}",
        WebLingoValueKind.String => "a string",
        WebLingoValueKind.Function or WebLingoValueKind.Builtin or WebLingoValueKind.BoundMethod => "a function",
        WebLingoValueKind.Array => "an array",
        WebLingoValueKind.Class => "a class",
        WebLingoValueKind.Instance => "an instance",
        WebLingoValueKind.Map => "a map",
        WebLingoValueKind.Set => "a set",
        WebLingoValueKind.Task => "a task",
        WebLingoValueKind.Module => "a module",
        WebLingoValueKind.Bytes => "bytes",
        WebLingoValueKind.Decimal => "a decimal",
        WebLingoValueKind.Regex => "a regular expression",
        WebLingoValueKind.BytesBuilder => "a BytesBuilder",
        WebLingoValueKind.DateTime => $"the date and time {WebLingoMembers.IsoText(value)}",
        _ => $"the number {Format(value)}"
    };

    /// <summary>
    /// A decimal's text (the owner's answer, 16 November 2026): its fewest digits, its trailing zeros dropped, and <c>m</c>,
    /// as its literal writes it, <c>1.5m</c> for <c>1.50m</c>, never in an exponent's form.
    /// </summary>
    /// <summary>A regular expression's text, <c>/a+b/i</c>, its pattern between slashes, then its flags (section 3.6).</summary>
    private static string RegexText(WebLingoValue value, WebLingoHeap heap)
    {
        var (_, pattern, flags) = heap.GetRegex(value);
        return "/" + pattern + "/" + flags;
    }

    public static string FormatDecimal(decimal value)
    {
        var text = value.ToString(CultureInfo.InvariantCulture);
        if (text.Contains('.')) text = text.TrimEnd('0').TrimEnd('.');
        return (text == "-0" ? "0" : text) + "m";
    }

    /// <summary>
    /// Bytes' text (section 3.2, "Bytes"): their class's name, a colon, and their values, <c>Bytes:[104, 105]</c>; a
    /// <c>BytesBuilder</c>'s, its bytes so far, <c>BytesBuilder:[104, 105]</c>.
    /// </summary>
    private static string FormatBytes(ReadOnlySpan<byte> data, string opening = "Bytes:[")
    {
        var text = new StringBuilder(opening, opening.Length + 1 + 5 * data.Length);
        for (var i = 0; i < data.Length; i++)
        {
            if (i > 0) text.Append(", ");
            text.Append(data[i].ToString(CultureInfo.InvariantCulture));
        }
        return text.Append(']').ToString();
    }

    /// <summary>A value described in a message, an instance and a class with their class's name.</summary>
    public static string Describe(WebLingoValue value, WebLingoHeap heap) => value.Kind switch
    {
        WebLingoValueKind.Instance => $"an instance of {heap.ClassName(heap.ClassOf(value))}",
        WebLingoValueKind.Class => heap.IsNamed(value) ? $"the class {heap.ClassName(value)}" : "an unnamed class",
        WebLingoValueKind.Module => $"the module {heap.ModuleName(value)}",
        WebLingoValueKind.Decimal => $"the decimal {FormatDecimal(heap.GetDecimal(value))}",
        WebLingoValueKind.Regex => $"the regular expression {RegexText(value, heap)}",
        _ => Describe(value)
    };

    /// <summary>
    /// A string as a literal would write it: in double quotes, with <c>\\</c>, <c>\"</c>, <c>\n</c>, <c>\r</c>,
    /// <c>\t</c> and <c>\0</c>, and any other control character as <c>\u{…}</c>.
    /// </summary>
    public static string Quote(string text)
    {
        var quoted = new StringBuilder(text.Length + 2);
        quoted.Append('"');
        foreach (var c in text)
        {
            switch (c)
            {
                case '\\': quoted.Append("\\\\"); break;
                case '"': quoted.Append("\\\""); break;
                case '\n': quoted.Append("\\n"); break;
                case '\r': quoted.Append("\\r"); break;
                case '\t': quoted.Append("\\t"); break;
                case '\0': quoted.Append("\\0"); break;
                default:
                    if (c < ' ' || c == '\u007F')
                    {
                        quoted.Append("\\u{").Append(((int)c).ToString("X", CultureInfo.InvariantCulture)).Append('}');
                    }
                    else
                    {
                        quoted.Append(c);
                    }
                    break;
            }
        }
        return quoted.Append('"').ToString();
    }

    /// <summary>
    /// A collection as text: an array <c>[1, "a"]</c>, a map <c>{"k": 1}</c>, its collections written the same way,
    /// and one it is already writing as <c>[…]</c> or <c>{…}</c>. It keeps a stack of its own, not .NET's, so that a
    /// deeply nested collection cannot overflow the thread's stack.
    /// </summary>
    private static string FormatCollection(WebLingoValue root, WebLingoHeap heap)
    {
        var text = new StringBuilder();
        var open = new HashSet<int>();
        var pending = new Stack<(WebLingoValue Collection, int Next)>();
        Open(root, text, open, pending, heap);
        while (pending.Count > 0)
        {
            var (collection, next) = pending.Pop();
            var isMap = collection.Kind == WebLingoValueKind.Map;
            var count = collection.Kind switch
            {
                WebLingoValueKind.Map => heap.MapCount(collection),
                WebLingoValueKind.Set => heap.SetCount(collection),
                WebLingoValueKind.Instance => heap.FieldCount(collection),
                _ => heap.GetArray(collection).Count
            };
            if (next >= count)
            {
                text.Append(collection.Kind == WebLingoValueKind.Array ? ']' : '}');
                open.Remove(collection.Handle);
                continue;
            }
            if (next > 0) text.Append(", ");
            pending.Push((collection, next + 1));
            WebLingoValue item;
            if (isMap)
            {
                var (key, value) = heap.MapEntryAt(collection, next);
                text.Append(Scalar(key, heap)).Append(": ");
                item = value;
            }
            else if (collection.Kind == WebLingoValueKind.Instance)
            {
                var (name, value) = heap.FieldAt(collection, next);
                text.Append(name.StartsWith("field:", StringComparison.Ordinal) ? name[6..] : name).Append(": ");
                item = value;
            }
            else
            {
                item = collection.Kind == WebLingoValueKind.Set ? heap.SetValueAt(collection, next) : heap.GetArray(collection)[next];
            }
            if (item.Kind is WebLingoValueKind.Array or WebLingoValueKind.Map or WebLingoValueKind.Set or WebLingoValueKind.Instance && !heap.IsHolding(item))
            {
                if (open.Contains(item.Handle))
                {
                    text.Append(ClassPrefix(item, heap)).Append(item.Kind switch
                    {
                        WebLingoValueKind.Map => "{…}",
                        WebLingoValueKind.Set => "#{…}",
                        WebLingoValueKind.Instance => heap.ClassName(heap.ClassOf(item)) + " {…}",
                        _ => "[…]"
                    });
                    continue;
                }
                Open(item, text, open, pending, heap);
                continue;
            }
            text.Append(Scalar(item, heap));
        }
        return text.ToString();
    }

    private static void Open(WebLingoValue collection, StringBuilder text, HashSet<int> open, Stack<(WebLingoValue, int)> pending,
        WebLingoHeap heap)
    {
        text.Append(ClassPrefix(collection, heap)).Append(collection.Kind switch
        {
            WebLingoValueKind.Map => "{",
            WebLingoValueKind.Set => "#{",
            WebLingoValueKind.Instance => heap.ClassName(heap.ClassOf(collection)) + " {",
            _ => "["
        });
        open.Add(collection.Handle);
        pending.Push((collection, 0));
    }

    /// <summary>
    /// What comes before a collection that a class extending Array, Map or Set made: its class's name and a colon
    /// (<c>Stack:[1, 2]</c>; section 3.7).
    /// </summary>
    internal static string ClassPrefix(WebLingoValue collection, WebLingoHeap heap) =>
        collection.Kind is WebLingoValueKind.Array or WebLingoValueKind.Map or WebLingoValueKind.Set
        && heap.ClassOfValue(collection) is { Kind: WebLingoValueKind.Class } classValue
            ? heap.ClassName(classValue) + ":"
            : "";

    /// <summary>A value in a collection that is not a collection itself: a string quoted, anything else as written.</summary>
    internal static string Scalar(WebLingoValue value, WebLingoHeap heap) =>
        value.Kind == WebLingoValueKind.String ? Quote(heap.GetString(value)) : Format(value, heap);

    /// <summary>
    /// An instance of a class extending a kind of value: its class's name, a colon, and the value it held, as a
    /// collection writes it, <c>Celsius:21.5</c>, <c>Name:"Anna"</c> (section 3.7).
    /// </summary>
    internal static string Held(WebLingoValue value, WebLingoHeap heap) =>
        heap.ClassName(heap.ClassOf(value)) + ":" + Scalar(heap.Held(value), heap);

    private static string FormatBinary64(double value)
    {
        if (double.IsNaN(value)) return "NaN";
        if (double.IsPositiveInfinity(value)) return "Infinity";
        if (double.IsNegativeInfinity(value)) return "-Infinity";
        var text = value.ToString("R", CultureInfo.InvariantCulture);
        return text.Contains('.') || text.Contains('E') ? text : text + ".0";
    }
}
