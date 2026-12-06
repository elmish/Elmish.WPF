module DynamicViewModelTests.M

open System
open System.Collections.Concurrent
open System.Collections.ObjectModel
open System.Collections.Specialized
open System.ComponentModel
open System.Windows.Input

open FSharp.Interop.Dynamic

open Xunit
open Hedgehog
open Swensen.Unquote

open Elmish.WPF


[<AutoOpen>]
module Extensions =

  type DynamicViewModel<'model, 'msg> with

    member internal this.Get propName =
      (?) this propName

    member internal this.Set propName value =
      (?<-) this propName value


type internal TestVm<'model, 'msg>(model, bindings) as this =
  inherit DynamicViewModel<'model, 'msg>({ initialModel = model; dispatch = (fun x -> this.Dispatch x); loggingArgs = LoggingViewModelArgs.none }, bindings)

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

  new(model, binding) = TestVm(model, [binding])

  member _.UpdateModel(m) = IViewModel.updateModel(this, m)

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
  member this.TrackCcTriggersFor propName =
    try
      (this.Get propName : INotifyCollectionChanged).CollectionChanged.Add (fun e ->
        ccTriggers.AddOrUpdate(
          propName,
          [e],
          (fun _ me -> e :: me)) |> ignore
      )
    with _ ->
      (this.Get propName |> unbox<INotifyCollectionChanged>).CollectionChanged.Add (fun e ->
        ccTriggers.AddOrUpdate(
          propName,
          [e],
          (fun _ me -> e :: me)) |> ignore
      )

  /// Starts tracking CanExecuteChanged triggers for the specified prop.
  /// Will cause the property to be retrieved.
  member this.TrackCecTriggersFor propName =
    (this.Get propName : ICommand).CanExecuteChanged.Add (fun _ ->
      cecTriggers.AddOrUpdate(propName, 1, (fun _ count -> count + 1)) |> ignore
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
      let! name = GenX.auto<string>
      let! m1 = GenX.auto<int>
      let! m2 = GenX.auto<int>

      let get = string<int>

      let binding = oneWay get name
      let vm = TestVm(m1, binding)

      test <@ vm.Get name = get m1 @>

      vm.UpdateModel m2

      test <@ vm.Get name = get m2 @>
  }


  [<Fact>]
  let ``when model is updated, should trigger PC once iff the return value of get changes`` () =
    Property.check <| property {
      let! name = GenX.auto<string>
      let! m1 = GenX.auto<int>
      let! m2 = GenX.auto<int>

      let get = string<int>

      let binding = oneWay get name
      let vm = TestVm(m1, binding)

      vm.UpdateModel m2
      test <@ vm.NumPcTriggersFor name = if get m1 = get m2 then 0 else 1 @>
  }

  [<Fact>]
  let ``on model increment, sticky-to-even binding returns even number`` () =
    let isEven x = x % 2 = 0

    let returnEven a =
      function
      | b when isEven b -> b
      | _ -> a

    Property.check <| property {
      let! name = GenX.auto<string>
      let! m = GenX.auto<int>

      let binding = oneWay id name |> Binding.addSticky isEven
      let vm = TestVm(m, binding)

      vm.UpdateModel (m + 1)
      test <@ vm.Get name = returnEven m (m + 1) @>
    }

  [<Fact>]
  let ``when model updated, event is not called before view model property is updated`` () =
    Property.check <| property {
      let! name = GenX.auto<string>
      let! m1 = GenX.auto<int>
      let! m2 = GenX.auto<int> |> GenX.notEqualTo m1

      let get = string<int>

      let binding = oneWay get name
      let vm = TestVm(m1, binding)
      let mutable eventFired = false

      (vm :> INotifyPropertyChanged).PropertyChanged.Add (fun e ->
        test <@ e.PropertyName = name @>
        test <@ vm.Get name = get m2 @>
        eventFired <- true
      )

      vm.UpdateModel m2

      test <@ eventFired @>
  }



module OneWayLazy =


  [<Fact>]
  let ``when retrieved initially, should return the value returned by map`` () =
    Property.check <| property {
      let! name = GenX.auto<string>
      let! m = GenX.auto<int>

      let get = string<int>
      let equals = (=)
      let map = String.length

      let binding = oneWayLazy get equals map name
      let vm = TestVm(m, binding)

      test <@ vm.Get name = (m |> get |> map) @>
  }


  [<Fact>]
  let ``when retrieved after update and equals returns false, should return the value returned by map`` () =
    Property.check <| property {
      let! name = GenX.auto<string>
      let! m1 = GenX.auto<int>
      let! m2 = GenX.auto<int>

      let get = string<int>
      let equals _ _ = false
      let map = String.length

      let binding = oneWayLazy get equals map name
      let vm = TestVm(m1, binding)
      vm.UpdateModel m2

      test <@ vm.Get name = (m2 |> get |> map) @>
  }


  [<Fact>]
  let ``when retrieved after update and equals returns true, should return the previous value returned by map`` () =
    Property.check <| property {
      let! name = GenX.auto<string>
      let! m1 = GenX.auto<int>
      let! m2 = GenX.auto<int>

      let get = string<int>
      let equals _ _ = true
      let map = String.length

      let binding = oneWayLazy get equals map name
      let vm = TestVm(m1, binding)
      vm.Get name |> ignore  // populate cache
      vm.UpdateModel m2

      test <@ vm.Get name = (m1 |> get |> map) @>
  }


  [<Fact>]
  let ``when retrieved, updated, and retrieved again, should call map once after the update iff equals returns false`` () =
    Property.check <| property {
      let! name = GenX.auto<string>
      let! m1 = GenX.auto<int>
      let! m2 = GenX.auto<int>
      let! eq = Gen.bool

      let get = string
      let equals _ _ = eq
      let map = InvokeTester String.length

      let binding = oneWayLazy get equals map.Fn name
      let vm = TestVm(m1, binding)

      vm.Get name |> ignore
      vm.UpdateModel m2
      map.Reset ()
      vm.Get name |> ignore

      test <@ map.Count = if eq then 0 else 1 @>
  }


  [<Fact>]
  let ``map should never be called during model update`` () =
    Property.check <| property {
      let! name = GenX.auto<string>
      let! m1 = GenX.auto<int>
      let! m2 = GenX.auto<int>

      let get = string
      let equals = (=)
      let map = InvokeTester String.length

      let binding = oneWayLazy get equals map.Fn name
      let vm = TestVm(m1, binding)

      vm.UpdateModel m2

      test <@ map.Count = 0 @>
  }


  [<Fact>]
  let ``when retrieved several times between updates, map is called at most once`` () =
    Property.check <| property {
      let! name = GenX.auto<string>
      let! m1 = GenX.auto<int>
      let! m2 = GenX.auto<int>

      let get = string
      let equals = (=)
      let map = InvokeTester String.length

      let binding = oneWayLazy get equals map.Fn name
      let vm = TestVm(m1, binding)

      vm.Get name |> ignore
      vm.Get name |> ignore
      test <@ map.Count <= 1 @>

      map.Reset ()
      vm.UpdateModel m2
      vm.Get name |> ignore
      vm.Get name |> ignore
      test <@ map.Count <= 1 @>
    }


  [<Fact>]
  let ``when model is updated, should trigger PC once iff equals is false`` () =
    Property.check <| property {
      let! name = GenX.auto<string>
      let! m1 = GenX.auto<int>
      let! m2 = GenX.auto<int>
      let! eq = Gen.bool

      let get = string
      let equals _ _ = eq
      let map = String.length

      let binding = oneWayLazy get equals map name
      let vm = TestVm(m1, binding)
      vm.UpdateModel m2

      test <@ vm.NumPcTriggersFor name = if not eq then 1 else 0 @>
  }



