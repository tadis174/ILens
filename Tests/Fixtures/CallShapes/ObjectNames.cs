namespace CallShapes.ObjectNames
{
    // A class that declares nothing named like a member of System.Object, beside extension methods
    // named ToString and Equals. C# binds gadget.ToString() and a.Equals(b) to object's methods,
    // which fit the calls, and gadget.ToString("x") to the extension method, where object's
    // ToString does not fit.
    public class Gadget
    {
    }

    public static class GadgetExtensions
    {
        public static string ToString(this Gadget gadget, string format) => format;

        public static bool Equals(this Gadget gadget, Gadget other) => false;
    }

    public static class GadgetCallers
    {
        public static string Plain(Gadget gadget) => gadget.ToString();

        public static string Formatted(Gadget gadget) => gadget.ToString("x");

        public static bool Same(Gadget a, Gadget b) => a.Equals(b);
    }

    // The same through List<int>, a type of another library that declares nothing named ToString:
    // C# binds list.ToString() to object's method and list.ToString("x") to the extension method.
    public static class ListExtensions
    {
        public static string ToString(this System.Collections.Generic.List<int> list, string format) => format;
    }

    public static class ListCallers
    {
        public static string Plain(System.Collections.Generic.List<int> list) => list.ToString();

        public static string Formatted(System.Collections.Generic.List<int> list) => list.ToString("x");
    }

    // A class that implements Equals and GetHashCode of IEqualityComparer<Tally> explicitly alone:
    // C# binds tally.GetHashCode() and tally.Equals(other) to object's methods, and reaches the
    // explicit implementations only through the interface.
    public class Tally : System.Collections.Generic.IEqualityComparer<Tally>
    {
        bool System.Collections.Generic.IEqualityComparer<Tally>.Equals(Tally x, Tally y) => ReferenceEquals(x, y);

        int System.Collections.Generic.IEqualityComparer<Tally>.GetHashCode(Tally obj) => 0;
    }

    // A class whose only Equals is generic: C# binds matcher.Equals(1) to Equals<T>(T), which the
    // class declares, before object's Equals, so the plain name means it.
    public class Matcher
    {
        public bool Equals<T>(T other) => false;
    }

    public static class MatcherCallers
    {
        public static bool Same(Matcher matcher) => matcher.Equals(1);
    }
}
