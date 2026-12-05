using System;

namespace InterfaceShapes.BaseInterfaces
{
    // Members a derived interface inherits from its base interfaces, for the lookup by name
    // through the derived interface: a property, a method and an event one level and two levels
    // down; a member a derived interface hides with new; a name two base interfaces declare that
    // do not derive from one another, which C# finds ambiguous, and methods of one name two such
    // interfaces declare, which it takes as overloads unless they share their signature; static
    // constructors, which an interface does not inherit; two constructions of one generic
    // interface; one member reached along two paths, which C# does not find ambiguous; and
    // overloads on two levels.
    public interface IOwnBase
    {
        int Size { get; }

        void Grow(int by);

        event EventHandler Changed;
    }

    public interface IOwnList : IOwnBase { }

    public interface IOwnDeep : IOwnList { }

    public interface IHide : IOwnBase
    {
        new int Size { get; }
    }

    public interface ILeft
    {
        int Value { get; }
    }

    public interface IRight
    {
        int Value { get; }
    }

    public interface IBoth : ILeft, IRight { }

    public interface IReadA
    {
        void Read(int count);
    }

    public interface IReadB
    {
        void Read(string text);
    }

    public interface IReadBoth : IReadA, IReadB { }

    // Methods of one signature that two unrelated interfaces declare, which no hint tells apart.
    public interface IWriteA
    {
        void Write(int value);
    }

    public interface IWriteB
    {
        void Write(int value);
    }

    public interface IWriteBoth : IWriteA, IWriteB { }

    // Two interfaces with a static constructor each, which an interface over both does not
    // inherit, since a constructor belongs to its own type.
    public interface IStartA
    {
        static int Start = 1;
    }

    public interface IStartB
    {
        static int Origin = 2;
    }

    public interface IStartBoth : IStartA, IStartB { }

    // Two constructions of one generic interface, whose members read alike as IConsume<T>
    // declares them.
    public interface IConsume<T>
    {
        void Consume(T item);
    }

    public interface IConsumeBoth : IConsume<int>, IConsume<string> { }

    public interface ITop
    {
        int Peak { get; }
    }

    public interface ISideA : ITop { }

    public interface ISideB : ITop { }

    public interface IDiamond : ISideA, ISideB { }

    public interface IPutBase
    {
        void Put(int value);
    }

    public interface IPutDerived : IPutBase
    {
        void Put(string value);
    }

    // An extension method named like the property IOwnList inherits: C# binds list.Size to the
    // property and list.Size() to the extension method.
    public static class OwnListExtensions
    {
        public static int Size(this IOwnList list) => 1;
    }

    // DeepSize reads the inherited property two levels down, HiddenSize the property IHide
    // declares, and PutBoth calls the overload of each level.
    public static class InterfaceCallers
    {
        public static int OwnSize(IOwnList list) => list.Size;

        public static int OwnSizeCall(IOwnList list) => list.Size();

        public static int DeepSize(IOwnDeep deep) => deep.Size;

        public static int HiddenSize(IHide hide) => hide.Size;

        public static int LeftValue(IBoth both) => ((ILeft)both).Value;

        public static int DiamondPeak(IDiamond diamond) => diamond.Peak;

        public static void PutBoth(IPutDerived put)
        {
            put.Put(1);
            put.Put("x");
        }
    }
}
