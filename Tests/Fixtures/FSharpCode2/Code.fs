namespace FSharpCode
// FSharpCode2: FSharpCode/Code.fs with these two lines more, viaChangedLambda calling inChangedLambda with
// x + 1, viaText returning "line@2" and Generic.viaRenumbering at the end of Generic.

open System
open System.Runtime.CompilerServices
open System.Threading.Tasks

// Each helper stands for a call in one shape of code that F# generates apart from the function it
// is written in. NoInlining keeps F# from copying a helper into its callers, which would leave no
// call behind.
module Shapes =

    [<MethodImpl(MethodImplOptions.NoInlining)>]
    let inLambda (x: int) = x + 1

    [<MethodImpl(MethodImplOptions.NoInlining)>]
    let inClosure (x: int) = x + 2

    [<MethodImpl(MethodImplOptions.NoInlining)>]
    let inInnerFunction (x: int) = x + 3

    [<MethodImpl(MethodImplOptions.NoInlining)>]
    let inSequence (x: int) = x + 4

    [<MethodImpl(MethodImplOptions.NoInlining)>]
    let inTask (x: int) = x + 5

    [<MethodImpl(MethodImplOptions.NoInlining)>]
    let inObjectExpression (x: int) = x + 6

    [<MethodImpl(MethodImplOptions.NoInlining)>]
    let inNestedLambda (x: int) = x + 7

    [<MethodImpl(MethodImplOptions.NoInlining)>]
    let inModuleValue (x: int) = x + 8

    [<MethodImpl(MethodImplOptions.NoInlining)>]
    let inWidgetLambda (x: int) = x + 9

    [<MethodImpl(MethodImplOptions.NoInlining)>]
    let inGaugeLambda (x: int) = x + 10

    [<MethodImpl(MethodImplOptions.NoInlining)>]
    let inChangedLambda (x: int) = x + 11

    let viaLambda (xs: int list) = xs |> List.map (fun x -> inLambda x)

    let viaClosure (xs: int list) (k: int) = xs |> List.map (fun x -> inClosure (x + k))

    // Recursive, so that F# lifts it out into a method of its own rather than copying it in.
    let viaInnerFunction (a: int) (b: int) =
        let rec inner x y = if x > 100 then 0 else inInnerFunction (x + y) + inner (x + 1) y
        inner a b + inner b a

    let viaSequence (n: int) = seq { for i in 1 .. n do yield inSequence i }

    let viaTask (n: int) =
        task {
            do! Task.Delay 1
            return inTask n
        }

    let viaObjectExpression () =
        { new IComparable with
            member _.CompareTo(o) = inObjectExpression (unbox<int> o) }

    let viaNestedLambda (xss: int list list) =
        xss |> List.map (fun xs -> xs |> List.map (fun x -> inNestedLambda x))

    let viaChangedLambda (xs: int list) = xs |> List.map (fun x -> inChangedLambda (x + 1))

    let initialized = inModuleValue 3

    // A string that reads like a name F# gives a line, which only FSharpCode2 changes.
    let viaText () = "line@2"

    // A class in the module: F# nests the class of its lambda in the module, not in the class.
    type Widget(k: int) =
        member _.Scale(xs: int list) = xs |> List.map (fun x -> inWidgetLambda (x * k))

// A class outside any module: F# nests the class of its lambda in the file's startup class.
type Gauge(k: int) =
    member _.Read(xs: int list) = xs |> List.map (fun x -> Shapes.inGaugeLambda (x * k))

// Rarer shapes: F# names a lambda's class after a primed name and after an active pattern, and
// lifts two inner functions written in a lambda that call each other out into the module.
module Corners =

    [<MethodImpl(MethodImplOptions.NoInlining)>]
    let inPrimedLambda (x: int) = x + 12

    [<MethodImpl(MethodImplOptions.NoInlining)>]
    let inPatternLambda (x: int) = x + 13

    [<MethodImpl(MethodImplOptions.NoInlining)>]
    let inPing (x: int) = x + 14

    [<MethodImpl(MethodImplOptions.NoInlining)>]
    let inPong (x: int) = x + 15

    let viaPrimed' (xs: int list) = xs |> List.map (fun x -> inPrimedLambda x)

    let (|Mapped|) (xs: int list) = xs |> List.map (fun x -> inPatternLambda x)

    let viaMutualInLambda (xs: int list) =
        xs |> List.map (fun a ->
            let rec ping x = if x > 100 then 0 else inPing x + pong (x + 1)
            and pong x = if x > 100 then 0 else inPong x + ping (x + 2)
            ping a)

// A generic inner function bound to two typed locals: F# makes it a class whose Specialize<a>
// creates the specialized class that holds the function's code, and copies the two applications
// into the function.
module Generic =

    [<MethodImpl(MethodImplOptions.NoInlining)>]
    let inSpecialized (x: int) = x + 16

    let viaSpecialized (k: int) =
        let tag (x: 'a) = (x, inSpecialized k)
        let tagInt: int -> int * int = tag
        let tagText: string -> string * int = tag
        (tagInt 1, tagText "a")

    // FSharpCode2 alone: one more inner function named tag, which renumbers the class of the one
    // above, since F# numbers the classes of one name across the file.
    let viaRenumbering (k: int) =
        let tag (x: 'a) = (x, k)
        (List.map tag [ 1 ], List.map tag [ "a" ])

// A delegate made of a lambda that captures nothing: F# writes the lambda as a static Invoke of a
// class it never creates, and makes the delegate of that method's address.
module Delegates =

    [<MethodImpl(MethodImplOptions.NoInlining)>]
    let inDelegate (x: int) = x + 17

    let viaDelegate () = Func<int, int>(fun x -> inDelegate (x + 1))

// Properties whose value F# keeps in a field X@ of their own class: a member val, which the class's
// constructor sets and its members read and set through the field rather than the property, and a
// record's field, which a function reads through the field. The record and the union below have no
// comparison, with which each would implement IComparable and be listed among its implementations.
type Meter() =
    member val Reading = 0 with get, set
    member val Name = "meter"

    [<MethodImpl(MethodImplOptions.NoInlining)>]
    member this.Scaled(k: int) = this.Reading * k

    [<MethodImpl(MethodImplOptions.NoInlining)>]
    member this.Reset() = this.Reading <- 0

[<NoComparison; NoEquality>]
type Sample = { Value: int; Label: string }

module Samples =

    [<MethodImpl(MethodImplOptions.NoInlining)>]
    let valueOf (sample: Sample) = sample.Value

// A union's cases keep their fields in fields named after the properties, which F# marks generated:
// item for a field without a name, the name with its first letter lowered for one that starts with a
// capital, and '_' before a name that starts with a small letter. A match reads the fields.
[<NoComparison; NoEquality>]
type Level =
    | Fixed of int
    | Between of Low: int * high: int

module Levels =

    [<MethodImpl(MethodImplOptions.NoInlining)>]
    let widthOf (level: Level) =
        match level with
        | Fixed n -> n
        | Between (low, high) -> high - low
