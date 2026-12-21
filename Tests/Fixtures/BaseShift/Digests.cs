namespace BaseShift.Digests
{
    // BaseShift2 compiles this file with SHIFTED defined. Outer keeps its code and its nested
    // class Inner changes one value; Quoted changes only the bracketed part of a string, which
    // reads like the library a type is named with. UsesMovedPoint and Unchanged keep their
    // code, and UsesMovedPoint takes MovedLib.Point from MovedLib here and from MovedLib2 in the
    // twin.

    public class Unchanged
    {
        public int Twice(int value) => value * 2;
    }

    public class Outer
    {
        public int Same() => 1;

        public class Inner
        {
#if SHIFTED
            public int Value() => 2;
#else
            public int Value() => 1;
#endif
        }
    }

    public class UsesMovedPoint
    {
        public int Read(MovedLib.Point point) => point.X;

        public MovedLib.Point Make(int x) => new MovedLib.Point { X = x };
    }

    public class Quoted
    {
#if SHIFTED
        public string Text() => "[MovedLib2]MovedLib.Point";
#else
        public string Text() => "[MovedLib]MovedLib.Point";
#endif
    }
}
