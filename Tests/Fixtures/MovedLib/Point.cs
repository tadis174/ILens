namespace MovedLib
{
    // A struct that BaseShift takes from the library MovedLib and BaseShift2 from MovedLib2, which
    // compiles this file under another assembly name, so that the code that uses it differs
    // between the twins only in the library its IL names before the type.
    public struct Point
    {
        public int X;
    }
}
