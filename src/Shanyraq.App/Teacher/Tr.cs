using System.ComponentModel;
using System.Windows.Data;
using System.Windows.Markup;
using Shanyraq.Core;

namespace Shanyraq.Teacher;

/// <summary>XAML: <c>Text="{local:Tr Key}"</c> — a string from Strings.resx that follows a live language change.</summary>
[MarkupExtensionReturnType(typeof(object))]
public sealed class TrExtension(string key) : MarkupExtension
{
    public string Key { get; set; } = key;

    public override object ProvideValue(IServiceProvider sp) =>
        new Binding($"[{Key}]") { Source = Strings.Instance, Mode = BindingMode.OneWay }.ProvideValue(sp);
}

/// <summary>Indexer source for <see cref="TrExtension"/>; tells every binding to re-read when the language changes.</summary>
public sealed class Strings : INotifyPropertyChanged
{
    public static Strings Instance { get; } = new();
    private Strings() => L.Changed += () => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(Binding.IndexerName));
    public event PropertyChangedEventHandler? PropertyChanged;
    public string this[string key] => L.T(key);
}
