module BindingVmHelpersTests.M

open System

open Xunit
open Hedgehog
open Swensen.Unquote

open Elmish.WPF
open Elmish.WPF.BindingVmHelpers



let name = "name"
let noGetSelectedItemCall _ = failwith "Should not call get selected item"


module Initialize =

  [<Fact>]
  let ``Initialize doesn't call getCurrentModel`` () =
    let binding =
      BindingData.OneWay.id<string, string>
      |> BindingData.addValidation List.singleton

    let vmBinding =
      Initialize(LoggingViewModelArgs.none, name, noGetSelectedItemCall)
        .Recursive("", ignore, (fun _ -> failwith "Should not call getCurrentModel on initialize"), binding)

    test <@ vmBinding.IsSome @>

module Get =

  let check<'a when 'a : equality> (g: Gen<'a>) =
    Property.check <| property {
      let! expectedModel = g

      let binding =
        BindingData.OneWay.id
      let vmBinding =
        Initialize(LoggingViewModelArgs.none, name, noGetSelectedItemCall)
          .Recursive(expectedModel, ignore, (fun () -> expectedModel), binding)
          .Value

      let actualModel = Get(name).Recursive(expectedModel, vmBinding)

      test <@ actualModel = Ok expectedModel @>
    }

  [<Fact>]
  let ``get succeeds for various types`` () =
    GenX.auto<float> |> check
    GenX.auto<int32> |> check
    GenX.auto<Guid> |> check
    GenX.auto<string> |> GenX.withNull |> check
    GenX.auto<obj> |> GenX.withNull |> check


  [<Fact>]
  let ``should return error on bad typing`` () =
    let binding = Binding.SubModel.opt (fun () -> []) >> Binding.mapModel (fun () -> None) <| ""

    let dispatch msg =
      failwith $"Should not dispatch, got {msg}"

    let vmBinding =
      Initialize(LoggingViewModelArgs.none, "Nothing", (fun _ -> failwith "Should not call get selected item"))
        .Recursive((), dispatch, (fun () -> ()), binding.Data)
      |> Option.defaultWith (fun () -> failwith $"Could not create VmBinding after passing in BindingData: {binding}")

    let vmBinding2 = vmBinding |> MapOutputType.unboxVm

    let getResult: Result<int, GetError> =  Get("Nothing").Recursive((), vmBinding2)

    test <@ match getResult with | Error (GetError.ToNullError (ValueOption.ToNullError.ValueCannotBeNull _)) -> true | _ -> false @>

module Set =

  let check<'a when 'a : equality> (g: Gen<'a>) =
    Property.check <| property {
      let! initialModel = g
      let! newModel = g |> GenX.notEqualTo initialModel

      let model = ref initialModel
      let dispatch msg = model.Value <- msg
      let binding =
        BindingData.TwoWay.id
      
      let vmBinding =
        Initialize(LoggingViewModelArgs.none, name, noGetSelectedItemCall)
          .Recursive(initialModel, dispatch, (fun () -> model.Value), binding)
          .Value

      test <@ Set(newModel).Recursive(model.Value, vmBinding) @>
      test <@ model.Value = newModel @>
    }

  [<Fact>]
  let ``set successful for various types`` () =
    GenX.auto<float> |> check
    GenX.auto<int32> |> check
    GenX.auto<Guid> |> check
    GenX.auto<string> |> GenX.withNull |> check
    GenX.auto<obj> |> GenX.withNull |> check


module Update =

  let check<'a when 'a : equality> (g: Gen<'a>) =
    Property.check <| property {
      let! initialModel = g
      let! newModel = g |> GenX.notEqualTo initialModel

      let model = ref initialModel
      let dispatch msg = failwith $"Should not dispatch message {msg}"
      let binding =
        BindingData.TwoWay.id
      let vmBinding =
        Initialize(LoggingViewModelArgs.none, name, noGetSelectedItemCall)
          .Recursive(initialModel, dispatch, (fun () -> model.Value), binding)
          .Value

      let updateResult =
        Update(LoggingViewModelArgs.none, name)
          .Recursive(initialModel, newModel, vmBinding)

      test <@ updateResult |> List.length = 1 @>
    }

  [<Fact>]
  let ``update successful for various types`` () =
    GenX.auto<float> |> check
    GenX.auto<int32> |> check
    GenX.auto<Guid> |> check
    GenX.auto<string> |> GenX.withNull |> check
    GenX.auto<obj> |> GenX.withNull |> check


/// An F# record does not allow the null literal, but Unchecked.defaultof returns null for it.
type Payload = { Value: int }

module NullOfTypeWithoutNull =

  let private nullPayload = Unchecked.defaultof<Payload>

  let private isNullPayload (payload: Payload) = isNull (box payload)

  let private initialize model dispatch (binding: Binding<'model, 'msg, 't>) =
    Initialize(LoggingViewModelArgs.none, name, noGetSelectedItemCall)
      .Recursive(model, dispatch, (fun () -> model), binding.Data)
      .Value

  let private get model vmBinding =
    match Get(name).Recursive(model, vmBinding) with
    | Ok value -> value
    | Error e -> failwith $"Get failed with {e}"


  [<Fact>]
  let ``unboxT should unbox null to null for a type that does not allow null`` () =
    let binding = Binding.OneWayT.id<Payload, unit> name |> Binding.boxT |> Binding.unboxT
    let vmBinding = initialize nullPayload ignore binding

    test <@ isNullPayload (get nullPayload vmBinding) @>


  [<Fact>]
  let ``boxT should unbox null to null for a type that does not allow null`` () =
    let dispatched = ResizeArray<Payload>()
    let binding = Binding.TwoWayT.id<Payload> name |> Binding.boxT
    let vmBinding = initialize nullPayload dispatched.Add binding

    test <@ Set(box nullPayload).Recursive(nullPayload, vmBinding) @>
    test <@ dispatched.Count = 1 && isNullPayload dispatched.[0] @>


  [<Fact>]
  let ``boxVm and unboxVm should get and set null for a type that does not allow null`` () =
    let dispatched = ResizeArray<Payload>()
    let vmBinding =
      initialize nullPayload dispatched.Add (Binding.TwoWayT.id<Payload> name)
      |> MapOutputType.boxVm
      |> MapOutputType.unboxVm

    test <@ isNullPayload (get nullPayload vmBinding) @>
    test <@ Set(nullPayload).Recursive(nullPayload, vmBinding) @>
    test <@ dispatched.Count = 1 && isNullPayload dispatched.[0] @>


  [<Fact>]
  let ``a one-way sequence binding should contain null items of a type that does not allow null`` () =
    let getId (payload: Payload) = if isNullPayload payload then -1 else payload.Value
    let binding : Binding<Payload list, unit> = Binding.oneWaySeq ((fun (items: Payload list) -> items), (=), getId) name
    let model = [ { Value = 1 }; nullPayload; { Value = 2 } ]
    let vmBinding = initialize model ignore binding

    let items = get model vmBinding :?> System.Collections.IEnumerable

    test <@ items |> Seq.cast<obj> |> Seq.map (fun item -> if isNull item then -1 else (item :?> Payload).Value) |> Seq.toList = [ 1; -1; 2 ] @>
