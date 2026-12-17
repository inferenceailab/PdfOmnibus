namespace System;

/// <summary>What .NET Core added to enums and arrays, and PdfOmnibus uses, for the netstandard2.0 build.</summary>
internal static class MiscPolyfills
{
    extension(Enum)
    {
        public static bool IsDefined<TEnum>(TEnum value)
            where TEnum : struct, Enum => Enum.IsDefined(typeof(TEnum), value);

        public static TEnum Parse<TEnum>(string value)
            where TEnum : struct, Enum => (TEnum)Enum.Parse(typeof(TEnum), value);

        public static TEnum Parse<TEnum>(string value, bool ignoreCase)
            where TEnum : struct, Enum => (TEnum)Enum.Parse(typeof(TEnum), value, ignoreCase);

        public static TEnum[] GetValues<TEnum>()
            where TEnum : struct, Enum => (TEnum[])Enum.GetValues(typeof(TEnum));

        public static string[] GetNames<TEnum>()
            where TEnum : struct, Enum => Enum.GetNames(typeof(TEnum));
    }

    extension(Array)
    {
        /// <summary>The most elements an array may have, as .NET has it.</summary>
        public static int MaxLength => 0x7FFFFFC7;

        public static void Fill<T>(T[] array, T value)
        {
            for (int i = 0; i < array.Length; i++)
            {
                array[i] = value;
            }
        }

        public static void Fill<T>(T[] array, T value, int startIndex, int count)
        {
            for (int i = startIndex; i < startIndex + count; i++)
            {
                array[i] = value;
            }
        }

        public static void Clear(Array array) => Array.Clear(array, 0, array.Length);
    }
}
