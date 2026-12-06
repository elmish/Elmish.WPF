module StaticViewModelTests.M

open System
open System.Collections.Concurrent
open System.Collections.ObjectModel
open System.Collections.Specialized
open System.ComponentModel
open System.Windows.Input

open Xunit
open Hedgehog
open Swensen.Unquote

open Elmish.WPF



type internal TestVm<'model, 'msg, 'B1>(model, binding: string -> Binding<'model,'msg>) as this =
  inherit ViewModelBase<'model, 'msg>({ initialModel = model; dispatch = (fun x -> this.Dispatch x); loggingArgs = LoggingViewModelArgs.none })

  let pcTriggers = ConcurrentDictionary<string, int>()
  let ecTriggers = ConcurrentDictionary<string, int>()
  let ccTriggers = ConcurrentDictionary<string, NotifyCollectionChangedEventArgs list>()
  let cecTriggers = ConcurrentDictionary<string, int>()
  let dispatchMsgs = ResizeArray<'msg> ()


  do
    (this :> INotifyPropertyChanged).PropertyChanged.Add (fun e ->
      pcTriggers.AddOrUpdate(e.PropertyName, 1, (fun _ count -> count + 1)) |> ignore
    )

    (this :> INotifyDataErrorInfo).ErrorsChanged.Add (fun e ->
      ecTriggers.AddOrUpdate(e.PropertyName, 1, (fun _ count -> count + 1)) |> ignore
    )

  member _.UpdateModel(m) = IViewModel.updateModel(this, m)

  member x.GetPropertyName = nameof(x.GetProperty)
  member _.GetProperty = base.Get<'B1>() (binding >> Binding.unboxT)

  member private __.Dispatch x =
    dispatchMsgs.Add x

  member __.NumPcTriggersFor propName =
    pcTriggers.TryGetValue propName |> snd

  member __.NumEcTriggersFor propName =
    ecTriggers.TryGetValue propName |> snd

  member __.NumCcTriggersFor propName =
    ccTriggers.GetOrAdd(propName, []).Length

  member __.NumCecTriggersFor propName =
    cecTriggers.TryGetValue propName |> snd

  member __.Dispatches =
    dispatchMsgs |> Seq.toList

  member __.CcTriggersFor propName =
    ccTriggers.TryGetValue propName |> snd |> Seq.toList

  /// Starts tracking CollectionChanged triggers for the specified prop.
  /// Will cause the property to be retrieved.
  member this.TrackCcTriggersForGetProperty () =
    (this.GetProperty |> unbox<INotifyCollectionChanged>).CollectionChanged.Add
      (fun e ->
        ccTriggers.AddOrUpdate(
          this.GetPropertyName,
          [e],
          (fun _ me -> e :: me)) |> ignore
      )

  /// Starts tracking CanExecuteChanged triggers for the specified prop.
  /// Will cause the property to be retrieved.
  member this.TrackCecTriggersForGetProperty () =
    (this.GetProperty |> unbox<ICommand>).CanExecuteChanged.Add
      (fun _ ->
        cecTriggers.AddOrUpdate(this.GetPropertyName, 1, (fun _ count -> count + 1)) |> ignore
      )



