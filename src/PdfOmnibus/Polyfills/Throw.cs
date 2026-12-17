using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Runtime.CompilerServices;

namespace System;

/// <summary>
/// The argument checks .NET 6 to 8 added as static methods of the exceptions, for the netstandard2.0 build,
/// with .NET's messages.
/// </summary>
internal static class ThrowPolyfills
{
    extension(ArgumentNullException)
    {
        public static void ThrowIfNull([NotNull] object? argument, [CallerArgumentExpression(nameof(argument))] string? paramName = null)
        {
            if (argument is null)
            {
                throw new ArgumentNullException(paramName);
            }
        }
    }

    extension(ArgumentException)
    {
        public static void ThrowIfNullOrEmpty([NotNull] string? argument, [CallerArgumentExpression(nameof(argument))] string? paramName = null)
        {
            ArgumentNullException.ThrowIfNull(argument, paramName);
            if (argument.Length == 0)
            {
                throw new ArgumentException("The value cannot be an empty string.", paramName);
            }
        }

        public static void ThrowIfNullOrWhiteSpace([NotNull] string? argument, [CallerArgumentExpression(nameof(argument))] string? paramName = null)
        {
            ArgumentNullException.ThrowIfNull(argument, paramName);
            if (string.IsNullOrWhiteSpace(argument))
            {
                throw new ArgumentException("The value cannot be an empty string or composed entirely of whitespace.", paramName);
            }
        }
    }

    extension(ArgumentOutOfRangeException)
    {
        public static void ThrowIfNegative(int value, [CallerArgumentExpression(nameof(value))] string? paramName = null) { if (value < 0) { Fail(value, paramName, "a non-negative value"); } }

        public static void ThrowIfNegative(long value, [CallerArgumentExpression(nameof(value))] string? paramName = null) { if (value < 0) { Fail(value, paramName, "a non-negative value"); } }

        public static void ThrowIfNegative(double value, [CallerArgumentExpression(nameof(value))] string? paramName = null) { if (value < 0) { Fail(value, paramName, "a non-negative value"); } }

        public static void ThrowIfNegativeOrZero(int value, [CallerArgumentExpression(nameof(value))] string? paramName = null) { if (value <= 0) { Fail(value, paramName, "a non-negative and non-zero value"); } }

        public static void ThrowIfNegativeOrZero(long value, [CallerArgumentExpression(nameof(value))] string? paramName = null) { if (value <= 0) { Fail(value, paramName, "a non-negative and non-zero value"); } }

        public static void ThrowIfNegativeOrZero(double value, [CallerArgumentExpression(nameof(value))] string? paramName = null) { if (value <= 0) { Fail(value, paramName, "a non-negative and non-zero value"); } }

        public static void ThrowIfZero(int value, [CallerArgumentExpression(nameof(value))] string? paramName = null) { if (value == 0) { Fail(value, paramName, "a non-zero value"); } }

        public static void ThrowIfZero(double value, [CallerArgumentExpression(nameof(value))] string? paramName = null) { if (value == 0) { Fail(value, paramName, "a non-zero value"); } }

        public static void ThrowIfGreaterThan(int value, int other, [CallerArgumentExpression(nameof(value))] string? paramName = null) { if (value > other) { Fail(value, paramName, $"less than or equal to '{other}'"); } }

        public static void ThrowIfGreaterThan(long value, long other, [CallerArgumentExpression(nameof(value))] string? paramName = null) { if (value > other) { Fail(value, paramName, $"less than or equal to '{other}'"); } }

        public static void ThrowIfGreaterThan(double value, double other, [CallerArgumentExpression(nameof(value))] string? paramName = null) { if (value > other) { Fail(value, paramName, $"less than or equal to '{Text(other)}'"); } }

        public static void ThrowIfGreaterThanOrEqual(int value, int other, [CallerArgumentExpression(nameof(value))] string? paramName = null) { if (value >= other) { Fail(value, paramName, $"less than '{other}'"); } }

        public static void ThrowIfGreaterThanOrEqual(long value, long other, [CallerArgumentExpression(nameof(value))] string? paramName = null) { if (value >= other) { Fail(value, paramName, $"less than '{other}'"); } }

        public static void ThrowIfGreaterThanOrEqual(double value, double other, [CallerArgumentExpression(nameof(value))] string? paramName = null) { if (value >= other) { Fail(value, paramName, $"less than '{Text(other)}'"); } }

        public static void ThrowIfLessThan(int value, int other, [CallerArgumentExpression(nameof(value))] string? paramName = null) { if (value < other) { Fail(value, paramName, $"greater than or equal to '{other}'"); } }

        public static void ThrowIfLessThan(long value, long other, [CallerArgumentExpression(nameof(value))] string? paramName = null) { if (value < other) { Fail(value, paramName, $"greater than or equal to '{other}'"); } }

        public static void ThrowIfLessThan(double value, double other, [CallerArgumentExpression(nameof(value))] string? paramName = null) { if (value < other) { Fail(value, paramName, $"greater than or equal to '{Text(other)}'"); } }

        public static void ThrowIfLessThanOrEqual(int value, int other, [CallerArgumentExpression(nameof(value))] string? paramName = null) { if (value <= other) { Fail(value, paramName, $"greater than '{other}'"); } }

        public static void ThrowIfLessThanOrEqual(double value, double other, [CallerArgumentExpression(nameof(value))] string? paramName = null) { if (value <= other) { Fail(value, paramName, $"greater than '{Text(other)}'"); } }

        public static void ThrowIfEqual(int value, int other, [CallerArgumentExpression(nameof(value))] string? paramName = null) { if (value == other) { Fail(value, paramName, $"not equal to '{other}'"); } }
    }

    extension(ObjectDisposedException)
    {
        public static void ThrowIf([DoesNotReturnIf(true)] bool condition, object instance)
        {
            if (condition)
            {
                throw new ObjectDisposedException(instance?.GetType().FullName);
            }
        }
    }

    // The message only when the check fails: the checks run in loops over every character of a text.
    [DoesNotReturn]
    private static void Fail(object value, string? paramName, string must) =>
        throw new ArgumentOutOfRangeException(paramName, value, $"{paramName} ('{(value is double d ? Text(d) : value)}') must be {must}.");

    private static string Text(double value) => value.ToString("R", CultureInfo.InvariantCulture);
}
