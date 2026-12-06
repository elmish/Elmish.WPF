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



type internal TwoWaySeqTModel = { Items: int list; Other: string }

/// A view model with a strongly-typed TwoWaySeqT binding, whose message depends on the whole model
type internal TwoWaySeqTVm(model: TwoWaySeqTModel) as this =
  inherit ViewModelBase<TwoWaySeqTModel, NotifyCollectionChangedAction * TwoWaySeqTModel>({ initialModel = model; dispatch = (fun x -> this.Dispatch x); loggingArgs = LoggingViewModelArgs.none })

  let dispatchMsgs = ResizeArray<NotifyCollectionChangedAction * TwoWaySeqTModel> ()

  member _.UpdateModel(m) = IViewModel.updateModel(this, m)

  member _.Items : ObservableCollection<int> =
    base.Get() (
      Binding.TwoWaySeqT.id (=) id
      >> Binding.mapModel (fun (m: TwoWaySeqTModel) -> m.Items)
      >> Binding.mapMsgWithModel (fun (args: NotifyCollectionChangedEventArgs) m -> args.Action, m))

  member private __.Dispatch x =
    dispatchMsgs.Add x

  member __.Dispatches =
    dispatchMsgs |> Seq.toList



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


module TwoWaySeq =


  let private binding name : Binding<int list, NotifyCollectionChangedAction> =
    name |> Binding.twoWaySeq(id, (=), id, (fun (args: NotifyCollectionChangedEventArgs) -> args.Action))


  [<Fact>]
  let ``when the view adds an item, should dispatch the message from update`` () =
    Property.check <| property {
      let! m = Gen.int32 (Range.constant 0 1000) |> Gen.list (Range.constant 0 20) |> Gen.map List.distinct
      let! x = Gen.int32 (Range.constant 1001 2000)

      let vm = TestVm<int list, NotifyCollectionChangedAction, ObservableCollection<int>>(m, binding)
      vm.GetProperty.Add x

      test <@ vm.Dispatches = [ NotifyCollectionChangedAction.Add ] @>
    }


  [<Fact>]
  let ``when the model is updated, should not dispatch and the collection should follow the model`` () =
    Property.check <| property {
      let! m1 = Gen.int32 (Range.constant 0 1000) |> Gen.list (Range.constant 0 20) |> Gen.map List.distinct
      let! m2 = Gen.int32 (Range.constant 0 1000) |> Gen.list (Range.constant 0 20) |> Gen.map List.distinct

      let vm = TestVm<int list, NotifyCollectionChangedAction, ObservableCollection<int>>(m1, binding)
      let items = vm.GetProperty

      vm.UpdateModel m2

      test <@ vm.Dispatches = [] @>
      test <@ Seq.toList items = m2 @>
    }


  [<Fact>]
  let ``when the view changes the collection of a strongly-typed binding, should dispatch the message from update`` () =
    Property.check <| property {
      let! items = Gen.int32 (Range.constant 0 1000) |> Gen.list (Range.constant 0 20) |> Gen.map List.distinct
      let! x = Gen.int32 (Range.constant 1001 2000)

      let m = { Items = items; Other = "" }
      let vm = TwoWaySeqTVm(m)
      vm.Items.Add x

      test <@ vm.Dispatches = [ NotifyCollectionChangedAction.Add, m ] @>
    }


  [<Fact>]
  let ``when the view changes the collection of a strongly-typed binding after the model was updated, update should receive the current model`` () =
    Property.check <| property {
      let! items1 = Gen.int32 (Range.constant 0 1000) |> Gen.list (Range.constant 0 20) |> Gen.map List.distinct
      let! items2 = Gen.int32 (Range.constant 0 1000) |> Gen.list (Range.constant 0 20) |> Gen.map List.distinct
      let! other = Gen.alphaNum |> Gen.string (Range.constant 1 5)
      let! x = Gen.int32 (Range.constant 1001 2000)

      let m1 = { Items = items1; Other = "" }
      let m2 = { Items = items2; Other = other }
      let vm = TwoWaySeqTVm(m1)
      let items = vm.Items

      vm.UpdateModel m2
      items.Add x

      test <@ vm.Dispatches = [ NotifyCollectionChangedAction.Add, m2 ] @>
    }


  [<Fact>]
  let ``when the model is updated, the collection of a strongly-typed binding should follow the model and not dispatch`` () =
    Property.check <| property {
      let! items1 = Gen.int32 (Range.constant 0 1000) |> Gen.list (Range.constant 0 20) |> Gen.map List.distinct
      let! items2 = Gen.int32 (Range.constant 0 1000) |> Gen.list (Range.constant 0 20) |> Gen.map List.distinct

      let vm = TwoWaySeqTVm({ Items = items1; Other = "" })
      let items = vm.Items

      vm.UpdateModel { Items = items2; Other = "" }

      test <@ vm.Dispatches = [] @>
      test <@ Seq.toList items = items2 @>
    }
