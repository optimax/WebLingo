using WebLingo.Core;
namespace WebLingo.Bytecode;

/// <summary>What both verifiers check of a module's classes (specification, section 3.7).</summary>
internal static class WebLingoClassTables
{
    /// <summary>The most fields a class's instances have places for, and so the most a <c>GetField</c>'s place may be.</summary>
    public const int MaxFields = 65535;

    /// <summary>
    /// The first fault of the classes, or null: each has a name, its methods have names, none twice, and its
    /// constructor and methods are functions that take <c>this</c>; its static fields and methods have names, none
    /// twice among them, and its static methods are functions, which may take the class they are called on as their
    /// receiver, as a native class's factories do (section 3.7, "No sealed classes"). <paramref name="kind"/> tells what a
    /// function is: 1 a method, 0 another function, -1 none.
    /// </summary>
    public static string? Check(IReadOnlyList<WebLingoClassInfo>? classes, Func<int, int> kind)
    {
        bool isMethod(int function) => kind(function) == 1;
        if (classes is null) return "The module has no class table.";
        for (var i = 0; i < classes.Count; i++)
        {
            var info = classes[i];
            if (info is null || string.IsNullOrEmpty(info.Name) || info.Methods is null) return $"Class {i} is missing or has no name.";
            if (info.Constructor != -1 && !isMethod(info.Constructor))
            {
                return $"Class {i} ('{info.Name}'): its constructor, function {info.Constructor}, is not a method.";
            }
            var names = new HashSet<string>(StringComparer.Ordinal);
            try
            {
                foreach (var method in info.Methods)
                {
                    if (string.IsNullOrEmpty(method.Name) || !names.Add(method.Name))
                    {
                        return $"Class {i} ('{info.Name}'): a method has no name, or one it shares.";
                    }
                    if (!isMethod(method.Function)) return $"Class {i} ('{info.Name}'): '{method.Name}', function {method.Function}, is not a method.";
                }
            }
            finally
            {
                names.Free();
            }
            if (info.StaticMethods is null || info.StaticFields is null) return $"Class {i} ('{info.Name}') has no static members.";
            if (info.Fields is null || info.Fields.Count > MaxFields) return $"Class {i} ('{info.Name}') has no table of its fields' places, or more than {MaxFields}.";
            var fields = new HashSet<string>(StringComparer.Ordinal);
            try
            {
                foreach (var field in info.Fields)
                {
                    if (string.IsNullOrEmpty(field) || !fields.Add(field)) return $"Class {i} ('{info.Name}'): a field has no name, or one it shares.";
                }
            }
            finally
            {
                fields.Free();
            }
            var statics = new HashSet<string>(StringComparer.Ordinal);
            try
            {
                foreach (var field in info.StaticFields)
                {
                    if (string.IsNullOrEmpty(field) || !statics.Add(field))
                    {
                        return $"Class {i} ('{info.Name}'): a static field has no name, or one it shares.";
                    }
                }
                foreach (var method in info.StaticMethods)
                {
                    if (string.IsNullOrEmpty(method.Name) || !statics.Add(method.Name))
                    {
                        return $"Class {i} ('{info.Name}'): a static method has no name, or one it shares.";
                    }
                    if (kind(method.Function) == -1)
                    {
                        return $"Class {i} ('{info.Name}'): static '{method.Name}', function {method.Function}, is not a function.";
                    }
                }
            }
            finally
            {
                statics.Free();
            }
        }
        return null;
    }

    /// <summary>
    /// The first fault of a module's tables of built-in classes, or null: the kinds of values', none or one for each kind,
    /// each -1 or a class; and the runtime errors', each a class, with a code (section 3.7).
    /// </summary>
    /// <summary>
    /// A program's files (section 3.9): the program's first, without a function of its own, nor parameters; each other's
    /// an <c>async</c> function taking one parameter, its parameters' values, if it has some, else none; every export
    /// and parameter named. Standard modules may be preinitialized or supply a compiled initializer.
    /// </summary>
    public static string? CheckUnits(IReadOnlyList<WebLingoUnitInfo>? units, Func<int, int, bool> isUnitFunction)
    {
        if (units is null) return "The module has no table of files.";
        for (var i = 0; i < units.Count; i++)
        {
            var unit = units[i];
            if (unit is null || string.IsNullOrEmpty(unit.Name) || unit.Exports is null) return $"File {i} is missing or has no name.";
            var standard = unit.Name.StartsWith("std:", StringComparison.Ordinal) || unit.IsNative;
            if (unit.Parameters is null || ((i == 0 || standard) && unit.Parameters.Count > 0))
            {
                return $"File {i} ('{unit.Name}') has parameters it cannot be given.";
            }
            foreach (var parameter in unit.Parameters)
            {
                if (parameter is null || string.IsNullOrEmpty(parameter.Name)) return $"File {i} ('{unit.Name}') has a parameter without a name.";
            }
            // A native module's may have a function, which makes its instance when it is first imported as a value (the owner's
            // request, 22 November 2026, "A Native Module's Named Imports Bound Directly", step 2), or none, made where the
            // program begins.
            var hasInitializer = unit.Function != -1;
            if (i == 0 ? hasInitializer
                : hasInitializer ? !isUnitFunction(unit.Function, unit.Parameters.Count > 0 ? 1 : 0) : !standard)
            {
                return $"File {i} ('{unit.Name}'): its function, {unit.Function}, is not one that runs a file.";
            }
            foreach (var name in unit.Exports)
            {
                if (string.IsNullOrEmpty(name)) return $"File {i} ('{unit.Name}') exports a name that is empty.";
            }
        }
        return null;
    }

    public static string? CheckRoles(int classCount, IReadOnlyList<int>? valueClasses, IReadOnlyList<WebLingoErrorClass>? errorClasses)
    {
        if (valueClasses is null || errorClasses is null) return "The module has no tables of built-in classes.";
        // One for each kind; a module compiled before bytes, or dates (section 3.2), which ends with Iterator, still loads.
        if (valueClasses.Count != 0 && valueClasses.Count is < (int)WebLingoValueClass.Iterator + 1 or > (int)WebLingoValueClass.Html + 1)
        {
            return $"The module has {valueClasses.Count} classes of values, not one for each kind.";
        }
        foreach (var index in valueClasses)
        {
            if (index < -1 || index >= classCount) return $"A class of values, {index}, is not -1 or one of its classes.";
        }
        foreach (var (code, index) in errorClasses)
        {
            if (string.IsNullOrEmpty(code) || index < 0 || index >= classCount)
            {
                return $"A runtime error's class, {index}, is not one of its classes, or has no code.";
            }
        }
        return null;
    }

    /// <summary>
    /// The functions of a class: its constructor, if it has one, then its methods, then its static methods. A list, not an iterator, whose
    /// generated code would use <c>System.Environment</c>, which the portable core does not.
    /// </summary>
    public static List<int> Functions(WebLingoClassInfo info)
    {
        var functions = new List<int>();
        if (info.Constructor != -1) functions.Add(info.Constructor);
        foreach (var method in info.Methods) functions.Add(method.Function);
        foreach (var method in info.StaticMethods) functions.Add(method.Function);
        return functions;
    }
}
