namespace ExternalLib.Reached
{
    /// <summary>
    /// Valve implements ITap, Close explicitly and the others by name. ExternalUser names Open,
    /// Close and Flow's getter on ITap, and neither Drain nor Flow's setter.
    /// </summary>
    public interface ITap
    {
        void Open();
        void Close();
        void Drain();
        int Flow { get; set; }
    }

    public class Valve : ITap
    {
        public void Open() { }
        void ITap.Close() { }
        public void Drain() { }
        public int Flow { get; set; }
        public virtual void Turn() { }
        public void Release() { }
        public static void Reset(int count) { }
    }

    /// <summary>
    /// Overrides Turn, which a call names on Valve, and declares an overload of Release beside the
    /// one it inherits, and of the static Reset.
    /// </summary>
    public class BallValve : Valve
    {
        public override void Turn() { }
        public void Release(bool slowly) { }
        public static void Reset(string mark) { }
    }

    /// <summary>
    /// Hides Valve's Open(), which implements ITap's for a LockedValve all the same, and declares
    /// Open(int) beside it, which ExternalUser calls.
    /// </summary>
    public class LockedValve : Valve
    {
        public new void Open() { }
        public void Open(int turns) { }
    }

    /// <summary>
    /// The usual shape of a class to dispose: an ordinary Dispose(bool) beside an explicit
    /// implementation of IDisposable's Dispose(), through which code disposes it.
    /// </summary>
    public class Drainpipe : System.IDisposable
    {
        protected virtual void Dispose(bool disposing) { }
        void System.IDisposable.Dispose() { }
    }

    /// <summary>
    /// Overrides Insert(T) of a generic base class as Insert(string).
    /// </summary>
    public class Rack<T>
    {
        protected virtual void Insert(T item) { }
    }

    public class NameRack : Rack<string>
    {
        protected override void Insert(string item) { }
    }

    /// <summary>
    /// A generic method implemented explicitly.
    /// </summary>
    public interface IMapper
    {
        T Map<T>(object from);
    }

    public class Mapper : IMapper
    {
        T IMapper.Map<T>(object from) => default(T);
    }

    /// <summary>
    /// An attribute whose property ExternalUser sets by name and reads through ILabeled alone.
    /// </summary>
    public interface ILabeled
    {
        string Text { get; }
    }

    public class LabelAttribute : System.Attribute, ILabeled
    {
        public string Text { get; set; }
    }

    /// <summary>
    /// Implements ISlot for int and for string, of which ExternalUser names the one for string, and
    /// IFeed, whose type parameter is covariant, for string, which ExternalUser names for object.
    /// </summary>
    public interface ISlot<T>
    {
        void Fit(T part);
    }

    public interface IFeed<out T>
    {
        T Next();
    }

    public class Joint : ISlot<int>, ISlot<string>, IFeed<string>
    {
        public void Fit(int part) { }
        public void Fit(string part) { }
        public string Next() => "";
    }
}
