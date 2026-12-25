using ExternalLib.Reached;

namespace ExternalUser.Reached
{
    // Reaches the members of ExternalLib's Valve and BallValve by other names than their own: ITap's
    // members through the interface, and through BallValve Valve's Turn(), which it overrides, and
    // Valve's Release() and Reset(int), which it inherits. Open alone is also called on Valve itself.
    public class Plumber
    {
        public BallValve Make() => new BallValve();

        public int Test(ITap tap)
        {
            tap.Open();
            tap.Close();
            return tap.Flow;
        }

        public void Start(Valve valve) => valve.Open();

        public void Work(BallValve valve)
        {
            valve.Turn();
            valve.Release();
            BallValve.Reset(1);
        }

        public void Lock(LockedValve valve) => valve.Open(2);

        public Drainpipe Dispose(System.IDisposable pipe)
        {
            pipe.Dispose();
            return new Drainpipe();
        }

        public Mapper Map(IMapper mapper)
        {
            mapper.Map<int>("1");
            return new Mapper();
        }

        public string Read(ILabeled label) => label.Text;

        public Joint Fit(ISlot<string> slot, IFeed<object> feed)
        {
            slot.Fit(feed.Next().ToString());
            return new Joint();
        }
    }

    [Label(Text = "own")]
    public class OwnRack : Rack<string>
    {
        protected override void Insert(string item) => base.Insert(item);

        public NameRack Other() => new NameRack();
    }
}
