namespace ExternalLib.Inherited
{
    /// <summary>
    /// A virtual method and a property that is not virtual, both of which a class of another
    /// assembly inherits and binds an interface of its own to.
    /// </summary>
    public class Sensor
    {
        public virtual int Level() => 0;
        public int Peak => 0;
    }

    /// <summary>
    /// A class that declares nothing and inherits Sensor's members, which code of another
    /// assembly names by Sensor where it uses them through this class.
    /// </summary>
    public class DepthSensor : Sensor
    {
    }

    /// <summary>
    /// Gap on three levels: Caliper introduces it, Vernier overrides it and declares an overload of
    /// its own, and FineVernier declares nothing, so a call through FineVernier names Caliper's
    /// Gap() or Vernier's Gap(int). Micrometer and Comparator override Gap() and declare Gap(int)
    /// themselves, in the two orders.
    /// </summary>
    public class Caliper
    {
        public virtual int Gap() => 0;
    }

    public class Vernier : Caliper
    {
        public override int Gap() => 1;
        public int Gap(int scale) => scale;
    }

    public class FineVernier : Vernier
    {
    }

    public class Micrometer : Caliper
    {
        public override int Gap() => 2;
        public int Gap(int scale) => scale;
    }

    public class Comparator : Caliper
    {
        public int Gap(int scale) => scale;
        public override int Gap() => 3;
    }

    /// <summary>
    /// Twirl on three levels: Spindle declares it public, Chuck an internal overload that code of
    /// another assembly cannot name, and Lathe nothing, so a call through Lathe names Spindle's.
    /// </summary>
    public class Spindle
    {
        public void Twirl() { }
    }

    public class Chuck : Spindle
    {
        internal void Twirl(int turns) { }
    }

    public class Lathe : Chuck
    {
    }

    /// <summary>
    /// A class whose one constructor is internal, over Spindle, whose constructor is public. Code
    /// of another assembly can call neither through Collet, since a class does not inherit the
    /// constructors of its base class.
    /// </summary>
    public class Collet : Spindle
    {
        internal Collet() { }
    }

    /// <summary>
    /// Fit on two levels, which a hint of (int) fits loosely on Nut and exactly on Bolt. A call
    /// through Washer cast to Bolt names Bolt's Fit(int), and one without the cast Nut's Fit(int?),
    /// which C# prefers as the method of the nearer class that takes the argument.
    /// </summary>
    public class Bolt
    {
        public int Fit(int size) => size;
    }

    public class Nut : Bolt
    {
        public int Fit(int? size) => size ?? 0;
    }

    public class Washer : Nut
    {
    }

    /// <summary>
    /// Reach, which two interfaces that do not derive from one another declare, so that C# finds
    /// it ambiguous through IFrontBack.
    /// </summary>
    public interface IFront
    {
        int Reach { get; }
    }

    public interface IBack
    {
        int Reach { get; }
    }

    public interface IFrontBack : IFront, IBack
    {
    }

    /// <summary>
    /// Grip on Clamp without type parameters and as a generic method of two parameters, and Vise,
    /// which declares nothing, so a call vise.Grip(1, 2) names Clamp's Grip&lt;T&gt;(T, T).
    /// </summary>
    public class Clamp
    {
        public int Grip(string part) => 0;

        public int Grip<T>(T first, T second) => 0;
    }

    public class Vise : Clamp
    {
    }

    /// <summary>
    /// A class whose only Equals is generic, and Bevel, which declares nothing, so a call
    /// bevel.Equals(1) names Protractor's Equals&lt;T&gt;(T), which C# binds before object's Equals.
    /// </summary>
    public class Protractor
    {
        public bool Equals<T>(T other) => false;
    }

    public class Bevel : Protractor
    {
    }

    /// <summary>
    /// A class whose one constructor takes a string, over Spindle, whose constructor takes nothing.
    /// </summary>
    public class Sleeve : Spindle
    {
        public Sleeve(string part)
        {
        }
    }

    /// <summary>
    /// Hang on a generic class, and CoatHanger over it, which declares nothing, so CoatHanger
    /// inherits Hang from a type that code creating a CoatHanger does not name; and a class of
    /// the same name without type parameters, which code can name beside it.
    /// </summary>
    public class Hanger
    {
    }

    public class Hanger<T>
    {
        public void Hang(T item) { }
    }

    public class CoatHanger : Hanger<string>
    {
    }
}
