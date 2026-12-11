using System;
using System.Collections.Generic;

namespace ModernUser
{
    /// <summary>
    /// Extension methods for spans, which C# 14 code calls on an array, as SpanUsers.Use does: an
    /// array of one dimension converts to Span&lt;T&gt; of its element and to ReadOnlySpan&lt;T&gt;
    /// of a type its element converts to by identity or reference. Joined is for arrays of a
    /// reference type alone, since an int converts to object by boxing, Stamp for object[] alone,
    /// since Span&lt;T&gt; takes its element as it is, and Checksum for byte[] alone; none of them
    /// is for an array of two dimensions. Peek takes its span by in, which C# 14 converts an
    /// int[] to, and Read by ref, which it converts no array to. C# 14 converts a string to a
    /// ReadOnlySpan&lt;char&gt; and a span to a read-only span as well: Trimmed is for a string
    /// and for a Span&lt;char&gt;, Weigh for a string with its type argument written, and Tally,
    /// which takes its span by ref, for neither. The second Paint is for a read-only span of char,
    /// which C# takes for a Span&lt;char&gt; only where the first does not fit. Initial is for a
    /// sequence of char and for a read-only span of char, and C# 14 takes the second for a
    /// string, whose interfaces include the sequence. The array tests read them.
    /// </summary>
    public static class SpanExtensions
    {
        public static int CountOf(this ReadOnlySpan<int> span, int value) => 0;
        public static void Paint<T>(this Span<T> span, T value) { }
        public static string Joined(this ReadOnlySpan<object> items) => "";
        public static int Checksum(this Span<byte> span) => 0;
        public static void Stamp(this Span<object> span) { }
        public static int Weigh<T>(this ReadOnlySpan<T> span) => 0;
        public static int Peek(this in ReadOnlySpan<int> span) => 0;
        public static int Read(this ref Span<byte> span) => 0;
        public static string Trimmed(this ReadOnlySpan<char> text) => "";
        public static int Tally(this ref ReadOnlySpan<char> text) => 0;
        public static void Paint(this ReadOnlySpan<char> text, string value) { }
        public static char Initial(this IEnumerable<char> text) => ' ';
        public static char Initial(this ReadOnlySpan<char> text) => ' ';
    }

    /// <summary>The calls C# 14 takes on arrays for the methods above.</summary>
    public static class SpanUsers
    {
        public static void Use(int[] ints, string[] strings, byte[] bytes, object[] objects)
        {
            ints.CountOf(1);
            ints.Paint(0);
            ints.Weigh();
            ints.Peek();
            strings.Paint("");
            strings.Joined();
            strings.Weigh();
            bytes.Checksum();
            bytes.Paint((byte)0);
            objects.Joined();
            objects.Stamp();
        }

        /// <summary>The calls C# 14 takes on a string and on a span.</summary>
        public static void UseText(string text, Span<char> letters, Span<int> numbers)
        {
            text.Trimmed();
            text.Initial();
            text.Weigh<char>();
            letters.Trimmed();
            numbers.CountOf(1);
        }
    }
}
