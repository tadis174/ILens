namespace FSharpOverrides

// A class's abstract members with a default. Each introduces its slot, which the F# compiler
// writes without the new-slot flag that the C# compiler sets.
type Shape() =
    abstract Area : int
    default _.Area = 1
    abstract Scale : int -> int
    default _.Scale(factor) = factor

// Overrides of those members, and of System.Object's ToString, which another assembly defines.
type Square() =
    inherit Shape()
    override _.Area = 4
    override _.Scale(factor) = factor * 2
    override _.ToString() = "square"

// An abstract member without a default, overridden by a class and by an object expression,
// whose property the F# compiler writes as a method without a property row.
[<AbstractClass>]
type Plain() =
    abstract Value : int

type Fixed() =
    inherit Plain()
    override _.Value = 2

// An override of a member that System.Exception introduces in another assembly.
type Fault() =
    inherit System.Exception()
    override _.Message = "fault"

// An interface a class implements.
type Resource() =
    interface System.IDisposable with
        member _.Dispose() = ()

module Use =
    let area (square: Square) = square.Area
    let scale (square: Square) = square.Scale 3
    let value (plain: Plain) = plain.Value
    let make () = { new Plain() with member _.Value = 3 }
    let text (square: Square) = square.ToString()

// An abstract property with a getter and a setter, which an object expression overrides with two
// methods without a property row. It stands after Use, so that the class F# names after make's
// line keeps its name.
[<AbstractClass>]
type Gauge() =
    abstract Level : int with get, set

module Reach =
    let gauge () =
        { new Gauge() with
            member _.Level
                with get () = 5
                and set (_: int) = () }
