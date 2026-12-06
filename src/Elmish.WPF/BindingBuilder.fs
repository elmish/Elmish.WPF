namespace Elmish.WPF

open System.Reflection


/// <summary>
///   A base class for declaring the bindings of a view model as read-only properties of a class.
///   A binding that is created from a name is named after its property,
///   so the name is written once and the view cannot refer to a different name.
/// </summary>
/// <example>
///   <code>
///   type CounterBindings() =
///     inherit BindingBuilder&lt;Model, Msg&gt;()
///
///     member _.Count : string -> Binding&lt;Model, Msg&gt; = Binding.oneWay (fun m -> m.Count)
///     member _.Increment : string -> Binding&lt;Model, Msg&gt; = Binding.cmd Increment
///   </code>
/// </example>
type BindingBuilder<'model, 'msg> () =

  static let bindingType = typeof<Binding<'model, 'msg>>
  static let bindingCreatorType = typeof<string -> Binding<'model, 'msg>>

  /// <summary>
  ///   Returns the bindings of the public read-only instance properties of the derived class
  ///   whose type is <c>Binding&lt;'model, 'msg&gt;</c> or <c>string -> Binding&lt;'model, 'msg&gt;</c>.
  ///   A binding of the second type is created with the name of its property.
  ///   Other members are ignored.
  /// </summary>
  member this.GetBindings () : Binding<'model, 'msg> list =
    let getBinding (property: PropertyInfo) =
      if property.PropertyType = bindingType then
        Some (property.GetValue this :?> Binding<'model, 'msg>)
      elif property.PropertyType = bindingCreatorType then
        let createBinding = property.GetValue this :?> (string -> Binding<'model, 'msg>)
        Some (createBinding property.Name)
      else
        None

    this.GetType().GetProperties(BindingFlags.Instance ||| BindingFlags.Public)
    |> Seq.filter (fun p -> p.CanRead && not p.CanWrite && p.GetIndexParameters().Length = 0)
    |> Seq.choose getBinding
    |> Seq.toList
