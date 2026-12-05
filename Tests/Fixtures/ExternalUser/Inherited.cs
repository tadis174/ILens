namespace ExternalUser.Inherited
{
    public interface IReading
    {
        int Level();
        int Peak { get; }
    }

    // Lists IReading and declares nothing. Level is bound to Sensor's method as it stands, since
    // that is virtual. Peak is not, so the compiler adds a method to Probe that implements
    // IReading's getter and passes the call on.
    public class Probe : ExternalLib.Inherited.Sensor, IReading
    {
    }

    // Uses Sensor's members through ExternalLib's DepthSensor, which declares none of them, so the
    // calls name Sensor.
    public static class DepthReader
    {
        public static int Read(ExternalLib.Inherited.DepthSensor sensor) => sensor.Peak + sensor.Level();
    }

    // Calls through ExternalLib's types that inherit a name or declare it themselves. C# names
    // the declaration an override fills, so FineVernier's Gap() and the overrides of Micrometer
    // and Comparator are calls of Caliper.Gap(), FineVernier's Gap(int) one of Vernier.Gap(int),
    // and Lathe's Twirl() one of Spindle.Twirl(), past Chuck's internal overload. IFrontBack's
    // Reach is read through each interface that declares it.
    public static class GapReader
    {
        public static int Fine(ExternalLib.Inherited.FineVernier vernier) => vernier.Gap() + vernier.Gap(2);

        public static int Micro(ExternalLib.Inherited.Micrometer micrometer) => micrometer.Gap();

        public static int Compare(ExternalLib.Inherited.Comparator comparator) => comparator.Gap();

        public static void Turn(ExternalLib.Inherited.Lathe lathe) => lathe.Twirl();

        public static int Reach(ExternalLib.Inherited.IFrontBack both) =>
            ((ExternalLib.Inherited.IFront)both).Reach + ((ExternalLib.Inherited.IBack)both).Reach;
    }

    // Names Collet, whose constructor is internal, and calls Fit through Washer: cast to Bolt,
    // which names Bolt.Fit(int), and without the cast, which names Nut.Fit(int?).
    public static class FitReader
    {
        public static ExternalLib.Inherited.Collet Hold(ExternalLib.Inherited.Collet collet) => collet;

        public static int Tighten(ExternalLib.Inherited.Washer washer) =>
            ((ExternalLib.Inherited.Bolt)washer).Fit(1) + washer.Fit(2);
    }

    // An interface of this assembly over two interfaces of ExternalLib, neither of which a server
    // that does not hold ExternalLib reads.
    public interface IOwnFrontBack : ExternalLib.Inherited.IFront, ExternalLib.Inherited.IBack
    {
    }

    // Calls through ExternalLib's Vise and Bevel, which declare nothing: vise.Grip(1, 2) names
    // Clamp's generic Grip<T>(T, T), and bevel.Equals(1) Protractor's Equals<T>(T). Make names Sleeve.
    public static class GripReader
    {
        public static int Hold(ExternalLib.Inherited.Vise vise) => vise.Grip(1, 2);

        public static bool Read(ExternalLib.Inherited.Bevel bevel) => bevel.Equals(1);

        public static ExternalLib.Inherited.Sleeve Make() => new ExternalLib.Inherited.Sleeve("x");
    }

    // Creates a CoatHanger and a Hanger, the class without type parameters, and calls nothing on
    // them, so this assembly names their constructors and no member or type of Hanger<T>, which
    // declares the Hang CoatHanger inherits.
    public static class HangerMaker
    {
        public static ExternalLib.Inherited.CoatHanger Make() => new ExternalLib.Inherited.CoatHanger();

        public static ExternalLib.Inherited.Hanger MakePlain() => new ExternalLib.Inherited.Hanger();
    }
}