module OneWaySeqLazy =


  let private testObservableCollectionContainsExpectedItems (vm: DynamicViewModel<_, _>) name expected =
    let actual = (vm.Get name : ObservableCollection<_>) |> Seq.toList
    test <@ expected = actual @>


  [<Fact>]
  let ``when retrieved initially, should return an ObservableCollection with the values returned by map`` () =
    Property.check <| property {
      let! name = GenX.auto<string>
      let! m = GenX.auto<Guid list>

      let get = id
      let equals = (=)
      let map = id
      let itemEquals = (=)
      let getId = id

      let binding = oneWaySeqLazy get equals map itemEquals getId name
      let vm = TestVm(m, binding)

      testObservableCollectionContainsExpectedItems vm name (m |> get |> map)
    }


  [<Fact>]
  let ``given equals returns false, when retrieved after update, should return an ObservableCollection with the new values returned by map`` () =
    Property.check <| property {
      let! name = GenX.auto<string>
      let! m1 = GenX.auto<Guid list>
      let! m2 = GenX.auto<Guid list>

      let get = id
      let equals _ _ = false
      let map = id
      let itemEquals = (=)
      let getId = id

      let binding = oneWaySeqLazy get equals map itemEquals getId name
      let vm = TestVm(m1, binding)

      vm.UpdateModel m2

      testObservableCollectionContainsExpectedItems vm name (m2 |> get |> map)
    }


  [<Fact>]
  let ``given equals returns true, when retrieved after update, should return an ObservableCollection with the previous values returned by map`` () =
    Property.check <| property {
      let! name = GenX.auto<string>
      let! m1 = GenX.auto<Guid list>
      let! m2 = GenX.auto<Guid list>

      let get = id
      let equals _ _ = true
      let map = id
      let itemEquals = (=)
      let getId = id

      let binding = oneWaySeqLazy get equals map itemEquals getId name
      let vm = TestVm(m1, binding)

      vm.UpdateModel m2

      testObservableCollectionContainsExpectedItems vm name (m1 |> get |> map)
    }


  [<Fact>]
  let ``during VM instantiation, get should be called at most once`` () =
    Property.check <| property {
      let! name = GenX.auto<string>
      let! m1 = GenX.auto<Guid list>
      let! eq = Gen.bool

      let get = InvokeTester id
      let equals _ _ = eq
      let map = id
      let itemEquals = (=)
      let getId = id

      let binding = oneWaySeqLazy get.Fn equals map itemEquals getId name
      TestVm(m1, binding) |> ignore

      test <@ get.Count <= 1 @>
    }


  [<Fact>]
  let ``during VM instantiation, map should have be called at most once`` () =
    Property.check <| property {
      let! name = GenX.auto<string>
      let! m1 = GenX.auto<Guid list>
      let! eq = Gen.bool

      let get = id
      let equals _ _ = eq
      let map = InvokeTester id
      let itemEquals = (=)
      let getId = id

      let binding = oneWaySeqLazy get equals map.Fn itemEquals getId name
      TestVm(m1, binding) |> ignore

      test <@ map.Count <= 1 @>
    }


  [<Fact>]
  let ``given equals returns true, during model update, map should be called at most once`` () =
    Property.check <| property {
      let! name = GenX.auto<string>
      let! m1 = GenX.auto<Guid list>
      let! m2 = GenX.auto<Guid list>

      let get = id
      let equals _ _ = true
      let map = InvokeTester id
      let itemEquals = (=)
      let getId = id

      let binding = oneWaySeqLazy get equals map.Fn itemEquals getId name
      let vm = TestVm(m1, binding)

      map.Reset ()
      vm.UpdateModel m2

      test <@ map.Count = 0 @>
    }


  [<Fact>]
  let ``when equals returns false, during model update, map should be called at most once`` () =
    Property.check <| property {
      let! name = GenX.auto<string>
      let! m1 = GenX.auto<Guid list>
      let! m2 = GenX.auto<Guid list>

      let get = id
      let equals _ _ = false
      let map = InvokeTester id
      let itemEquals = (=)
      let getId = id

      let binding = oneWaySeqLazy get equals map.Fn itemEquals getId name
      let vm = TestVm(m1, binding)

      map.Reset ()
      vm.UpdateModel m2

      test <@ map.Count <= 1 @>
    }


  [<Fact>]
  let ``during model update, get should be called at most twice`` () = // once on current model and once on new model
    Property.check <| property {
      let! name = GenX.auto<string>
      let! m1 = GenX.auto<Guid list>
      let! m2 = GenX.auto<Guid list>
      let! eq = Gen.bool

      let get = InvokeTester id
      let equals _ _ = eq
      let map = id
      let itemEquals = (=)
      let getId = id

      let binding = oneWaySeqLazy get.Fn equals map itemEquals getId name
      let vm = TestVm(m1, binding)

      get.Reset ()
      vm.UpdateModel m2

      test <@ get.Count <= 2 @>
    }


  [<Fact>]
  let ``when retrieved several times after VM initialization, map is called at most once`` () =
    Property.check <| property {
      let! name = GenX.auto<string>
      let! m1 = GenX.auto<Guid list>

      let get = id
      let equals = (=)
      let map = InvokeTester id
      let itemEquals = (=)
      let getId = id

      let binding = oneWaySeqLazy get equals map.Fn itemEquals getId name
      let vm = TestVm(m1, binding)

      vm.Get name |> ignore
      vm.Get name |> ignore

      test <@ map.Count <= 1 @>
    }


  [<Fact>]
  let ``when retrieved several times after update, map is called at most once`` () =
    Property.check <| property {
      let! name = GenX.auto<string>
      let! m1 = GenX.auto<Guid list>
      let! m2 = GenX.auto<Guid list>

      let get = id
      let equals = (=)
      let map = InvokeTester id
      let itemEquals = (=)
      let getId = id

      let binding = oneWaySeqLazy get equals map.Fn itemEquals getId name
      let vm = TestVm(m1, binding)

      map.Reset ()
      vm.UpdateModel m2

      vm.Get name |> ignore
      vm.Get name |> ignore

      test <@ map.Count <= 1 @>
    }


  [<Fact>]
  let ``for any behavior of equals or itemEquals, when model is updated, should never trigger PC`` () =  // because this binding should only trigger CC
    Property.check <| property {
      let! name = GenX.auto<string>
      let! m1 = GenX.auto<Guid list>
      let! m2 = GenX.auto<Guid list>
      let! eq = Gen.bool
      let! itemEq = Gen.bool

      let get = id
      let equals _ _ = eq
      let map = InvokeTester id
      let itemEquals _ _ = itemEq
      let getId = id

      let binding = oneWaySeqLazy get equals map.Fn itemEquals getId name
      let vm = TestVm(m1, binding)

      vm.UpdateModel m2

      test <@ vm.NumPcTriggersFor name = 0 @>
    }


  [<Fact>]
  let ``given equals returns true, when model is updated, should never trigger CC`` () =
    Property.check <| property {
      let! name = GenX.auto<string>
      let! m1 = GenX.auto<Guid list>
      let! m2 = GenX.auto<Guid list>

      let get = id
      let equals _ _ = true
      let map = id
      let itemEquals = (=)
      let getId = id

      let binding = oneWaySeqLazy get equals map itemEquals getId name
      let vm = TestVm(m1, binding)

      vm.TrackCcTriggersFor name
      vm.UpdateModel m2

      test <@ vm.NumCcTriggersFor name = 0 @>
    }


  [<Fact>]
  let ``given equals returns false and itemEquals returns false, when model is updated, should contain expected items in collection`` () =
    Property.check <| property {
      let! name = GenX.auto<string>
      let! m1 = Gen.guid |> Gen.list (Range.constant 1 50)
      let! m2 = Gen.guid |> Gen.list (Range.constant 1 50)

      let get = id
      let equals _ _ = false
      let map = id
      let itemEquals _ _ = false
      let getId = id

      let binding = oneWaySeqLazy get equals map itemEquals getId name
      let vm = TestVm(m1, binding)

      vm.UpdateModel m2

      testObservableCollectionContainsExpectedItems vm name m2
    }



