using System.Reflection;

namespace System.Runtime.CompilerServices;

/// <summary>
/// What the compiler calls to slice an array with a range (<c>array[1..^1]</c>), which netstandard2.0's RuntimeHelpers
/// lacks. Declared here, this class stands for the framework's RuntimeHelpers within PdfOmnibus, so what else
/// PdfOmnibus uses of it is here too.
/// </summary>
internal static class RuntimeHelpers
{
    // The framework's RuntimeHelpers.GetHashCode: the hash an object has whatever its GetHashCode says. This class hides
    // the framework's from PdfOmnibus's code, so it is reached by name.
    private static readonly Func<object?, int> IdentityHash = (Func<object?, int>)typeof(object).Assembly
        .GetType("System.Runtime.CompilerServices.RuntimeHelpers", throwOnError: true)!
        .GetMethod("GetHashCode", BindingFlags.Public | BindingFlags.Static, null, [typeof(object)], null)!
        .CreateDelegate(typeof(Func<object?, int>));

    public static T[] GetSubArray<T>(T[] array, Range range)
    {
        (int offset, int length) = range.GetOffsetAndLength(array.Length);
        var result = new T[length];
        Array.Copy(array, offset, result, 0, length);
        return result;
    }

    public static int GetHashCode(object? value) => IdentityHash(value);
}
