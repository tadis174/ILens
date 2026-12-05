// A program written as top-level code without [<EntryPoint>], the form of F#'s console template:
// F# compiles that code into main@, a method of the file's startup class, which it makes the
// program's entry point. NoInlining keeps F# from copying a helper into its callers.
open System.Runtime.CompilerServices

[<MethodImpl(MethodImplOptions.NoInlining)>]
let inTopLevel (x: int) = x + 1

[<MethodImpl(MethodImplOptions.NoInlining)>]
let inTopLevelLambda (x: int) = x * 2

let value = inTopLevel 41
let mapped = [ 1; 2; 3 ] |> List.map (fun x -> inTopLevelLambda x)
printfn "%d %A" value mapped
