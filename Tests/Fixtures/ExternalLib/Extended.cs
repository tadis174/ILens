namespace ExternalLib.Extended
{
    // ExternalUser's Extended.cs declares extension methods for Kettle, its base class Appliance
    // and its interface IVessel, some of them named like a member of Kettle: a method that takes
    // other parameters, a property, a public static method and a private method.

    public interface IVessel
    {
        int Volume { get; }
    }

    public class Appliance
    {
        public void Plug() { }
    }

    public class Kettle : Appliance, IVessel
    {
        public int Volume => 1;

        public bool Hot { get; set; }

        public void Pour(int cups) { }

        public static void Reset() { }

        private void Descale() { }
    }

    // Has the extension methods for Kettle through its base class.
    public class TravelKettle : Kettle { }

    // ExternalUser declares extension methods Chill and Shake for it, and of these methods calls
    // Shake(string) alone.
    public class Thermos
    {
        public void Chill(int hours) { }

        public void Shake(string rhythm) { }

        public void Shake(int times) { }
    }

    // Each class declares overloads of Seal, of which ExternalUser calls Seal(string) of Flask and
    // Seal(int) of PocketFlask. Of Flask's Fill it calls Fill<T>(T) and Fill(string, int), and of its
    // ToString the one that takes a string.
    public class Flask
    {
        public void Seal(string mark) { }

        public void Seal(char mark) { }

        public void Fill<T>(T drink) { }

        public void Fill<T>(T drink, int cups) { }

        public void Fill(string drink, int cups) { }

        public override string ToString() => "flask";

        public string ToString(string unit) => unit;
    }

    public class PocketFlask : Flask
    {
        public PocketFlask() { }

        public PocketFlask(int size) { }

        public void Seal(int turns) { }
    }
}
