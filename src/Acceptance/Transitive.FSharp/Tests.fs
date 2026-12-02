module Transitive.Tests

open Library
open Xunit

type Marker = class end

[<Fact>]
let ``Compiles no Stunt class`` () =
    Assert.Null(typeof<Marker>.Assembly.GetType("Stunts.Stunt"))

[<Fact>]
let ``Library creates its stunts`` () =
    Assert.Equal(0, Calculators.Create().Add(1, 2))
