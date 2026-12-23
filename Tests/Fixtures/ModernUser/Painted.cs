using System;
using System.Collections.Generic;
using ExternalLib;
using ModernUser.Painting;

// An attribute given a value of an enum another assembly defines, on everything an attribute can
// sit on, twice on some of them, with the arguments in every form beside it.
[assembly: Paint(Coat.Satin, typeof(Fresco))]
[module: Paint(Coat.Gloss)]

namespace ModernUser.Painting
{
    [AttributeUsage(AttributeTargets.All, AllowMultiple = true)]
    public sealed class PaintAttribute : Attribute
    {
        public PaintAttribute(Coat coat) { }
        public PaintAttribute(Coat coat, Type about) { }
        public PaintAttribute(params Coat[] coats) { }
        public PaintAttribute(Coat coat, object any) { }

        public Coat Under { get; set; }
        public object Any { get; set; }
        public Type[] Types { get; set; }
        public string Text { get; set; }
        public double Weight;
    }

    [Paint(Coat.Satin)]
    [Paint(Coat.Gloss)]
    [Obsolete("between")]
    [Paint(Coat.Matte, typeof(Dictionary<string, Fresco>))]
    public class Fresco
    {
        [Paint(Coat.Satin)]
        public int Field;

        [Paint(Coat.Satin)]
        [field: Paint(Coat.Gloss)]
        public int Automatic { get; [param: Paint(Coat.Matte)] set; }

        public int Accessors
        {
            [Paint(Coat.Satin)]
            [return: Paint(Coat.Gloss)]
            get => Field;
            [Paint(Coat.Gloss)]
            set => Field = value;
        }

        [Paint(Coat.Satin)]
        public int this[[Paint(Coat.Gloss)] int index, [Paint(Coat.Satin)] int other] => index + other;

        [Paint(Coat.Satin)]
        [method: Paint(Coat.Gloss)]
        [field: Paint(Coat.Matte)]
        public event EventHandler Happened;

        [Paint(Coat.Satin)]
        public event EventHandler Written
        {
            [Paint(Coat.Gloss)]
            add => Happened += value;
            remove => Happened -= value;
        }

        [Paint(Coat.Satin)]
        public Fresco([Paint(Coat.Gloss)] int first, int second) => Field = first + second;

        [Paint(Coat.Satin)]
        [return: Paint(Coat.Gloss)]
        public int Method<[Paint(Coat.Matte)] TFirst, [Paint(Coat.Satin)] TSecond>(
            int plain, [Paint(Coat.Gloss)] ref int painted) => plain + painted;

        [Paint(Coat.Satin)]
        public static Fresco operator +([Paint(Coat.Gloss)] Fresco one, Fresco other) => one;

        public Func<int, int> Lambda() => [Paint(Coat.Satin)] [return: Paint(Coat.Gloss)] ([Paint(Coat.Matte)] int value) => value;

        public int Local<TOuter>(int start)
        {
            return Inner<int>(start) + Inner<string>(2);

            [Paint(Coat.Satin)]
            int Inner<[Paint(Coat.Gloss)] TInner>([Paint(Coat.Matte)] int value) => value + start;
        }
    }

    public class Around<[Paint(Coat.Satin)] TOuter>
    {
        public class Nested<[Paint(Coat.Gloss)] TInner> { }
    }

    [Paint(Coat.Satin)]
    [return: Paint(Coat.Gloss)]
    public delegate int Painter<[Paint(Coat.Matte)] T>(int plain, [Paint(Coat.Satin)] T painted);

    [Paint(Coat.Satin)]
    public enum Palette
    {
        Plain,
        [Paint(Coat.Gloss)]
        Painted,
    }

    [Paint(Coat.Satin)]
    public record Swatch([Paint(Coat.Gloss)] int Plain, [property: Paint(Coat.Satin)][field: Paint(Coat.Matte)] int Other);

    public static class Brushes
    {
        extension([Paint(Coat.Satin)] Fresco fresco)
        {
            [Paint(Coat.Gloss)]
            public int Sweep([Paint(Coat.Satin)] int times) => fresco.Field * times;
        }
    }

#nullable enable
    // An attribute class whose constructor's parameters may be null, which its arguments' types
    // do not say.
    public sealed class LinedAttribute : Attribute
    {
        public LinedAttribute(string? text, Coat coat, object?[]? any, Type?[]? types) { }
    }
#nullable restore

    public class Forms
    {
        [Lined(null, Coat.Gloss, new object[] { "one", null }, new[] { typeof(int), null })]
        public void Nullable() { }

        [Paint(new[] { Coat.Satin, Coat.Gloss })]
        public void Many() { }

        [Paint((Coat[])null)]
        public void NullArray() { }

        [Paint(Coat.Satin, (object)Coat.Gloss)]
        public void AsObject() { }

        [Paint(Coat.Satin, (Type)null)]
        public void NullType() { }

        [Paint(Coat.Satin, Under = Coat.Gloss, Text = "a \"b\"", Weight = 1.5)]
        public void Named() { }

        [Paint(Coat.Satin, Any = new object[] { 1, "two", null, 'c', typeof(Fresco), Coat.Gloss, 5L, true })]
        public void ObjectArray() { }

        [Paint(Coat.Satin, Types = new[] { typeof(Fresco), null, typeof(int[]), typeof(Around<>.Nested<>) })]
        public void TypeArray() { }

        [Paint(Coat.Satin, Any = Palette.Painted, Text = null)]
        public void OwnEnum() { }
    }
}