[<AutoOpen>]
module Helpers =


  let internal oneWay x = x |> Binding.oneWay
  let internal oneWayLazy x = x |> Func3.curry Binding.oneWayLazy
  let internal oneWaySeqLazy x = x |> Func5.curry Binding.oneWaySeqLazy
  let internal twoWay x = x |> Func2.curry Binding.twoWay
  let internal twoWayValidate
      name
      (get: 'model -> 'a)
      (set: 'a -> 'model -> 'msg)
      (validate: 'model -> string voption) =
    Binding.twoWayValidate (get, set, validate) name


  let internal cmd x = x |> Binding.Cmd.create



  let internal cmdParam
      name
      (exec: 'a -> 'model -> 'msg voption)
      (canExec: 'a -> 'model -> bool)
      (autoRequery: bool) =
    ({ Exec = unbox >> exec
       CanExec = unbox >> canExec
       AutoRequery = autoRequery }
     |> CmdData
     |> BaseBindingData
     |> createBinding) name


  let internal subModel
      name
      (getModel: 'model -> 'subModel voption)
      (toMsg: 'subMsg -> 'msg)
      (bindings: Binding<'subModel, 'subMsg> list)
      (sticky: bool) =
    Binding.subModelOpt(getModel, snd, toMsg, (fun () -> bindings), sticky) name


  let internal subModelSeq
      name
      (getModels: 'model -> 'subModel list)
      (getId: 'subModel -> 'id)
      (toMsg: 'id * 'subMsg -> 'msg)
      (bindings: Binding<'subModel, 'subMsg> list) =
    name
    |> Binding.subModelSeq (getBindings = (fun () -> bindings), getId = getId)
    |> Binding.mapModel (fun m -> upcast getModels m)
    |> Binding.mapMsg toMsg



  let internal subModelSelectedItem
      name
      subModelSeqBindingName
      (get: 'model -> 'id voption)
      (set: 'id voption -> 'model -> 'msg) =
    Binding.subModelSelectedItem (subModelSeqBindingName, get, set) name


module OneWay =


  [<Fact>]
  let ``when retrieved, should always return the value returned by get`` () =
    Property.check <| property {
      let! m1 = GenX.auto<int>
      let! m2 = GenX.auto<int>

      let get = string<int>

      let binding = oneWay get
      let vm = TestVm(m1, binding)

      test <@ vm.GetProperty = get m1 @>

      vm.UpdateModel m2

      test <@ vm.GetProperty = get m2 @>
  }


  [<Fact>]
  let ``when model is updated, should trigger PC once iff the return value of get changes`` () =
    Property.check <| property {
      let! m1 = GenX.auto<int>
      let! m2 = GenX.auto<int>

      let get = string<int>

      let binding = oneWay get
      let vm = TestVm(m1, binding)
      let _ = vm.GetProperty

      vm.UpdateModel m2
      test <@ vm.NumPcTriggersFor vm.GetPropertyName = if get m1 = get m2 then 0 else 1 @>
  }

  [<Fact>]
  let ``on model increment, sticky-to-even binding returns even number`` () =
    let isEven x = x % 2 = 0

    let returnEven a =
      function
      | b when isEven b -> b
      | _ -> a

    Property.check <| property {
      let! m = GenX.auto<int>

      let binding = oneWay id >> Binding.addSticky isEven
      let vm = TestVm(m, binding)

      vm.UpdateModel (m + 1)
      test <@ vm.GetProperty = returnEven m (m + 1) @>
    }

module OneWayLazy =


  [<Fact>]
  let ``when retrieved initially, should return the value returned by map`` () =
    Property.check <| property {
      let! m = GenX.auto<int>

      let get = string<int>
      let equals = (=)
      let map = String.length

      let binding = oneWayLazy get equals map
      let vm = TestVm(m, binding)

      test <@ vm.GetProperty = (m |> get |> map) @>
  }


  [<Fact>]
  let ``when retrieved after update and equals returns false, should return the value returned by map`` () =
    Property.check <| property {
      let! m1 = GenX.auto<int>
      let! m2 = GenX.auto<int>

      let get = string<int>
      let equals _ _ = false
      let map = String.length

      let binding = oneWayLazy get equals map
      let vm = TestVm(m1, binding)
      vm.UpdateModel m2

      test <@ vm.GetProperty = (m2 |> get |> map) @>
  }


  [<Fact>]
  let ``when retrieved after update and equals returns true, should return the previous value returned by map`` () =
    Property.check <| property {
      let! m1 = GenX.auto<int>
      let! m2 = GenX.auto<int>

      let get = string<int>
      let equals _ _ = true
      let map = String.length

      let binding = oneWayLazy get equals map
      let vm = TestVm(m1, binding)
      let _ = vm.GetProperty  // populate cache
      vm.UpdateModel m2

      test <@ vm.GetProperty = (m1 |> get |> map) @>
  }


  [<Fact>]
  let ``when retrieved, updated, and retrieved again, should call map once after the update iff equals returns false`` () =
    Property.check <| property {
      let! m1 = GenX.auto<int>
      let! m2 = GenX.auto<int>
      let! eq = Gen.bool

      let get = string
      let equals _ _ = eq
      let map = InvokeTester String.length

      let binding = oneWayLazy get equals map.Fn
      let vm = TestVm(m1, binding)
      
      let _ = vm.GetProperty
      vm.UpdateModel m2
      map.Reset ()
      let _ = vm.GetProperty

      test <@ map.Count = if eq then 0 else 1 @>
  }


  [<Fact>]
  let ``map should never be called during model update`` () =
    Property.check <| property {
      let! m1 = GenX.auto<int>
      let! m2 = GenX.auto<int>

      let get = string
      let equals = (=)
      let map = InvokeTester String.length

      let binding = oneWayLazy get equals map.Fn
      let vm = TestVm(m1, binding)
      let _ = vm.GetProperty

      test <@ map.Count = 1 @>

      vm.UpdateModel m2

      test <@ map.Count = 1 @>
  }


  [<Fact>]
  let ``when retrieved several times between updates, map is called at most once`` () =
    Property.check <| property {
      let! m1 = GenX.auto<int>
      let! m2 = GenX.auto<int>

      let get = string
      let equals = (=)
      let map = InvokeTester String.length

      let binding = oneWayLazy get equals map.Fn
      let vm = TestVm(m1, binding)
      
      let _ = vm.GetProperty
      let _ = vm.GetProperty
      test <@ map.Count <= 1 @>

      map.Reset ()
      vm.UpdateModel m2
      let _ = vm.GetProperty
      let _ = vm.GetProperty
      test <@ map.Count <= 1 @>
    }


  [<Fact>]
  let ``when model is updated, should trigger PC once iff equals is false`` () =
    Property.check <| property {
      let! m1 = GenX.auto<int>
      let! m2 = GenX.auto<int>
      let! eq = Gen.bool

      let get = string
      let equals _ _ = eq
      let map = String.length

      let binding = oneWayLazy get equals map
      let vm = TestVm(m1, binding)
      let _ = vm.GetProperty
      vm.UpdateModel m2

      test <@ vm.NumPcTriggersFor vm.GetPropertyName = if not eq then 1 else 0 @>
  }



module SelectionT =


  type internal Model =
    { Items: int list
      Selected: int voption
      SelectedIndex: int voption }

  type internal Msg =
    | Select of int voption
    | SelectIndex of int voption
    | ItemMsg of int * string


  /// The view model of an element of Items. It allows null so that a selected item can be set to null.
  [<AllowNullLiteral>]
  type internal ItemVm (args: ViewModelArgs<int, string>) =
    inherit ViewModelBase<int, string> (args)

    member vm.Value : int = vm.Get () Binding.OneWayT.id


  type internal ParentVm (args: ViewModelArgs<Model, Msg>) =
    inherit ViewModelBase<Model, Msg> (args)

    let itemsBinding : string -> Binding<Model, Msg, ObservableCollection<ItemVm>> =
      Binding.SubModelSeqKeyedT.id ItemVm (fun (id: int) -> id)
      >> Binding.mapModel (fun (m: Model) -> m.Items)
      >> Binding.mapMsg ItemMsg

    let selectedItemBinding : string -> Binding<Model, Msg, ItemVm> =
      Binding.SubModelSelectedItemT.vopt "Items"
      >> Binding.mapModel (fun (m: Model) -> m.Selected)
      >> Binding.mapMsg Select

    let selectedItemOptBinding : string -> Binding<Model, Msg, ItemVm> =
      Binding.SubModelSelectedItemT.opt "Items"
      >> Binding.mapModel (fun (m: Model) -> ValueOption.toOption m.Selected)
      >> Binding.mapMsg (ValueOption.ofOption >> Select)

    let selectedIndexBinding : string -> Binding<Model, Msg, int> =
      Binding.SelectedIndexT.vopt
      >> Binding.mapModel (fun (m: Model) -> m.SelectedIndex)
      >> Binding.mapMsg SelectIndex

    let selectedIndexOptBinding : string -> Binding<Model, Msg, int> =
      Binding.SelectedIndexT.opt
      >> Binding.mapModel (fun (m: Model) -> ValueOption.toOption m.SelectedIndex)
      >> Binding.mapMsg (ValueOption.ofOption >> SelectIndex)

    /// The selected item refers to Items by name, so Items has to be retrieved first.
    member vm.Items : ObservableCollection<ItemVm> = vm.Get () itemsBinding

    member vm.SelectedItem
      with get () : ItemVm = vm.Get () selectedItemBinding
      and set (value: ItemVm) = vm.Set (value) selectedItemBinding

    member vm.SelectedItemOpt
      with get () : ItemVm = vm.Get () selectedItemOptBinding
      and set (value: ItemVm) = vm.Set (value) selectedItemOptBinding

    member vm.SelectedIndex
      with get () : int = vm.Get () selectedIndexBinding
      and set (value: int) = vm.Set (value) selectedIndexBinding

    member vm.SelectedIndexOpt
      with get () : int = vm.Get () selectedIndexOptBinding
      and set (value: int) = vm.Set (value) selectedIndexOptBinding


  let internal createVm items selected selectedIndex dispatch =
    ParentVm (ViewModelArgs.createWithoutLogging { Items = items; Selected = selected; SelectedIndex = selectedIndex } dispatch)

  /// Distinct IDs, possibly none.
  let internal genIds : Gen<int list> =
    Gen.int32 (Range.constant 0 1000)
    |> Gen.list (Range.linear 0 10)
    |> Gen.map List.distinct

  /// Distinct IDs, at least one.
  let internal genNonEmptyIds : Gen<int list> =
    Gen.int32 (Range.constant 0 1000)
    |> Gen.list (Range.linear 1 10)
    |> Gen.map List.distinct

  /// Nothing, or one of the IDs.
  let internal genSelected (ids: int list) : Gen<int voption> =
    match ids with
    | [] -> Gen.constant ValueNone
    | _ -> Gen.choice [ Gen.constant ValueNone; ids |> Gen.item |> Gen.map ValueSome ]

  /// An index that can be selected; 0 is the boundary and is generated often.
  let internal genNonNegativeIndex : Gen<int> =
    Gen.choice [ Gen.constant 0; Gen.int32 (Range.constant 0 1000) ]

  /// An index that means nothing selected; -1 is the boundary and is generated often.
  let internal genNegativeIndex : Gen<int> =
    Gen.choice [ Gen.constant -1; Gen.int32 (Range.constant -1000 -1) ]

  let internal genIndex : Gen<int voption> =
    Gen.int32 (Range.constant 0 1000)
    |> Gen.option
    |> Gen.map ValueOption.ofOption


  [<Fact>]
  let ``SubModelSelectedItemT vopt should return the view model of the selected ID and null when nothing is selected`` () =
    Property.check <| property {
      let! ids = genIds
      let! selected = genSelected ids

      let vm = createVm ids selected ValueNone ignore
      let items = vm.Items

      match selected with
      | ValueNone ->
          test <@ isNull vm.SelectedItem @>
      | ValueSome selectedId ->
          test <@ obj.ReferenceEquals (vm.SelectedItem, items |> Seq.find (fun item -> item.Value = selectedId)) @>
    }


  [<Fact>]
  let ``SubModelSelectedItemT opt should return the view model of the selected ID and null when nothing is selected`` () =
    Property.check <| property {
      let! ids = genIds
      let! selected = genSelected ids

      let vm = createVm ids selected ValueNone ignore
      let items = vm.Items

      match selected with
      | ValueNone ->
          test <@ isNull vm.SelectedItemOpt @>
      | ValueSome selectedId ->
          test <@ obj.ReferenceEquals (vm.SelectedItemOpt, items |> Seq.find (fun item -> item.Value = selectedId)) @>
    }


  [<Fact>]
  let ``SubModelSelectedItemT vopt should dispatch the ID of the view model that is set and ValueNone when null is set`` () =
    Property.check <| property {
      let! ids = genNonEmptyIds
      let! selectedId = Gen.item ids

      let dispatched = ResizeArray<Msg> ()
      let vm = createVm ids ValueNone ValueNone dispatched.Add
      let item = vm.Items |> Seq.find (fun item -> item.Value = selectedId)

      vm.SelectedItem <- item
      vm.SelectedItem <- null

      test <@ List.ofSeq dispatched = [ Select (ValueSome selectedId); Select ValueNone ] @>
    }


  [<Fact>]
  let ``SubModelSelectedItemT opt should dispatch the ID of the view model that is set and None when null is set`` () =
    Property.check <| property {
      let! ids = genNonEmptyIds
      let! selectedId = Gen.item ids

      let dispatched = ResizeArray<Msg> ()
      let vm = createVm ids ValueNone ValueNone dispatched.Add
      let item = vm.Items |> Seq.find (fun item -> item.Value = selectedId)

      vm.SelectedItemOpt <- item
      vm.SelectedItemOpt <- null

      test <@ List.ofSeq dispatched = [ Select (ValueSome selectedId); Select ValueNone ] @>
    }


  [<Fact>]
  let ``SelectedIndexT vopt should return -1 when nothing is selected and the selected index otherwise`` () =
    Property.check <| property {
      let! selectedIndex = genIndex

      let vm = createVm [] ValueNone selectedIndex ignore

      match selectedIndex with
      | ValueNone -> test <@ vm.SelectedIndex = -1 @>
      | ValueSome i -> test <@ vm.SelectedIndex = i @>
    }


  [<Fact>]
  let ``SelectedIndexT opt should return -1 when nothing is selected and the selected index otherwise`` () =
    Property.check <| property {
      let! selectedIndex = genIndex

      let vm = createVm [] ValueNone selectedIndex ignore

      match selectedIndex with
      | ValueNone -> test <@ vm.SelectedIndexOpt = -1 @>
      | ValueSome i -> test <@ vm.SelectedIndexOpt = i @>
    }


  [<Fact>]
  let ``SelectedIndexT vopt should dispatch ValueNone for a negative index and ValueSome for any other index`` () =
    Property.check <| property {
      let! index = genNonNegativeIndex
      let! negativeIndex = genNegativeIndex

      let dispatched = ResizeArray<Msg> ()
      let vm = createVm [] ValueNone ValueNone dispatched.Add

      vm.SelectedIndex <- index
      vm.SelectedIndex <- negativeIndex

      test <@ List.ofSeq dispatched = [ SelectIndex (ValueSome index); SelectIndex ValueNone ] @>
    }


  [<Fact>]
  let ``SelectedIndexT opt should dispatch None for a negative index and Some for any other index`` () =
    Property.check <| property {
      let! index = genNonNegativeIndex
      let! negativeIndex = genNegativeIndex

      let dispatched = ResizeArray<Msg> ()
      let vm = createVm [] ValueNone ValueNone dispatched.Add

      vm.SelectedIndexOpt <- index
      vm.SelectedIndexOpt <- negativeIndex

      test <@ List.ofSeq dispatched = [ SelectIndex (ValueSome index); SelectIndex ValueNone ] @>
    }
