#nullable enable
namespace ModernUser.Nullables
{
    /// <summary>
    /// A type parameter's nullable form beside a class's type parameter that the code marks T? as
    /// well, by its nullable annotation, as ICSharpCode.Decompiler's
    /// CollectionExtensions.WhereNotNull&lt;T&gt; declares its overloads. ILens writes the first
    /// Mark&lt;T&gt;(T) and the second Mark&lt;T&gt;(T?); Note has the annotated one alone.
    /// </summary>
    public class Marker
    {
        public void Mark<T>(T? value) where T : class { }

        public void Mark<T>(T? value) where T : struct { }

        public void Note<T>(T? value) where T : class { }
    }
}