module TwoWaySeq =


  /// A change that the view made to the collection
  type internal Change =
    | Added of items: int list * index: int
    | Removed of items: int list * index: int
    | Replaced of oldItems: int list * newItems: int list * index: int
    | Moved of items: int list * oldIndex: int * newIndex: int
    | Cleared


  let internal toChange (args: NotifyCollectionChangedEventArgs) =
    let items (xs: System.Collections.IList) = xs |> Seq.cast<int> |> Seq.toList
    match args.Action with
    | NotifyCollectionChangedAction.Add -> Added (items args.NewItems, args.NewStartingIndex)
    | NotifyCollectionChangedAction.Remove -> Removed (items args.OldItems, args.OldStartingIndex)
    | NotifyCollectionChangedAction.Replace -> Replaced (items args.OldItems, items args.NewItems, args.NewStartingIndex)
    | NotifyCollectionChangedAction.Move -> Moved (items args.NewItems, args.OldStartingIndex, args.NewStartingIndex)
    | _ -> Cleared


  /// Returns the model that contains the change
  let internal apply change (m: int list) =
    let before i = List.take i m
    let after i = List.skip i m
    match change with
    | Added (items, i) -> before i @ items @ after i
    | Removed (items, i) -> before i @ after (i + items.Length)
    | Replaced (_, items, i) -> before i @ items @ after (i + items.Length)
    | Moved ([ item ], oldIndex, newIndex) ->
        let rest = before oldIndex @ after (oldIndex + 1)
        List.take newIndex rest @ [ item ] @ List.skip newIndex rest
    | Moved _ -> m
    | Cleared -> []


  /// Handles a message the way the Elmish loop does:
  /// it runs the update function and updates the view model with the new model before the dispatch returns.
  type internal LoopVm(model: int list, update: Change -> int list -> int list, binding) as this =
    inherit DynamicViewModel<int list, Change>(
      { initialModel = model; dispatch = (fun x -> this.Dispatch x); loggingArgs = LoggingViewModelArgs.none },
      [ binding ])

    let mutable current = model

    member _.Current = current

    member private _.Dispatch msg =
      current <- update msg current
      IViewModel.updateModel (this, current)


  let private binding name : Binding<int list, Change> = name |> Binding.twoWaySeq(id, (=), id, toChange)

  type private Model = { Items: int list; Other: string }

  /// Generates lists without duplicates that have at least the specified number of items
  let private genItemsMin minLength =
    Gen.int32 (Range.constant 0 1000)
    |> Gen.list (Range.constant minLength 20)
    |> Gen.map List.distinct
    |> Gen.filter (fun xs -> xs.Length >= minLength)

  let private genItems = genItemsMin 0

  let private genNonEmptyItems = genItemsMin 1

  /// Generates an item that is not in a list generated by genItems
  let private genNewItem = Gen.int32 (Range.constant 1001 2000)


  [<Fact>]
  let ``when retrieved initially, should return an ObservableCollection with the items of the model`` () =
    Property.check <| property {
      let! name = GenX.auto<string>
      let! m = genItems

      let vm = TestVm(m, binding name)
      let items : ObservableCollection<int> = vm.Get name

      test <@ Seq.toList items = m @>
    }


  [<Fact>]
  let ``when the view adds an item, should dispatch the message from update`` () =
    Property.check <| property {
      let! name = GenX.auto<string>
      let! m = genItems
      let! x = genNewItem

      let vm = TestVm(m, binding name)
      (vm.Get name : ObservableCollection<int>).Add x

      test <@ vm.Dispatches = [ Added ([ x ], m.Length) ] @>
    }


  [<Fact>]
  let ``when the view inserts an item, should dispatch the message from update`` () =
    Property.check <| property {
      let! name = GenX.auto<string>
      let! m = genItems
      let! i = Gen.int32 (Range.constant 0 m.Length)
      let! x = genNewItem

      let vm = TestVm(m, binding name)
      (vm.Get name : ObservableCollection<int>).Insert (i, x)

      test <@ vm.Dispatches = [ Added ([ x ], i) ] @>
    }


  [<Fact>]
  let ``when the view removes an item, should dispatch the message from update`` () =
    Property.check <| property {
      let! name = GenX.auto<string>
      let! m = genNonEmptyItems
      let! i = Gen.int32 (Range.constant 0 (m.Length - 1))

      let vm = TestVm(m, binding name)
      (vm.Get name : ObservableCollection<int>).RemoveAt i

      test <@ vm.Dispatches = [ Removed ([ m.[i] ], i) ] @>
    }


  [<Fact>]
  let ``when the view replaces an item, should dispatch the message from update`` () =
    Property.check <| property {
      let! name = GenX.auto<string>
      let! m = genNonEmptyItems
      let! i = Gen.int32 (Range.constant 0 (m.Length - 1))
      let! x = genNewItem

      let vm = TestVm(m, binding name)
      (vm.Get name : ObservableCollection<int>).[i] <- x

      test <@ vm.Dispatches = [ Replaced ([ m.[i] ], [ x ], i) ] @>
    }


  [<Fact>]
  let ``when the view moves an item, should dispatch the message from update`` () =
    Property.check <| property {
      let! name = GenX.auto<string>
      let! m = genItemsMin 2
      let! i = Gen.int32 (Range.constant 0 (m.Length - 1))
      let! j' = Gen.int32 (Range.constant 0 (m.Length - 2))
      let j = if j' >= i then j' + 1 else j' // any index but i

      let vm = TestVm(m, binding name)
      (vm.Get name : ObservableCollection<int>).Move (i, j)

      test <@ vm.Dispatches = [ Moved ([ m.[i] ], i, j) ] @>
    }


  [<Fact>]
  let ``when the view clears the collection, should dispatch the message from update`` () =
    Property.check <| property {
      let! name = GenX.auto<string>
      let! m = genItems

      let vm = TestVm(m, binding name)
      (vm.Get name : ObservableCollection<int>).Clear ()

      test <@ vm.Dispatches = [ Cleared ] @>
    }


  [<Fact>]
  let ``when the view changes the collection, update should receive the current model`` () =
    Property.check <| property {
      let! name = GenX.auto<string>
      let! items = genItems
      let! other1 = GenX.auto<string>
      let! other2 = GenX.auto<string>
      let! x = genNewItem

      let m1 = { Items = items; Other = other1 }
      let m2 = { m1 with Other = other2 }
      let binding = name |> Binding.twoWaySeqLazy((fun (m: Model) -> m.Items), (=), id, (=), id, (fun args m -> (toChange args, m)))
      let vm = TestVm(m1, binding)
      let collection : ObservableCollection<int> = vm.Get name

      vm.UpdateModel m2
      collection.Add x

      test <@ vm.Dispatches = [ Added ([ x ], items.Length), m2 ] @>
    }


  [<Fact>]
  let ``given equals returns false, when the model is updated, the collection should follow the model`` () =
    Property.check <| property {
      let! name = GenX.auto<string>
      let! m1 = genItems
      let! m2 = genItems

      let binding = name |> Binding.twoWaySeqLazy(id, (fun _ _ -> false), id, (=), id, toChange)
      let vm = TestVm(m1, binding)
      let items : ObservableCollection<int> = vm.Get name

      vm.UpdateModel m2

      test <@ Seq.toList items = m2 @>
    }


  [<Fact>]
  let ``given equals returns true, when the model is updated, the collection should not change`` () =
    Property.check <| property {
      let! name = GenX.auto<string>
      let! m1 = genItems
      let! m2 = genItems

      let binding = name |> Binding.twoWaySeqLazy(id, (fun _ _ -> true), id, (=), id, toChange)
      let vm = TestVm(m1, binding)
      let items : ObservableCollection<int> = vm.Get name

      vm.UpdateModel m2

      test <@ Seq.toList items = m1 @>
    }


  [<Fact>]
  let ``given equals returns false and update receives the model, when the model is updated, the collection should follow the model`` () =
    Property.check <| property {
      let! name = GenX.auto<string>
      let! m1 = genItems
      let! m2 = genItems

      let binding = name |> Binding.twoWaySeqLazy(id, (fun _ _ -> false), id, (=), id, (fun args m -> toChange args, m))
      let vm = TestVm(m1, binding)
      let items : ObservableCollection<int> = vm.Get name

      vm.UpdateModel m2

      test <@ Seq.toList items = m2 @>
    }


  [<Fact>]
  let ``given equals returns true and update receives the model, when the model is updated, the collection should not change`` () =
    Property.check <| property {
      let! name = GenX.auto<string>
      let! m1 = genItems
      let! m2 = genItems

      let binding = name |> Binding.twoWaySeqLazy(id, (fun _ _ -> true), id, (=), id, (fun args m -> toChange args, m))
      let vm = TestVm(m1, binding)
      let items : ObservableCollection<int> = vm.Get name

      vm.UpdateModel m2

      test <@ Seq.toList items = m1 @>
    }


  /// Updates the model with a model that has the same (reference-equal) sequence, which a lazy binding does not merge.
  /// The IDs are retrieved when the collection is merged.
  let private testSameSequenceIsNotMerged (createBinding: (int -> int) -> string -> Binding<Model, 'msg>) =
    Property.check <| property {
      let! name = GenX.auto<string>
      let! items = genNonEmptyItems
      let! other1 = GenX.auto<string>
      let! other2 = GenX.auto<string>

      let getIdTracker = InvokeTester<int, int> id
      let vm = TestVm({ Items = items; Other = other1 }, createBinding getIdTracker.Fn name)
      let _ : ObservableCollection<int> = vm.Get name
      let count = getIdTracker.Count

      vm.UpdateModel { Items = items; Other = other2 }

      test <@ getIdTracker.Count = count @>
    }


  [<Fact>]
  let ``when the model is updated with the same sequence, should not merge`` () =
    testSameSequenceIsNotMerged (fun getId -> Binding.twoWaySeq((fun (m: Model) -> m.Items), (=), getId, toChange))


  [<Fact>]
  let ``when the model is updated with the same sequence and update receives the model, should not merge`` () =
    testSameSequenceIsNotMerged (fun getId -> Binding.twoWaySeq((fun (m: Model) -> m.Items), (=), getId, (fun args m -> toChange args, m)))


  [<Fact>]
  let ``when the model is updated, should not dispatch and the collection should follow the model`` () =
    Property.check <| property {
      let! name = GenX.auto<string>
      let! m1 = genItems
      let! m2 = genItems

      let vm = TestVm(m1, binding name)
      let items : ObservableCollection<int> = vm.Get name

      vm.UpdateModel m2

      test <@ vm.Dispatches = [] @>
      test <@ Seq.toList items = m2 @>
    }


  [<Fact>]
  let ``when the model is updated with changed items, should not dispatch and the collection should contain the changed items`` () =
    Property.check <| property {
      let! name = GenX.auto<string>
      let! ids = genNonEmptyItems

      let m1 = ids |> List.map (fun id -> id, 0)
      let m2 = ids |> List.map (fun id -> id, 1)
      let binding = name |> Binding.twoWaySeq(id, (=), fst, fun (args: NotifyCollectionChangedEventArgs) -> args.Action)
      let vm = TestVm(m1, binding)
      let items : ObservableCollection<int * int> = vm.Get name

      vm.UpdateModel m2

      test <@ vm.Dispatches = [] @>
      test <@ Seq.toList items = m2 @>
    }


  [<Fact>]
  let ``when the view changes the collection after the model was updated, should dispatch the message from update`` () =
    Property.check <| property {
      let! name = GenX.auto<string>
      let! m1 = genItems
      let! m2 = genItems
      let! x = genNewItem

      let vm = TestVm(m1, binding name)
      let items : ObservableCollection<int> = vm.Get name

      vm.UpdateModel m2
      items.Add x

      test <@ vm.Dispatches = [ Added ([ x ], m2.Length) ] @>
    }


  [<Fact>]
  let ``when the model is updated after the view changed the collection, the collection should follow the model`` () =
    Property.check <| property {
      let! name = GenX.auto<string>
      let! m1 = genNonEmptyItems // so that m2 is never the same (reference-equal) sequence, which a lazy binding does not merge
      let! m2 = genItems
      let! x = genNewItem

      let vm = TestVm(m1, binding name)
      let items : ObservableCollection<int> = vm.Get name

      items.Add x
      vm.UpdateModel m2

      test <@ Seq.toList items = m2 @>
    }


  [<Fact>]
  let ``when the model cannot be merged into the collection, should still dispatch the changes made by the view afterwards`` () =
    let name = "Items"
    let vm = TestVm([ 1; 2 ], binding name)
    let items : ObservableCollection<int> = vm.Get name

    let failed = try vm.UpdateModel [ 3; 3 ]; false with _ -> true // the ids are not unique
    items.Add 4

    test <@ failed @>
    test <@ vm.Dispatches = [ Added ([ 4 ], 2) ] @>


  [<Fact>]
  let ``when the model is updated to remove all items, should not dispatch`` () =
    let name = "Items"
    let vm = TestVm([ 1; 2; 3 ], binding name)
    let items : ObservableCollection<int> = vm.Get name

    vm.UpdateModel []

    test <@ vm.Dispatches = [] @>
    test <@ Seq.toList items = [] @>


  [<Fact>]
  let ``when the model is updated to move an item, should not dispatch`` () =
    let name = "Items"
    let vm = TestVm([ 1; 2; 3 ], binding name)
    let items : ObservableCollection<int> = vm.Get name

    vm.UpdateModel [ 2; 3; 1 ]

    test <@ vm.Dispatches = [] @>
    test <@ Seq.toList items = [ 2; 3; 1 ] @>


  [<Fact>]
  let ``when the model accepts the changes made by the view, the collection should stay equal to the model`` () =
    Property.check <| property {
      let! name = GenX.auto<string>
      let! m = genNonEmptyItems

      let vm = LoopVm(m, apply, binding name)
      let items : ObservableCollection<int> = vm.Get name
      let reference = ObservableCollection<int> m
      let both f =
        f items
        f reference

      both (fun c -> c.Add 1001)
      both (fun c -> c.Insert (0, 1002))
      both (fun c -> c.RemoveAt (c.Count / 2))
      both (fun c -> c.[0] <- 1003)
      both (fun c -> c.Move (0, c.Count - 1))
      both (fun c -> c.Clear ())
      both (fun c -> c.Add 1004)
      flushDispatcher ()

      test <@ Seq.toList items = Seq.toList reference @>
      test <@ vm.Current = Seq.toList reference @>
    }


  [<Fact>]
  let ``when the model rejects a change made by the view, the change should be undone`` () =
    Property.check <| property {
      let! name = GenX.auto<string>
      let! m = genItems
      let! x = genNewItem

      let vm = LoopVm(m, (fun _ m -> m), binding name)
      let items : ObservableCollection<int> = vm.Get name
      items.CollectionChanged.Add ignore // WPF adds a handler too, and the collection throws if it is modified in a handler then

      items.Add x
      flushDispatcher ()

      test <@ Seq.toList items = m @>
    }


  [<Fact>]
  let ``when the model adjusts a change made by the view, the collection should follow the model`` () =
    Property.check <| property {
      let! name = GenX.auto<string>
      let! m = genItems
      let! x = genNewItem

      let update change m =
        match change with
        | Added (items, i) -> apply (Added (items |> List.map (fun x -> if x < 5000 then x + 5000 else x), i)) m
        | _ -> m
      let vm = LoopVm(m, update, binding name)
      let items : ObservableCollection<int> = vm.Get name
      items.CollectionChanged.Add ignore // WPF adds a handler too, and the collection throws if it is modified in a handler then

      items.Add x
      flushDispatcher ()

      test <@ vm.Current = m @ [ x + 5000 ] @>
      test <@ Seq.toList items = vm.Current @>
    }



module TwoWay =


  [<Fact>]
  let ``when retrieved, should always return the value returned by get`` () =
    Property.check <| property {
      let! name = GenX.auto<string>
      let! m1 = GenX.auto<int>
      let! m2 = GenX.auto<int>

      let get = string<int>
      let set _ _ = ()

      let binding = twoWay get set name
      let vm = TestVm(m1, binding)

      test <@ vm.Get name = get m1 @>

      vm.UpdateModel m2

      test <@ vm.Get name = get m2 @>
  }


  [<Fact>]
  let ``when model is updated, should trigger PC once iff the return value of get changes`` () =
    Property.check <| property {
      let! name = GenX.auto<string>
      let! m1 = GenX.auto<int>
      let! m2 = GenX.auto<int>

      let get = string<int>
      let set _ _ = ()

      let binding = twoWay get set name
      let vm = TestVm(m1, binding)

      vm.UpdateModel m2
      test <@ vm.NumPcTriggersFor name = if get m1 = get m2 then 0 else 1 @>
  }


  [<Fact>]
  let ``when set, should call dispatch once with the value returned by set`` () =
    Property.check <| property {
      let! name = GenX.auto<string>
      let! m = GenX.auto<int>
      let! p = GenX.auto<string>

      let get = string
      let set (p: string) (m: int) = string m + p

      let binding = twoWay get set name
      let vm = TestVm(m, binding)

      vm.Set name p

      test <@ vm.Dispatches = [set p m] @>
    }



module TwoWayValidate =


  [<Fact>]
  let ``when retrieved, should always return the value returned by get`` () =
    Property.check <| property {
      let! name = GenX.auto<string>
      let! m1 = GenX.auto<int>
      let! m2 = GenX.auto<int>

      let get = string<int>
      let set _ _ = ()
      let validate _ = ValueNone

      let binding = twoWayValidate name get set validate
      let vm = TestVm(m1, binding)

      test <@ vm.Get name = get m1 @>

      vm.UpdateModel m2

      test <@ vm.Get name = get m2 @>
  }


  [<Fact>]
  let ``when model is updated, should trigger PC once iff the return value of get changes`` () =
    Property.check <| property {
      let! name = GenX.auto<string>
      let! m1 = GenX.auto<int>
      let! m2 = GenX.auto<int>

      let get = string<int>
      let set _ _ = ()
      let validate _ = ValueNone

      let binding = twoWayValidate name get set validate
      let vm = TestVm(m1, binding)

      vm.UpdateModel m2

      test <@ vm.NumPcTriggersFor name = if get m1 = get m2 then 0 else 1 @>
  }


  [<Fact>]
  let ``when set, should call dispatch once with the value returned by set`` () =
    Property.check <| property {
      let! name = GenX.auto<string>
      let! m = GenX.auto<int>
      let! p = GenX.auto<string>

      let get = string
      let set (p: string) (m: int) = string m + p
      let validate _ = ValueNone

      let binding = twoWayValidate name get set validate
      let vm = TestVm(m, binding)

      vm.Set name p

      test <@ vm.Dispatches = [set p m] @>
    }


  [<Fact>]
  let ``when model is updated, should trigger ErrorsChanged iff the value returned by validate changes`` () =
    Property.check <| property {
      let! name = GenX.auto<string>
      let! m1 = GenX.auto<int>
      let! m2 = GenX.auto<int>

      let get _ = ()
      let set _ _ = ()
      let validate m = if m < 0 then ValueSome (string m) else ValueNone

      let binding = twoWayValidate name get set validate
      let vm = TestVm(m1, binding)

      vm.UpdateModel m2

      test <@ vm.NumEcTriggersFor name = if validate m1 = validate m2 then 0 else 1 @>
    }


  [<Fact>]
  let ``when model is updated, should trigger NotifyPropertyChanged on HasErrors iff the value returned by validate changes`` () =
    Property.check <| property {
      let! name = GenX.auto<string>
      let! m1 = GenX.auto<int>
      let! m2 = GenX.auto<int>

      let get _ = ()
      let set _ _ = ()
      let validate m = if m < 0 then ValueSome (string m) else ValueNone

      let binding = twoWayValidate name get set validate
      let vm = TestVm(m1, binding)

      vm.UpdateModel m2

      test <@ vm.NumPcTriggersFor "HasErrors" = if (validate m1 |> ValueOption.isNone) = (validate m2 |> ValueOption.isNone) then 0 else 1 @>
    }


  [<Fact>]
  let ``when validate returns ValueNone, HasErrors should return false and GetErrors should return an empty collection`` () =
    Property.check <| property {
      let! name = GenX.auto<string>
      let! m1 = GenX.auto<int>
      let! m2 = GenX.auto<int>

      let get _ = ()
      let set _ _ = ()
      let validate _ = ValueNone

      let binding = twoWayValidate name get set validate
      let vm = TestVm(m1, binding)
      let vm' = vm :> INotifyDataErrorInfo

      test <@ vm'.HasErrors = false @>
      test <@ vm'.GetErrors name |> Seq.cast |> Seq.isEmpty @>

      vm.UpdateModel m2

      test <@ vm'.HasErrors = false @>
      test <@ vm'.GetErrors name |> Seq.cast |> Seq.isEmpty @>
    }


  [<Fact>]
  let ``when validate returns ValueSome, HasErrors should return true and GetErrors should return a collection with a single element equal to the inner value returned by validate`` () =
    Property.check <| property {
      let! name = GenX.auto<string>
      let! m1 = GenX.auto<int>
      let! m2 = GenX.auto<int>

      let get _ = ()
      let set _ _ = ()
      let validate m = ValueSome (string<int> m)

      let binding = twoWayValidate name get set validate
      let vm = TestVm(m1, binding)
      let vm' = vm :> INotifyDataErrorInfo

      test <@ vm'.HasErrors = true @>
      test <@ vm'.GetErrors name |> Seq.cast |> Seq.toList = [(validate m1).Value] @>

      vm.UpdateModel m2

      test <@ vm'.HasErrors = true @>
      test <@ vm'.GetErrors name |> Seq.cast |> Seq.toList = [(validate m2).Value] @>
    }


  [<Fact>]
  let ``when validate returns no ValueNone after returning ValueSome, HasErrors should return false and GetErrors should return an empty collection`` () =
    Property.check <| property {
      let! name = GenX.auto<string>
      let! m1 = GenX.auto<int>
      let! m2 = GenX.auto<int> |> GenX.notEqualTo m1

      let get _ = ()
      let set _ _ = ()
      let validate m =
        if m = m1
        then ValueSome (string<int> m)
        else ValueNone

      let binding = twoWayValidate name get set validate
      let vm = TestVm(m1, binding)
      let vm' = vm :> INotifyDataErrorInfo

      test <@ vm'.HasErrors = true @>
      test <@ vm'.GetErrors name |> Seq.cast |> Seq.toList = [(validate m1).Value] @>

      vm.UpdateModel m2

      test <@ vm'.HasErrors = false @>
      test <@ vm'.GetErrors name |> Seq.cast |> Seq.isEmpty @>
    }



module Cmd =


  [<Fact>]
  let ``the retrieved command's Execute should call dispatch once with the inner value returned by exec`` () =
    Property.check <| property {
      let! name = GenX.auto<string>
      let! m = GenX.auto<int>
      let! p = GenX.auto<obj> |> GenX.withNull

      let exec m = if m < 0 then ValueNone else ValueSome (string m)
      let canExec m = m < 0

      let binding = cmd exec canExec name
      let vm = TestVm(m, binding)

      (vm.Get name : ICommand).Execute(p)

      match exec m with
      | ValueSome msg -> test <@ vm.Dispatches = [msg] @>
      | ValueNone -> test <@ vm.Dispatches = [] @>
    }


  [<Fact>]
  let ``the retrieved command's CanExecute should return the value returned by canExec`` () =
    Property.check <| property {
      let! name = GenX.auto<string>
      let! m = GenX.auto<int>
      let! p = GenX.auto<obj> |> GenX.withNull

      let exec m = if m < 0 then ValueNone else ValueSome (string m)
      let canExec m = m < 0

      let binding = cmd exec canExec name
      let vm = TestVm(m, binding)

      test <@ (vm.Get name : ICommand).CanExecute(p) = canExec m @>
    }


  [<Fact>]
  let ``when model is updated, should trigger CanExecuteChanged iff the output of canExec changes`` () =
    Property.check <| property {
      let! name = GenX.auto<string>
      let! m1 = GenX.auto<int>
      let! m2 = GenX.auto<int>

      let exec m = if m < 0 then ValueNone else ValueSome (string m)
      let canExec m = m < 0

      let binding = cmd exec canExec name
      let vm = TestVm(m1, binding)

      vm.TrackCecTriggersFor name
      vm.UpdateModel m2

      test <@ vm.NumCecTriggersFor name = if canExec m1 = canExec m2 then 0 else 1 @>
    }


  [<Fact>]
  let ``when model is updated, should never trigger PC`` () =
    Property.check <| property {
      let! name = GenX.auto<string>
      let! m1 = GenX.auto<int>
      let! m2 = GenX.auto<int>

      let exec m = if m < 0 then ValueNone else ValueSome (string m)
      let canExec m = m < 0

      let binding = cmd exec canExec name
      let vm = TestVm(m1, binding)

      vm.UpdateModel m2

      test <@ vm.NumPcTriggersFor name = 0 @>
    }



module CmdParam =


  [<Fact>]
  let ``the retrieved command's Execute should call dispatch once with the inner value returned by exec`` () =
    Property.check <| property {
      let! name = GenX.auto<string>
      let! m = GenX.auto<int>
      let! p = GenX.auto<string>
      let! autoRequery = Gen.bool

      let exec (p: string) m = if p.Length + m < 0 then ValueNone else ValueSome (string m + p)
      let canExec (p: string) m = p.Length + m < 0

      let binding = cmdParam name exec canExec autoRequery
      let vm = TestVm(m, binding)

      (vm.Get name : ICommand).Execute(p)

      match exec p m with
      | ValueSome msg -> test <@ vm.Dispatches = [msg] @>
      | ValueNone -> test <@ vm.Dispatches = [] @>
    }


  [<Fact>]
  let ``the retrieved command's CanExecute should return the value returned by canExec`` () =
    Property.check <| property {
      let! name = GenX.auto<string>
      let! m = GenX.auto<int>
      let! p = GenX.auto<string>
      let! autoRequery = Gen.bool

      let exec (p: string) m = if p.Length + m < 0 then ValueNone else ValueSome (string m + p)
      let canExec (p: string) m = p.Length + m < 0

      let binding = cmdParam name exec canExec autoRequery
      let vm = TestVm(m, binding)

      test <@ (vm.Get name : ICommand).CanExecute(p) = canExec p m @>
    }


  [<Fact>]
  let ``when model is updated, should always trigger CanExecuteChanged`` () =
    Property.check <| property {
      let! name = GenX.auto<string>
      let! m1 = GenX.auto<int>
      let! m2 = GenX.auto<int>
      let! autoRequery = Gen.bool

      let exec (p: string) m = if p.Length + m < 0 then ValueNone else ValueSome (string m + p)
      let canExec (p: string) m = p.Length + m < 0

      let binding = cmdParam name exec canExec autoRequery
      let vm = TestVm(m1, binding)

      vm.TrackCecTriggersFor name
      vm.UpdateModel m2

      test <@ vm.NumCecTriggersFor name = 1 @>
    }


  [<Fact>]
  let ``when model is updated, should never trigger PC`` () =
    Property.check <| property {
      let! name = GenX.auto<string>
      let! m1 = GenX.auto<int>
      let! m2 = GenX.auto<int>
      let! autoRequery = Gen.bool

      let exec (p: string) m = if p.Length + m < 0 then ValueNone else ValueSome (string m + p)
      let canExec (p: string) m = p.Length + m < 0

      let binding = cmdParam name exec canExec autoRequery
      let vm = TestVm(m1, binding)

      vm.UpdateModel m2

      test <@ vm.NumPcTriggersFor name = 0 @>
    }



module SubModel =


  [<Fact>]
  let ``when retrieved and getModel returns ValueSome, should return a ViewModel whose CurrentModel is the inner value returned by getModel`` () =
    Property.check <| property {
      let! name = GenX.auto<string>
      let! m1 = GenX.auto<byte * int>
      let! m2 = GenX.auto<byte * int>
      let! sticky = Gen.bool

      let getModel (m: byte * int) = (snd m) / 2 |> ValueSome
      let toMsg _ = ()

      let binding = subModel name getModel toMsg [] sticky
      let vm = TestVm(m1, binding)

      test <@ (vm.Get name : IViewModel<int, obj>).CurrentModel = (getModel m1).Value @>

      vm.UpdateModel m2

      test <@ (vm.Get name : IViewModel<int, obj>).CurrentModel = (getModel m2).Value @>
    }


  [<Fact>]
  let ``when retrieved initially and getModel returns ValueNone, should return null`` () =
    Property.check <| property {
      let! name = GenX.auto<string>
      let! m = GenX.auto<byte * int>
      let! sticky = Gen.bool

      let getModel _ = ValueNone
      let toMsg _ = ()

      let binding = subModel name getModel toMsg [] sticky
      let vm = TestVm(m, binding)

      test <@ vm.Get name |> isNull @>
    }


  [<Fact>]
  let ``when retrieved after update and getModel changes between ValueSome and ValueNone, should return null if sticky is false, otherwise the last non-null value`` () =
    Property.check <| property {
      let! name = GenX.auto<string>
      let! m1 = GenX.auto<byte * int>
      let! m2 = GenX.auto<byte * int> |> GenX.notEqualTo m1
      let! m3 = GenX.auto<byte * int> |> GenX.notEqualTo m1  |> GenX.notEqualTo m2
      let! sticky = Gen.bool

      let getModel (m: byte * int) =
        if m = m1 then (snd m) / 2 |> ValueSome
        elif m = m2 then ValueNone
        elif m = m3 then (snd m) / 3 |> ValueSome
        else failwith "Should never happen"
      let toMsg _ = ()

      let binding = subModel name getModel toMsg [] sticky
      let vm = TestVm(m1, binding)

      test <@ (vm.Get name : IViewModel<int, obj>).CurrentModel = (getModel m1).Value @>

      vm.UpdateModel m2

      if sticky then
        test <@ (vm.Get name : IViewModel<int, obj>).CurrentModel = (getModel m1).Value @>
      else
        test <@ vm.Get name |> isNull @>

      vm.UpdateModel m3

      test <@ (vm.Get name : IViewModel<int, obj>).CurrentModel = (getModel m3).Value @>
    }


  [<Fact>]
  let ``when model is updated, should trigger PC once iff getModel changes from ValueNone to ValueSome, or from ValueSome to ValueNone when sticky is false`` () =
    Property.check <| property {
      let! name = GenX.auto<string>
      let! m1 = GenX.auto<byte * int>
      let! m2 = GenX.auto<byte * int> |> GenX.notEqualTo m1
      let! sticky = Gen.bool

      let getModel (m: byte * int) = if snd m < 0 then ValueNone else (snd m) / 2 |> ValueSome
      let toMsg _ = ()

      let binding = subModel name getModel toMsg [] sticky
      let vm = TestVm(m1, binding)

      vm.UpdateModel m2

      let wasSome = (getModel m1).IsSome
      let wasNone = (getModel m1).IsNone
      let isSome = (getModel m2).IsSome
      let isNone = (getModel m2).IsNone
      test <@ vm.NumPcTriggersFor name =
                if wasNone && isSome then 1
                elif wasSome && isNone && not sticky then 1
                else 0 @>
    }


  [<Fact>]
  let ``smoke test: when a sub-model OneWay binding is retrieved, returns the value returned by get`` () =
    Property.check <| property {
      let! name = GenX.auto<string>
      let! subName = GenX.auto<string>
      let! m = GenX.auto<byte * int>
      let! sticky = Gen.bool

      let getModel = snd >> ValueSome
      let toMsg _ = ()
      let subGet = string<int>

      let subBinding = oneWay subGet subName
      let binding = subModel name getModel toMsg [subBinding] sticky
      let vm = TestVm(m, binding)

      test <@ (vm.Get name : DynamicViewModel<int, obj>).Get subName = ((getModel m).Value |> subGet) @>
    }


  [<Fact>]
  let ``smoke test: when a sub-model TwoWay binding is set, dispatches the value returned by set transformed by toMsg`` () =
    Property.check <| property {
      let! name = GenX.auto<string>
      let! subName = GenX.auto<string>
      let! m = GenX.auto<byte * int>
      let! p = GenX.auto<string>
      let! sticky = Gen.bool

      let getModel : byte * int -> int voption = snd >> ValueSome
      let toMsg = String.length
      let subGet : int -> string = string
      let subSet (p: string) (m: int) = p + string m

      let subBinding = twoWay subGet subSet subName
      let binding = subModel name getModel toMsg [subBinding] sticky
      let vm = TestVm(m, binding)

      (vm.Get name : DynamicViewModel<int, string>).Set subName p

      test <@ vm.Dispatches = [subSet p (getModel m).Value |> toMsg] @>
    }


  [<Fact>]
  let ``setMsgWithModel given current model after new submodel created`` () =
    Property.check <| property {
      let! name = GenX.auto<string>
      let! subName = GenX.auto<string>
      let! initialModel = GenX.auto<int>
      let! newModel = GenX.auto<int> |> GenX.notEqualTo initialModel

      let subBinding = cmd ValueSome (fun _ -> true) subName
      let binding =
        Binding.SubModel.opt (fun () -> [subBinding]) name
        |> Binding.mapModel (fun m -> if m <> initialModel then Some m else None)
        |> Binding.setMsgWithModel id
      let vm = TestVm(initialModel, binding)

      vm.UpdateModel newModel
      let subVm = vm.Get name : DynamicViewModel<int, int>
      let command = subVm.Get subName : ICommand
      command.Execute(true)

      test <@ vm.Dispatches = [newModel] @>
    }


module SubModelSeq =

  let private testObservableCollectionContainsExpectedItems (vm: DynamicViewModel<Guid list, (Guid * obj)>) name expected =
    let actual =
      vm.Get name
      |> unbox<ObservableCollection<DynamicViewModel<Guid, obj>>>
      |> Seq.map IViewModel.currentModel
      |> Seq.toList
    test <@ expected = actual @>

  [<Fact>]
  let ``when retrieved, should return an ObservableCollection with ViewModels whose CurrentModel is the corresponding value returned by getModels`` () =
    Property.check <| property {
      let! name = GenX.auto<string>
      let! m = GenX.auto<Guid list>

      let getModels = id
      let getId = id
      let toMsg = id

      let binding = subModelSeq name getModels getId toMsg []
      let vm = TestVm(m, binding)

      testObservableCollectionContainsExpectedItems vm name m
    }


  [<Fact>]
  let ``when model is updated, should never trigger PC`` () =  // because this binding should only trigger CC
    Property.check <| property {
      let! name = GenX.auto<string>
      let! m1 = GenX.auto<Guid list>
      let! m2 = GenX.auto<Guid list>

      let getModels = id
      let getId = id
      let toMsg = id

      let binding = subModelSeq name getModels getId toMsg []
      let vm = TestVm(m1, binding)

      vm.UpdateModel m2

      test <@ vm.NumPcTriggersFor name = 0 @>
    }


  [<Fact>]
  let ``given elements are the same, when model is updated, should not trigger CC`` () =
    Property.check <| property {
      let! name = GenX.auto<string>
      let! m = GenX.auto<Guid list>

      let getModels = id
      let getId = id
      let toMsg = id

      let binding = subModelSeq name getModels getId toMsg []
      let vm = TestVm(m, binding)

      vm.TrackCcTriggersFor name

      vm.UpdateModel m

      test <@ vm.NumCcTriggersFor name = 0 @>
    }


  [<Fact>]
  let ``smoke test: when a sub-model OneWay binding is retrieved, returns the value returned by get`` () =
    Property.check <| property {
      let! name = GenX.auto<string>
      let! subName = GenX.auto<string>
      let! m = GenX.auto<Guid list>

      let getModels = id
      let getId = id
      let toMsg = id
      let subGet = string

      let subBinding = oneWay subGet subName
      let binding = subModelSeq name getModels getId toMsg [subBinding]
      let vm = TestVm(m, binding)

      let actual =
        vm.Get name
        |> unbox<ObservableCollection<DynamicViewModel<Guid, obj>>>
        |> Seq.map (fun vm -> vm.Get subName |> unbox<string>)
        |> Seq.toList

      let expected = getModels m |> Seq.map subGet |> Seq.toList
      test <@ expected = actual @>
    }


  [<Fact>]
  let ``smoke test: when a sub-model TwoWay binding is set, dispatches the value returned by set transformed by toMsg`` () =
    Property.check <| property {
      let! name = GenX.auto<string>
      let! subName = GenX.auto<string>
      let! m = GenX.auto<Guid list>
      let! p = GenX.auto<string>

      let getModels = id
      let getId = string
      let toMsg (id: string, subMsg: string) = (id + subMsg).Length
      let subGet = string
      let subSet (p: string) (m: Guid) = p + string m

      let subBinding = twoWay subGet subSet subName
      let binding = subModelSeq name getModels getId toMsg [subBinding]
      let vm = TestVm(m, binding)

      vm.Get name
      |> unbox<ObservableCollection<DynamicViewModel<Guid, string>>>
      |> Seq.iter (fun vm -> vm.Set subName p)

      let expected = m |> getModels |> List.map (fun m -> (getId m, subSet p m) |> toMsg)
      test <@ expected = vm.Dispatches @>
    }



module SubModelSelectedItem =


  [<Fact>]
  let ``Should return the VM corresponding to the ID that has been set`` () =
    Property.check <| property {
      let! subModelSeqName = GenX.auto<string>
      let! selectedItemName = GenX.auto<string> |> GenX.notEqualTo subModelSeqName
      let! m = GenX.auto<int * Guid list>
      let! selectedSubModel =
        match snd m with
        | [] -> Gen.constant ValueNone
        | xs -> Gen.item xs |> Gen.map ValueSome

      let getModels : int * Guid list -> Guid list = snd
      let getId : Guid -> string = string
      let toMsg = snd

      let get _ = selectedSubModel |> ValueOption.map getId
      let set _ _ = ()

      let subModelSeqBinding = subModelSeq subModelSeqName getModels getId toMsg []
      let selectedItemBinding = subModelSelectedItem selectedItemName subModelSeqName get set

      let vm = TestVm(m, [subModelSeqBinding; selectedItemBinding])

      match selectedSubModel with
      | ValueNone ->
          test <@ vm.Get selectedItemName = null @>
      | ValueSome sm ->
          test <@ (vm.Get selectedItemName |> unbox<IViewModel<Guid, unit>>) |> Option.ofObj |> Option.map (fun vm -> vm.CurrentModel)
                   = (m |> getModels |> List.tryFind (fun x -> getId x = getId sm))
               @>
    }


  [<Fact>]
  let ``when set, should dispatch the message returned by set`` () =
    Property.check <| property {
      let! subModelSeqName = GenX.auto<string>
      let! selectedItemName = GenX.auto<string> |> GenX.notEqualTo subModelSeqName
      let! m = GenX.auto<int * Guid list>
      let! selectedSubModel =
        match snd m with
        | [] -> Gen.constant ValueNone
        | xs -> Gen.item xs |> Gen.map ValueSome

      let getModels : int * Guid list -> Guid list = snd
      let getId : Guid -> string = string
      let toMsg = snd

      let get _ = selectedSubModel |> ValueOption.map getId
      let set (p: string voption) (m: int * Guid list) =
        p |> ValueOption.map (String.length >> (+) (fst m))

      let subModelSeqBinding = subModelSeq subModelSeqName getModels getId toMsg []
      let selectedItemBinding = subModelSelectedItem selectedItemName subModelSeqName get set

      let vm = TestVm(m, [subModelSeqBinding; selectedItemBinding])

      let selectedVm =
        selectedSubModel |> ValueOption.bind (fun sm ->
          vm.Get subModelSeqName
          |> unbox<ObservableCollection<DynamicViewModel<Guid, int voption>>>
          |> Seq.tryFind (fun vm -> vm |> IViewModel.currentModel |> getId = getId sm)
          |> ValueOption.ofOption
        )
        |> ValueOption.toObj

      vm.Set selectedItemName selectedVm

      test <@ vm.Dispatches = [ set (selectedSubModel |> ValueOption.map getId) m ] @>
    }

  [<Fact>]
  let ``attempting to select a nonexistent item throws RuntimeBinderException`` () =
    let selectedItemName = "Foo"
    let subModelSeqName = "Bar"
    let bindings =
      [ selectedItemName |> Binding.subModelSelectedItem (subModelSeqName, Some, ignore)
        subModelSeqName |> Binding.subModelSeq ((fun _ -> []), ignore, (fun () -> [])) ]
    let mutable error : string option = None
    let loggingArgs =
      { LoggingViewModelArgs.none
        with
          log =
            { new Microsoft.Extensions.Logging.ILogger
              with
                member _.BeginScope _ = { new IDisposable with member _.Dispose() = () }
                member _.IsEnabled _ = true
                member _.Log (_, _, state, ex, formatter) = error <- formatter.Invoke(state, ex) |> Some } }
    let viewModelArgs = ViewModelArgs.create 0.0 ignore "main" loggingArgs
    let vm = DynamicViewModel(viewModelArgs, bindings)

    raises<Microsoft.CSharp.RuntimeBinder.RuntimeBinderException> <@ vm.Get selectedItemName @>
    test <@ error.Value.Contains "TryGetMember FAILED: Failed to find an element" @>



module CacheEffect =

  [<Fact>]
  let ``model mapping called exactly once when Get called twice`` () =

    Property.check <| property {
      let! name = GenX.auto<string>
      let! model = GenX.auto<int>
      let! bindingComponsitionOrder = Gen.bool

      let mapping = InvokeTester id
      let cachingAndMapping =
        if bindingComponsitionOrder
        then Binding.mapModel mapping.Fn >> Binding.addCaching
        else Binding.addCaching >> Binding.mapModel mapping.Fn
      let binding =
        name
        |> Binding.OneWay.id
        |> cachingAndMapping
      let vm = TestVm(model, binding)

      vm.Get name |> ignore // populate cache
      vm.Get name |> ignore

      test <@ 1 = mapping.Count @>
    }


  [<Fact>]
  let ``second Get returns new model after first Get and then Update`` () =
    let name = ""
    let model = 0
    let newModel = 1
    let binding =
      name
      |> Binding.OneWay.id
      |> Binding.addCaching
    let vm = TestVm(model, binding)

    vm.Get name |> ignore   // populate cache
    vm.UpdateModel newModel // clear cache
    let actual = vm.Get name |> unbox

    test <@ newModel = actual @>


  [<Fact>]
  let ``cache not cleared on Set`` () =
    let name = ""
    let initialModel = 0
    let newModel = 1
    let mapping = InvokeTester (fun x -> x)
    let binding =
      name
      |> Binding.TwoWay.id
      |> Binding.mapModel mapping.Fn
      |> Binding.addCaching
    let vm = TestVm(initialModel, binding)

    vm.Get name |> ignore // populate cache
    vm.Set name newModel
    mapping.Reset()       // Set calls mapping function, so reset count
    let actual = vm.Get name |> unbox

    test <@ initialModel = actual @>
    test <@ 0 = mapping.Count @>



module LazyEffect =

  [<Fact>]
  let ``model mapping called exactly once on initialize`` () =
    let name = ""
    let model = 0
    let mapping = InvokeTester id
    let binding =
      name
      |> Binding.TwoWay.id<int>
      |> Binding.addLazy (=)
      |> Binding.addLazy (=)
      |> Binding.mapModel mapping.Fn

    TestVm(model, binding) |> ignore

    test <@ 1 = mapping.Count @>


  [<Fact>]
  let ``model mapping called exactly twice on update when new model is equal`` () =
    let name = ""
    let model = 0
    let mapping = InvokeTester id
    let binding =
      name
      |> Binding.TwoWay.id<int>
      |> Binding.addLazy (=)
      |> Binding.addLazy (=)
      |> Binding.mapModel mapping.Fn
    let vm = TestVm(model, binding)
    mapping.Reset ()

    vm.UpdateModel model

    test <@ 2 = mapping.Count @>


  [<Fact>]
  let ``model mapping called exactly twice on update when new model is unequal`` () =
    let name = ""
    let initialModel = 0
    let newModel = 1
    let mapping = InvokeTester id
    let binding =
      name
      |> Binding.TwoWay.id<int>
      |> Binding.addLazy (=)
      |> Binding.addLazy (=)
      |> Binding.mapModel mapping.Fn
    let vm = TestVm(initialModel, binding)
    mapping.Reset ()

    vm.UpdateModel newModel

    test <@ 2 = mapping.Count @>



module AlterMsgStream =

  [<Fact>]
  let ``message stream alteration only invoked once when set called twice`` () =
    let name = ""
    let model = 0
    let get = ignore
    let set _ _ = ()
    let alteration = InvokeTester id
    let binding =
      twoWay get set name
      |> Binding.alterMsgStream alteration.Fn
    let vm = TestVm(model, binding)

    vm.Set name ()
    vm.Set name ()

    test <@ 1 = alteration.Count @>
