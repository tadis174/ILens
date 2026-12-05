namespace InterfaceShapes.BackingFields;

// Auto-properties whose backing fields code outside their accessors writes, for the tests on the
// fields the compiler adds for them: the constructor writes Label's field, which C# writes as the
// property, and Size's initial value, the static constructor Count's, and Holder<T>'s constructor
// Value's in its generic class. Level, written with the field keyword, reads and writes its own
// field inside its accessors, Width's private setter and Read go through the accessors,
// Doubled is read-only without a backing field, Sink is write-only with one, which its
// setter alone writes with the field keyword and Drain sets, and Lazy's getter reads its own
// field inside a lambda.
public class Box
{
    public int Size { get; set; } = 5;

    public string Label { get; }

    public static int Count { get; } = 3;

    public int Level { get => field; set => field = value * 2; }

    public int Width { get; private set; }

    public int Doubled => Size * 2;

    public int Sink { set => field = value; }

    public int Lazy { get => Compute(() => field + 1); }

    public Box(string label)
    {
        Label = label;
        Width = 1;
    }

    public int Read() => Size + Label.Length + Level + Width;

    public void Drain() => Sink = 0;

    private static int Compute(System.Func<int> read) => read();
}

public class Holder<T>
{
    public T Value { get; }

    public Holder(T value)
    {
        Value = value;
    }
}

// A get-only auto-property that implements an interface member, which only its class's
// constructor sets.
public interface ITagged
{
    string Tag { get; }
}

public class Tagged : ITagged
{
    public string Tag { get; }

    public Tagged(string tag)
    {
        Tag = tag;
    }
}
